using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace CodeBleach.Pilot;

// A narrow second proof for same-line conflicts. All three syntax trees must have
// identical token positions by ordinal, operators, names, delimiters and trivia.
// A returned literal can change only in an independent initializer or return.
// In particular, an argument controlling the destination of a secret is not editable.
internal static class ProtectedValues
{
    static readonly UTF8Encoding Strict=new(false,true);

    static bool Independent(SyntaxToken token) =>
        token.Parent is LiteralExpressionSyntax literal &&
        !literal.Ancestors().Any(n=>n is ArgumentSyntax or AttributeArgumentSyntax or InterpolationSyntax) &&
        (literal.IsKind(SyntaxKind.NumericLiteralExpression) || literal.IsKind(SyntaxKind.StringLiteralExpression)) &&
        literal.Parent switch
        {
            EqualsValueClauseSyntax { Parent:VariableDeclaratorSyntax or PropertyDeclarationSyntax } => true,
            AssignmentExpressionSyntax a when a.Right==literal && a.IsKind(SyntaxKind.SimpleAssignmentExpression)
                && a.Left is IdentifierNameSyntax or MemberAccessExpressionSyntax => true,
            ArrowExpressionClauseSyntax { Parent:PropertyDeclarationSyntax or MethodDeclarationSyntax } => true,
            ReturnStatementSyntax => true,
            _ => false
        };

    static bool TryTokens(byte[] bytes,out SyntaxToken[] tokens,bool sealedExpressions)
    {
        var root=CSharpSyntaxTree.ParseText(Strict.GetString(bytes)).GetRoot();
        tokens=[];
        if (ExpressionIsolation.InvalidSyntax(root) ||
            root.ContainsDirectives && (!sealedExpressions || !ExpressionIsolation.SafeDirectives(root))) return false;
        tokens=root.DescendantTokens().ToArray();
        return true;
    }

    internal static bool TryMerge(byte[] original,byte[] masked,byte[] incoming,out byte[] restored,bool allowExistingMarkers=true,bool sealedExpressions=false)
    {
        restored=[];
        if (!TryTokens(original,out var plain,sealedExpressions) || !TryTokens(masked,out var clean,sealedExpressions) ||
            !TryTokens(incoming,out var edited,sealedExpressions) || plain.Length!=clean.Length || edited.Length!=clean.Length)
            return false;
        var replacements=new List<TextChange>();
        var markers=new HashSet<string>(StringComparer.Ordinal);
        for (int i=0;i<clean.Length;i++)
        {
            var a=plain[i];
            var b=clean[i];
            var c=edited[i];
            if (a.RawKind!=b.RawKind || b.RawKind!=c.RawKind) return false;
            if (a.ToFullString()==b.ToFullString() && b.ToFullString()==c.ToFullString()) continue;
            if (a.LeadingTrivia.ToFullString()!=b.LeadingTrivia.ToFullString() ||
                b.LeadingTrivia.ToFullString()!=c.LeadingTrivia.ToFullString() ||
                a.TrailingTrivia.ToFullString()!=b.TrailingTrivia.ToFullString() ||
                b.TrailingTrivia.ToFullString()!=c.TrailingTrivia.ToFullString()) return false;

            if (a.Text==b.Text)
            {
                if (!Independent(b) || !Independent(c)) return false;
                continue;
            }
            if (b.Text!=c.Text || !b.IsKind(SyntaxKind.StringLiteralToken) ||
                b.Text is not ("\"\"" or "\"https://redacted.invalid/\"" or "\"./REDACTED_PATH\"" or "\":0\"" or "\"[::]\"" or "\"redacted.invalid\"")) return false;
            markers.Add(b.ValueText);
            replacements.Add(new(c.Span,a.Text));
        }
        // In v5, an existing unrelated empty string is allowed only at its
        // identical token ordinal. No new, removed or altered marker can pass.
        // Older snapshots keep the original uniqueness rule.
        if (allowExistingMarkers)
        {
            for (int i=0;i<clean.Length;i++)
                if (clean[i].Text!=edited[i].Text &&
                    (clean[i].IsKind(SyntaxKind.StringLiteralToken) && markers.Contains(clean[i].ValueText) ||
                     edited[i].IsKind(SyntaxKind.StringLiteralToken) && markers.Contains(edited[i].ValueText)))
                    return false;
        }
        // Extra or missing copies could make identical masked values ambiguous.
        if (replacements.Count==0 && !sealedExpressions || !allowExistingMarkers && (clean.Count(t=>t.IsKind(SyntaxKind.StringLiteralToken) &&
                markers.Contains(t.ValueText))!=replacements.Count ||
            edited.Count(t=>t.IsKind(SyntaxKind.StringLiteralToken) && markers.Contains(t.ValueText))!=replacements.Count))
            return false;
        restored=Strict.GetBytes(SourceText.From(Strict.GetString(incoming)).WithChanges(replacements).ToString());
        return true;
    }
}
