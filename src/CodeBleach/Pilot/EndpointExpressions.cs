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

    // A host passed to a composer may be just the first part of a URL.
    // Do not hide evidence of that endpoint from the final scanner.
    static bool CompleteUriArgument(ArgumentSyntax argument,BaseArgumentListSyntax args)
    {
        if (args.Parent is not BaseObjectCreationExpressionSyntax creation ||
            args.Arguments.Count!=2 || args.Arguments[0]!=argument ||
            args.Arguments.Any(a=>a.NameColon!=null)) return false;
        var model=CSharpSemantics.Bind(creation.SyntaxTree);
        return model.GetSymbolInfo(creation).Symbol is IMethodSymbol {MethodKind:MethodKind.Constructor} ctor &&
            CSharpSemantics.PlatformType<Uri>(ctor.ContainingType) &&
            model.GetSymbolInfo(args.Arguments[1].Expression).Symbol is IFieldSymbol kind &&
            CSharpSemantics.PlatformType<UriKind>(kind.ContainingType) &&
            kind.Name is "Absolute" or "RelativeOrAbsolute";
    }

    internal static bool CanReplace(ExpressionSyntax value)
    {
        foreach (var parent in value.Ancestors())
        {
            if (parent is StatementSyntax or AnonymousFunctionExpressionSyntax) break;
            if (parent is ArgumentSyntax { Parent:BaseArgumentListSyntax args } argument && args.Arguments.Count!=1 &&
                !CompleteUriArgument(argument,args) ||
                parent is InitializerExpressionSyntax init && !init.IsKind(SyntaxKind.ObjectInitializerExpression) ||
                parent is CollectionExpressionSyntax) return false;
        }
        return true;
    }

    internal static bool HasEndpoint(InterpolatedStringExpressionSyntax value) =>
        value.Contents.OfType<InterpolatedStringTextSyntax>().Any(x=>IsAddress(x.TextToken.ValueText));

    internal static void AddConstantUrls(SyntaxNode root,List<TextChange> edits,CancellationToken ct)
    {
        SemanticModel? model=null;
        foreach (var sum in root.DescendantNodes().OfType<BinaryExpressionSyntax>())
        {
            ct.ThrowIfCancellationRequested();
            if (!sum.IsKind(SyntaxKind.AddExpression) || sum.ContainsDiagnostics || !CanReplace(sum) ||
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
