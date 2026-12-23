using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Razor.Language;
using Microsoft.AspNetCore.Razor.Language.Intermediate;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace CodeBleach.Pilot;

// Work on the Razor compiler's design-time syntax and intermediate trees.
// The source overload has no project imports, application tag helpers or build steps.
internal static class RazorRedaction
{
    static readonly Lazy<RazorProjectEngine> Engine=new(()=>RazorProjectEngine.Create(
        RazorConfiguration.Default,RazorProjectFileSystem.Create("/"),_=>{}));

    static readonly Regex Attribute=new("""
        \A\s+[\w:-]+\s*=\s*(?<q>["'])(?<value>[^"'\r\n]+)\k<q>\z
        """,RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));

    internal static string Apply(Item file,CancellationToken ct)
    {
        var changes=new List<TextChange>();
        Analyze(file,ct,changes,null,null);
        return changes.Count==0 ? file.Text :
            SourceText.From(file.Text).WithChanges(changes.OrderBy(c=>c.Span.Start)).ToString();
    }

    internal sealed class ScanView
    {
        internal RazorGeneratedMap Map {get;private set;}=new();
        internal string ContextAt(int offset)=>Map.ContextAt(offset);
        internal HashSet<(int Start,int Length)> Qualifiers {get;}=[];
        internal HashSet<(int Start,int Length)> Members {get;}=[];
        internal HashSet<int> RuntimeOperators {get;}=[];
        internal HashSet<int> SecretTargets {get;}=[];
        internal List<(int Start,string Value)> Values {get;}=[];
        internal void Clear()
        { Map=new(); Qualifiers.Clear(); Members.Clear(); RuntimeOperators.Clear(); SecretTargets.Clear(); Values.Clear(); }
    }

    internal static HashSet<int> FrameworkOffsets(Item file) =>
        Inspect(file,null).Qualifiers.Select(q=>q.Start).ToHashSet();

    internal static ScanView Inspect(Item file,SolutionSymbols? symbols)
    {
        var view=new ScanView();
        Analyze(file,default,null,view,symbols);
        return view;
    }

    static void Analyze(Item file,CancellationToken ct,List<TextChange>? changes,ScanView? view,
        SolutionSymbols? symbols)
    {
        ct.ThrowIfCancellationRequested();
        string path=file.Path.EndsWith(".razor",StringComparison.OrdinalIgnoreCase) ? "/View.razor" : "/View.cshtml";
        var doc=Engine.Value.ProcessDesignTime(RazorSourceDocument.Create(file.Text,path),
            FileKinds.GetFileKindFromFilePath(path),[],[]);
        if (doc.GetSyntaxTree().Diagnostics.Any(d=>d.Severity==RazorDiagnosticSeverity.Error)) return;
        var proseNodes=new HashSet<IntermediateNode>();
        var pending=new Stack<(IntermediateNode Node,IntermediateNode? Parent)>();
        pending.Push((doc.GetDocumentIntermediateNode(),null));
        while (pending.TryPop(out var pair))
        {
            ct.ThrowIfCancellationRequested();
            var (node,parent)=pair;
            if (node.Diagnostics.Any(d=>d.Severity==RazorDiagnosticSeverity.Error))
            {
                changes?.Clear();
                view?.Clear();
                return;
            }
            foreach (var child in node.Children) pending.Push((child,node));
            // Punctuation may be executable syntax in a script or style block.
            // Extend prose matching only for direct children of normal markup.
            if (node is MarkupElementIntermediateNode element &&
                !string.Equals(element.TagName,"script",StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(element.TagName,"style",StringComparison.OrdinalIgnoreCase))
                foreach (var child in node.Children.OfType<HtmlContentIntermediateNode>()) proseNodes.Add(child);
            if (node.Source is not { } source || source.FilePath!=path || source.Length==0) continue;
            int start=source.AbsoluteIndex;
            if (view!=null && node is HtmlAttributeIntermediateNode { Children:[HtmlAttributeValueIntermediateNode] })
                view.Map.Markup(start,source.Length,"razor-static-attribute");
            if (view!=null && node is IntermediateToken && parent is HtmlContentIntermediateNode)
                view.Map.Markup(start,source.Length,"razor-static-content");
            // A static cshtml attribute is lowered to a single HTML token, while
            // a component gets an attribute node. Never mask part of a mixed value.
            if (changes!=null && (node is HtmlAttributeIntermediateNode { Children:[HtmlAttributeValueIntermediateNode] } ||
                node is IntermediateToken && parent is HtmlContentIntermediateNode))
            {
                var raw=file.Text.Substring(start,source.Length);
                var value=Attribute.Match(raw).Groups["value"];
                if (value.Success && Endpoint(WebUtility.HtmlDecode(value.Value)))
                    changes.Add(new(new(start+value.Index,value.Length),"https://redacted.invalid/"));
            }
            if (changes!=null && node is IntermediateToken html && parent is HtmlContentIntermediateNode &&
                start>0 && file.Text[start-1]=='>' && start+source.Length<file.Text.Length &&
                file.Text[start+source.Length]=='<' &&
                html.Content==file.Text.Substring(start,source.Length) &&
                html.Content.IndexOfAny(['<','>','@','{','}'])<0)
            {
                string masked=proseNodes.Contains(parent) ? StaticProse(html.Content) : ReviewEndpoints.Prose(html.Content);
                if (masked!=html.Content) changes.Add(new(new(start,source.Length),masked));
            }
            if (view!=null && node is DirectiveTokenIntermediateNode &&
                file.Text.AsSpan(0,start).TrimEnd().EndsWith("@inject"))
            {
                const string typePrefix="class C { ";
                var type=CSharpSyntaxTree.ParseText(typePrefix+file.Text.Substring(start,source.Length)+" field; }").GetRoot();
                if (!type.ContainsDiagnostics)
                    AddQualifiers(type,start-typePrefix.Length,view,symbols,file.Path);
            }
            if (node is not (CSharpCodeIntermediateNode or CSharpExpressionIntermediateNode or
                CSharpExpressionAttributeValueIntermediateNode) ||
                node.Children is not [IntermediateToken { Source:{ } token } part] ||
                token.FilePath!=path || !file.Text.AsSpan(token.AbsoluteIndex,token.Length).SequenceEqual(part.Content))
                continue;
            view?.Map.Fragment(token.AbsoluteIndex,token.Length);
            var (prefix,suffix)=node is not CSharpCodeIntermediateNode
                ? ("class C { object Value() => ","; }")
                : parent is ClassDeclarationIntermediateNode
                    ? ("class C { "," }") : ("class C { void Run() { "," } }");
            if (symbols?.Component(file.Path) is {} component && path=="/View.razor")
                prefix=component+prefix["class C { ".Length..];
            var root=CSharpSyntaxTree.ParseText(prefix+part.Content+suffix,cancellationToken:ct).GetRoot(ct);
            if (root.ContainsDiagnostics || root.ContainsSkippedText || root.ContainsDirectives) continue;
            int shift=token.AbsoluteIndex-prefix.Length;
            if (view!=null)
            {
                AddQualifiers(root,shift,view,symbols,file.Path);
                var model=symbols?.BindFragment(root.SyntaxTree,file.Path) ?? CSharpSemantics.Bind(root.SyntaxTree);
                foreach (var hit in Scanner.BoundMembers(model,part.Content,prefix.Length))
                    view.Members.Add((token.AbsoluteIndex+hit.Start,hit.Length));
                foreach (var op in root.DescendantTokens().Where(t=>t.IsKind(SyntaxKind.EqualsToken) ||
                    t.IsKind(SyntaxKind.ColonToken) || t.IsKind(SyntaxKind.EqualsEqualsToken)))
                {
                    if (Scanner.RuntimeAssignment(model,op.SpanStart,true))
                        view.RuntimeOperators.Add(shift+op.SpanStart);
                    else if (op.Parent is EqualsValueClauseSyntax { Value:LiteralExpressionSyntax literal } &&
                        literal.IsKind(SyntaxKind.StringLiteralExpression) && literal.Token.Text=="\"REDACTED\"" &&
                        Scanner.HasSensitiveTarget(literal))
                        view.RuntimeOperators.Add(shift+op.SpanStart);
                }
                foreach (var expr in root.DescendantNodes().OfType<ExpressionSyntax>())
                {
                    // Also catch decoded identifiers, auto-properties and indexers
                    // when the raw regular expression cannot see the target.
                    if (Scanner.HasSensitiveTarget(expr) &&
                        (expr is LiteralExpressionSyntax sensitiveLiteral &&
                         sensitiveLiteral.IsKind(SyntaxKind.StringLiteralExpression) &&
                         sensitiveLiteral.Token.Text is not ("\"REDACTED\"" or "\"\"") ||
                         expr is InterpolatedStringExpressionSyntax || expr.IsKind(SyntaxKind.AddExpression) ||
                         model.GetConstantValue(expr,ct).Value is string {Length:>0} &&
                         expr is IdentifierNameSyntax or MemberAccessExpressionSyntax))
                        view.SecretTargets.Add(shift+expr.SpanStart);
                    if (expr is LiteralExpressionSyntax literal && literal.IsKind(SyntaxKind.StringLiteralExpression))
                        view.Values.Add((shift+expr.SpanStart,literal.Token.ValueText));
                    else if (expr.IsKind(SyntaxKind.AddExpression) || expr is InterpolatedStringExpressionSyntax)
                    {
                        if (model.GetConstantValue(expr,ct).Value is string value)
                            view.Values.Add((shift+expr.SpanStart,value));
                        else if (expr is InterpolatedStringExpressionSyntax interpolated)
                            foreach (var partText in interpolated.Contents.OfType<InterpolatedStringTextSyntax>())
                                view.Values.Add((shift+partText.SpanStart,partText.TextToken.ValueText));
                    }
                }
            }
            if (changes==null) continue;
            foreach (var comment in root.DescendantTrivia().Where(t=>t.Kind() is
                SyntaxKind.SingleLineCommentTrivia or SyntaxKind.MultiLineCommentTrivia))
            {
                if (comment.Token.Parent?.AncestorsAndSelf().Any(n=>n is BinaryExpressionSyntax or InterpolationSyntax)==true) continue;
                string masked=ReviewEndpoints.Comment(comment.ToFullString());
                if (masked!=comment.ToFullString())
                    changes.Add(new(new(shift+comment.FullSpan.Start,comment.FullSpan.Length),masked));
            }
            var sums=new List<TextChange>();
            EndpointExpressions.AddConstantUrls(root,sums,ct);
            foreach (var edit in sums)
                changes.Add(new(new(shift+edit.Span.Start,edit.Span.Length),
                    edit.NewText=="\"\"" ? "\"REDACTED\"" : edit.NewText ?? throw new InvalidDataException()));
            foreach (var literal in root.DescendantNodes().OfType<LiteralExpressionSyntax>())
            {
                if (literal.Kind()!=SyntaxKind.StringLiteralExpression || !EndpointExpressions.CanReplace(literal) ||
                    literal.Ancestors().Any(n=>n is BinaryExpressionSyntax or InterpolationSyntax)) continue;
                var replacement=Scanner.HasSensitiveTarget(literal) ? "\"REDACTED\"" :
                    Endpoint(literal.Token.ValueText) ? "\"https://redacted.invalid/\"" : null;
                if (replacement!=null)
                    changes.Add(new(new(shift+literal.SpanStart,literal.Span.Length),replacement));
            }
        }
        if (view!=null) view.Map.Bind(doc,file,path,symbols,view.Members,ct);
    }

    static readonly Regex Words=new(@"\S+",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));

    // Preserve punctuation around an isolated complete address. Never edit
    // just a hostname prefix of a dynamic path, template or query string.
    static string StaticProse(string content)
    {
        var masked=ReviewEndpoints.Prose(content);
        if (!masked.Contains('.') && !masked.Contains(':') && !masked.Contains('&')) return masked;
        return Words.Replace(masked,match=>
        {
            var word=match.Value;
            if (!word.Contains('.') && !word.Contains(':') && !word.Contains('&')) return word;
            int end=word.Length;
            while (end>0 && word[end-1] is '.' or ',' or ';' or '!') end--;
            int start=0;
            if (end>2 && (word[0],word[end-1]) is ('(',')') or ('[',']') or ('"','"') or ('“','”'))
            { start++; end--; }
            if (end<=start) return word;
            var core=WebUtility.HtmlDecode(word[start..end]);
            return ReviewEndpoints.Prose(core)=="REDACTED_ENDPOINT" && core!="REDACTED_ENDPOINT"
                ? word[..start]+"REDACTED_ENDPOINT"+word[end..] : word;
        });
    }

    static bool Endpoint(string value)
    {
        var text=value.Trim();
        if (Uri.TryCreate(text,UriKind.Absolute,out var uri) &&
            uri.Scheme is "https" or "http" or "ftp" or "ws" or "wss" && uri.Host.Length!=0)
            return true;
        return Scanner.Scan(new("literal.txt","text",text),0,[]).Any(f=>f.Rule=="endpoint");
    }

    // Exempt only a parsed framework qualifier at that precise source position.
    // Text, comments and literal values elsewhere on the line still get scanned.
    static void AddQualifiers(SyntaxNode root,int shift,ScanView view,SolutionSymbols? symbols,string path)
    {
        foreach (var name in root.DescendantNodesAndSelf().OfType<QualifiedNameSyntax>())
            if (name.ToString() is "System.Net" or "System.IO")
                view.Qualifiers.Add((shift+name.SpanStart,name.Span.Length));
        if (symbols==null) return;
        var model=symbols.BindFragment(root.SyntaxTree,path);
        foreach (Match match in Scanner.MaskedNamespace.Matches(root.ToFullString()))
            if (CSharpSemantics.MaskedQualifier(model,match.Index,match.Length))
                view.Qualifiers.Add((shift+match.Index,match.Length));
    }
}
