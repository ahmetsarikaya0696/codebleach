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
        Analyze(file,ct,changes,null);
        return changes.Count==0 ? file.Text :
            SourceText.From(file.Text).WithChanges(changes.OrderBy(c=>c.Span.Start)).ToString();
    }

    internal static HashSet<int> FrameworkOffsets(Item file)
    {
        var offsets=new HashSet<int>();
        Analyze(file,default,null,offsets);
        return offsets;
    }

    internal static IEnumerable<(int Start,string Value)> Values(Item file)
    {
        var values=new List<(int,string)>();
        Analyze(file,default,null,null,values);
        return values;
    }

    static void Analyze(Item file,CancellationToken ct,List<TextChange>? changes,HashSet<int>? offsets,
        List<(int,string)>? values=null)
    {
        ct.ThrowIfCancellationRequested();
        string path=file.Path.EndsWith(".razor",StringComparison.OrdinalIgnoreCase) ? "/View.razor" : "/View.cshtml";
        var doc=Engine.Value.ProcessDesignTime(RazorSourceDocument.Create(file.Text,path),
            FileKinds.GetFileKindFromFilePath(path),[],[]);
        if (doc.GetSyntaxTree().Diagnostics.Any(d=>d.Severity==RazorDiagnosticSeverity.Error)) return;
        var pending=new Stack<(IntermediateNode Node,IntermediateNode? Parent)>();
        pending.Push((doc.GetDocumentIntermediateNode(),null));
        while (pending.TryPop(out var pair))
        {
            ct.ThrowIfCancellationRequested();
            var (node,parent)=pair;
            if (node.Diagnostics.Any(d=>d.Severity==RazorDiagnosticSeverity.Error))
            {
                changes?.Clear();
                offsets?.Clear();
                return;
            }
            foreach (var child in node.Children) pending.Push((child,node));
            if (node.Source is not { } source || source.FilePath!=path || source.Length==0) continue;
            int start=source.AbsoluteIndex;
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
            if (offsets!=null && node is DirectiveTokenIntermediateNode &&
                file.Text.AsSpan(0,start).TrimEnd().EndsWith("@inject"))
            {
                var type=SyntaxFactory.ParseTypeName(file.Text.Substring(start,source.Length));
                if (!type.ContainsDiagnostics) AddQualifiers(type,start,offsets);
            }
            if (node is not (CSharpCodeIntermediateNode or CSharpExpressionIntermediateNode or
                CSharpExpressionAttributeValueIntermediateNode) ||
                node.Children is not [IntermediateToken { Source:{ } token } part] ||
                token.FilePath!=path || !file.Text.AsSpan(token.AbsoluteIndex,token.Length).SequenceEqual(part.Content))
                continue;
            var (prefix,suffix)=node is not CSharpCodeIntermediateNode
                ? ("class C { object Value() => ","; }")
                : parent is ClassDeclarationIntermediateNode
                    ? ("class C { "," }") : ("class C { void Run() { "," } }");
            var root=CSharpSyntaxTree.ParseText(prefix+part.Content+suffix,cancellationToken:ct).GetRoot(ct);
            if (root.ContainsDiagnostics || root.ContainsSkippedText || root.ContainsDirectives) continue;
            int shift=token.AbsoluteIndex-prefix.Length;
            if (offsets!=null) AddQualifiers(root,shift,offsets);
            if (values!=null)
            {
                SemanticModel? model=null;
                foreach (var expr in root.DescendantNodes().OfType<ExpressionSyntax>())
                {
                    if (expr is LiteralExpressionSyntax literal && literal.IsKind(SyntaxKind.StringLiteralExpression))
                        values.Add((shift+expr.SpanStart,literal.Token.ValueText));
                    else if (expr.IsKind(SyntaxKind.AddExpression) || expr is InterpolatedStringExpressionSyntax)
                    {
                        model??=CSharpSemantics.Bind(root.SyntaxTree);
                        if (model.GetConstantValue(expr,ct).Value is string value)
                            values.Add((shift+expr.SpanStart,value));
                        else if (expr is InterpolatedStringExpressionSyntax interpolated)
                            foreach (var partText in interpolated.Contents.OfType<InterpolatedStringTextSyntax>())
                                values.Add((shift+partText.SpanStart,partText.TextToken.ValueText));
                    }
                }
            }
            if (changes==null) continue;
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
    static void AddQualifiers(Microsoft.CodeAnalysis.SyntaxNode root,int shift,HashSet<int> offsets)
    {
        foreach (var name in root.DescendantNodesAndSelf().OfType<QualifiedNameSyntax>())
            if (name.ToString() is "System.Net" or "System.IO") offsets.Add(shift+name.SpanStart);
    }
}
