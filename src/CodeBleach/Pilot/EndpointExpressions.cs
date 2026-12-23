using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace CodeBleach.Pilot;

// Replace complete values. Never remove only the host of a composite expression,
// which could leave its path, query or user information in the returned copy.
internal static class EndpointExpressions
{
    internal const string Placeholder="\"https://redacted.invalid/\"";

    internal static bool IsAddress(string text) =>
        Scanner.Scan(new("literal.txt","text",text),0,[]).Any(f=>f.Rule=="endpoint");

    internal static bool HasEndpoint(InterpolatedStringExpressionSyntax value) =>
        value.Contents.OfType<InterpolatedStringTextSyntax>().Any(x=>IsAddress(x.TextToken.ValueText));

    internal static void AddConstantUrls(SyntaxNode root,List<TextChange> edits,CancellationToken ct)
    {
        SemanticModel? model=null;
        foreach (var sum in root.DescendantNodes().OfType<BinaryExpressionSyntax>())
        {
            ct.ThrowIfCancellationRequested();
            if (!sum.IsKind(SyntaxKind.AddExpression) || sum.ContainsDiagnostics ||
                sum.Ancestors().Any(a=>a is BinaryExpressionSyntax or InterpolatedStringExpressionSyntax) ||
                sum.ContainsDirectives || sum.DescendantTokens().Any(t=>t.Kind() is not
                    (SyntaxKind.StringLiteralToken or SyntaxKind.PlusToken or SyntaxKind.OpenParenToken or SyntaxKind.CloseParenToken)))
                continue;
            model??=CSharpSemantics.Bind(root.SyntaxTree);
            if (model.GetConstantValue(sum,ct).Value is string value && IsAddress(value))
                edits.Add(new(sum.Span,Scanner.HasSensitiveTarget(sum) ? "\"\"" : Placeholder));
        }
    }
}
