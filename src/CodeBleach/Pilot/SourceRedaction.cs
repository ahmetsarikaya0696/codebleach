using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace CodeBleach.Pilot;

internal static class SourceRedaction
{
    static readonly Regex Contact=new(
        @"(?<![\w.+-])(?:[\w.+-]+@[\w.-]+\.\w+|\d{11}|TR(?:[ ]*\d){24}|(?:\+?90[ -]?)?0?5\d\d(?:[ -]?\d){7})(?![\w-])",
        RegexOptions.CultureInvariant|RegexOptions.IgnoreCase,TimeSpan.FromSeconds(1));

    // Only simple, complete quoted values. Leave escapes, templates and expressions for review.
    static readonly Regex Quoted=new("""
        (?<quote>["'])(?<body>[^"'\\\r\n`$]*?)\k<quote>(?=[ \t]*(?:[,;)}\]]|\r?$))
        """,RegexOptions.Multiline|RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));

    static readonly Regex Marker=new("""
        \G[ \t]*(?:"REDACTED"|'REDACTED')[ \t]*(?<end>[,;)}\]]|\r?$)
        """,RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));

    internal static bool IsPlaceholder(string line,int start,string extension)
    {
        var marker=Marker.Match(line,start);
        return marker.Success && (extension==".json" || marker.Groups["end"].Value.Trim().Length>0);
    }

    static bool Terminated(string text,int i)
    {
        while (i<text.Length && text[i] is ' ' or '\t') i++;
        return i<text.Length && ",;)}]".Contains(text[i]);
    }

    static bool Assignment(string text,int start)
    {
        int i=start-1;
        while (i>=0 && text[i] is ' ' or '\t') i--;
        if (i<0 || text[i] is not ('=' or ':')) return false;
        var prefix=text[Math.Max(0,i-128)..(i+1)];
        return Scanner.Sensitive.Matches(prefix).Any(m=>m.Groups["assignment"].Success && m.Index+m.Length==prefix.Length);
    }

    static string CSharp(Item file,CancellationToken ct,bool contextual=false,SolutionSymbols? symbols=null,Dictionary<string,ExpressionSlot[]>? slots=null,
        Dictionary<string,Dictionary<string,int>>? isolation=null)
    {
        string text=file.Text;
        var source=SourceText.From(text);
        var projectModel=symbols?.Bind(file);
        var root=projectModel?.SyntaxTree.GetRoot(ct) ?? CSharpSyntaxTree.ParseText(source,cancellationToken:ct).GetRoot(ct);
        var edits=new List<TextChange>();
        SemanticModel? model=projectModel;
        if (contextual) EndpointExpressions.AddConstantUrls(root,edits,ct,projectModel);
        foreach (var literal in root.DescendantNodes().OfType<LiteralExpressionSyntax>())
        {
            ct.ThrowIfCancellationRequested();
            if (!literal.IsKind(SyntaxKind.StringLiteralExpression) || literal.ContainsDiagnostics) continue;
            if (contextual && (literal.Parent is ArgumentSyntax {Parent.Parent:BaseObjectCreationExpressionSyntax} &&
                    RuntimeFlow.JwtLiteral(model??=CSharpSemantics.Bind(root.SyntaxTree),literal) ||
                literal.Parent is BinaryExpressionSyntax fallback && fallback.IsKind(SyntaxKind.CoalesceExpression) &&
                    fallback.Right==literal && Scanner.HasSensitiveTarget(fallback)))
            {
                edits.Add(new(literal.Span,"\"\""));
                continue;
            }
            if (contextual && symbols?.SensitiveConstant(root.SyntaxTree,literal.Span)==true)
            {
                if (!edits.Any(edit=>edit.Span.Contains(literal.Span))) edits.Add(new(literal.Span,"\"\""));
                continue;
            }
            if (literal.Ancestors().Any(n=>n is BinaryExpressionSyntax or InterpolationSyntax) &&
                !(contextual && EndpointExpressions.IndependentComparison(literal))) continue;
            bool sensitive=symbols?.SensitiveConstant(root.SyntaxTree,literal.Span)==true || Scanner.HasSensitiveTarget(literal) || Assignment(text,literal.SpanStart) ||
                Scanner.Sensitive.IsMatch(literal.Token.ValueText);
            if (contextual && !EndpointExpressions.CanReplace(literal,projectModel) &&
                EndpointExpressions.IsAddress(literal.Token.ValueText)) continue;
            if (sensitive)
                edits.Add(new(literal.Span,"\"\""));
            else if (contextual)
            {
                var blocked=Scanner.Scan(new Item("literal.txt","text",literal.Token.ValueText),0,[])
                    .FirstOrDefault(f=>f.Severity=="block");
                if (blocked!=null)
                    edits.Add(new(literal.Span,blocked.Rule=="endpoint" ? EndpointExpressions.StandIn(literal.Token.ValueText) : "\"\""));
            }
        }
        foreach (var value in root.DescendantNodes().OfType<InterpolatedStringExpressionSyntax>())
        {
            ct.ThrowIfCancellationRequested();
            if (value.ContainsDiagnostics || value.Ancestors().Any(n=>n is BinaryExpressionSyntax or InterpolationSyntax)) continue;
            bool sensitive=Scanner.HasSensitiveTarget(value) || Assignment(text,value.SpanStart) ||
                Scanner.Sensitive.IsMatch(value.ToString());
            if (contextual && !EndpointExpressions.CanReplace(value,projectModel) && EndpointExpressions.HasEndpoint(value)) continue;
            if (sensitive || contextual && EndpointExpressions.HasEndpoint(value))
                edits.Add(new(value.Span,sensitive ? "\"\"" : EndpointExpressions.Placeholder));
        }
        foreach (var trivia in root.DescendantTrivia())
        {
            if (!trivia.IsKind(SyntaxKind.SingleLineCommentTrivia) &&
                !trivia.IsKind(SyntaxKind.MultiLineCommentTrivia) &&
                !trivia.IsKind(SyntaxKind.SingleLineDocumentationCommentTrivia) &&
                !trivia.IsKind(SyntaxKind.MultiLineDocumentationCommentTrivia)) continue;
            if (trivia.Token.Parent?.AncestorsAndSelf().Any(n=>n is InterpolationSyntax)==true) continue;
            var comment=trivia.ToFullString();
            if (edits.Any(edit=>edit.Span.OverlapsWith(trivia.FullSpan))) continue;
            var cleaned=Contacts(contextual ? ReviewEndpoints.Comment(comment) : comment);
            if (comment!=cleaned) edits.Add(new(trivia.FullSpan,cleaned));
        }
        if (slots!=null && contextual && projectModel==null && isolation!=null)
            isolation[file.Path]=new() { ["model-unavailable"]=1 };
        if (slots!=null && contextual && projectModel is {} bound)
        {
            var decisions=isolation==null ? null : new Dictionary<string,int>();
            var isolated=ExpressionIsolation.Collect(bound,root,ct,decisions);
            if (decisions is {Count:>0}) isolation![file.Path]=decisions;
            if (isolated.Length>0)
            {
                foreach (var slot in isolated)
                {
                    var span=new TextSpan(slot.Start,slot.Length);
                    edits.RemoveAll(e=>span.Contains(e.Span));
                    edits.Add(new(span,slot.Marker));
                }
                slots.Add(file.Path,isolated);
            }
        }
        var ordered=edits.OrderBy(e=>e.Span.Start).ThenByDescending(e=>e.Span.Length).ToArray();
        var distinct=new List<TextChange>();
        foreach (var edit in ordered)
            if (distinct.Count==0 || !distinct[^1].Span.Contains(edit.Span)) distinct.Add(edit);
        return source.WithChanges(distinct).ToString();
    }

    static string Contacts(string text)=>
        Contact.Replace(text,m=>m.Value.Contains('@') ? "REDACTED_EMAIL" : "0");

    static readonly Regex BearerValue=new(
        @"^Bearer[ \t]+[a-zA-Z0-9._~+/=-]+$",RegexOptions.CultureInvariant|RegexOptions.IgnoreCase,TimeSpan.FromSeconds(1));

    static readonly Regex PowerShellSetting=new("""
        ^(?<key>[ \t]*\$(?:server|connectionString|password|token)[ \t]*=[ \t]*)(?<q>["'])(?:[^"'$\r\n`]*?)\k<q>(?=[ \t]*;?[ \t]*\r?$)
        """,RegexOptions.Multiline|RegexOptions.CultureInvariant|RegexOptions.IgnoreCase,TimeSpan.FromSeconds(1));

    internal static string Apply(Item file,CancellationToken ct,bool contextual=false,SolutionSymbols? symbols=null,Dictionary<string,ExpressionSlot[]>? slots=null,
        Dictionary<string,Dictionary<string,int>>? isolation=null)
    {
        string text=file.Text;
        var ext=Path.GetExtension(file.Path).ToLowerInvariant();
        if (ext is not (".cs" or ".ps1" or ".js" or ".ts" or ".cshtml" or ".razor" or ".json" or ".txt" or ".md" or ".html" or ".hbs" or ".handlebars" or ".scss" or ".css"))
            return text;
        if (text.Contains("PRIVATE KEY",StringComparison.OrdinalIgnoreCase)) return text;
        if (contextual && ext==".cs") return CSharp(file,ct,true,symbols,slots,isolation);
        if (contextual && ext is ".razor" or ".cshtml")
            text=RazorRedaction.Apply(file,ct);
        else if (ext!=".ps1" && text.Contains("://",StringComparison.Ordinal))
            text=ReviewEndpoints.Replace(text);
        if (ext==".cs") return CSharp(file with {Text=text},ct,contextual,symbols);
        if (!Scanner.Sensitive.IsMatch(text)) return text;
        if (ext==".ps1") return PowerShellSetting.Replace(text,"# CodeBleach removed a local setting");
        if (ext is ".js" or ".ts" or ".json" or ".cshtml" or ".razor")
            text=Quoted.Replace(text,m=>(Assignment(text,m.Index) ||
                BearerValue.IsMatch(m.Groups["body"].Value)) && (ext==".json" ||
                Terminated(text,m.Index+m.Length))
                ? m.Groups["quote"].Value+"REDACTED"+m.Groups["quote"].Value : m.Value);
        return Contacts(text);
    }
}
