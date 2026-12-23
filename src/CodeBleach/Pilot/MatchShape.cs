using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace CodeBleach.Pilot;

// Every return value is a fixed label. Never copy identifiers, literals or syntax text.
internal static class MatchShape
{
    public static string Describe(Match hit,string line,bool original,int offset,
        Lazy<SyntaxTree>? syntax)
    {
        if (!original) return "decoded-or-constant";
        int end=hit.Index+hit.Length;
        bool assignment=hit.Groups["assignment"].Success;
        if (syntax!=null)
        {
            var token=syntax.Value.GetRoot().FindToken(offset+(assignment ? end-1 : hit.Index));
            if (!token.Span.Contains(offset+(assignment ? end-1 : hit.Index)))
                return "comment-or-trivia";
            if (token.Parent is LiteralExpressionSyntax) return "literal";
            if (token.Parent is InterpolatedStringTextSyntax) return "interpolated";
            ExpressionSyntax? value=token.Parent switch
            {
                AssignmentExpressionSyntax a=>a.Right,
                EqualsValueClauseSyntax e=>e.Value,
                NameColonSyntax { Parent: ArgumentSyntax arg }=>arg.Expression,
                BinaryExpressionSyntax b=>b.Right,
                ArrowExpressionClauseSyntax a=>a.Expression,
                _=>null
            };
            if (value!=null) return value switch
            {
                InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name: GenericNameSyntax g } }
                    when g.Identifier.ValueText=="Column"=>"column-call",
                InvocationExpressionSyntax=>"call",
                IdentifierNameSyntax=>"identifier",
                MemberAccessExpressionSyntax=>"member",
                ElementAccessExpressionSyntax=>"indexer",
                InterpolatedStringExpressionSyntax=>"interpolated",
                LiteralExpressionSyntax=>"literal",
                BinaryExpressionSyntax=>"binary",
                ObjectCreationExpressionSyntax or ImplicitObjectCreationExpressionSyntax=>"constructor",
                AwaitExpressionSyntax=>"await",
                ConditionalAccessExpressionSyntax=>"conditional-access",
                _=>"other-expression"
            };
        }
        if (!assignment) return hit.Value.StartsWith("Bearer",StringComparison.OrdinalIgnoreCase)
            ? "bearer-text" : "inline-text";
        var rhs=line.AsSpan(end).TrimStart();
        if (rhs.IsEmpty) return "continued";
        if (rhs.StartsWith("=>") || rhs[0]=='>') return "arrow";
        if (rhs[0]=='=') return "comparison";
        if (rhs[0]=='{') return "object";
        if (rhs[0]=='@') return "razor";
        if (rhs[0]=='$') return rhs.StartsWith("$(") ? "jquery" : "variable-or-template";
        if (rhs[0] is '"' or '\'' or '`') return "quoted";
        if (rhs.StartsWith("await ")) return "await";
        if (rhs.StartsWith("new ")) return "constructor";
        if (rhs.StartsWith("document.")) return "dom";
        int i=0;
        while (i<rhs.Length && (char.IsLetterOrDigit(rhs[i]) || rhs[i]=='_')) i++;
        if (i==0) return "other";
        var tail=rhs[i..].TrimStart();
        return tail.IsEmpty ? "identifier" : tail[0] switch
        {
            '('=>"call", '.' or '?'=>"member", '['=>"indexer",
            ';' or ',' or '}' or ')'=>"identifier", _=>"other"
        };
    }
}
