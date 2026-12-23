using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using Microsoft.Extensions.Configuration;
using System.IdentityModel.Tokens.Jwt;

namespace CodeBleach.Pilot;

internal static class RuntimeFlow
{
    // Accept only a direct configuration read or a single local holding such a
    // read. An intervening assignment, ref escape or capture invalidates proof.
    internal static bool Configuration(SemanticModel model,ExpressionSyntax value)
    {
        if (model.GetOperation(value) is ILocalReferenceOperation reference)
        {
            var local=reference.Local;
            if (local.RefKind!=RefKind.None || local.IsConst ||
                local.DeclaringSyntaxReferences is not [var declaration] ||
                declaration.GetSyntax() is not VariableDeclaratorSyntax {Initializer:{ } initializer,
                    Parent:VariableDeclarationSyntax { Variables.Count:1, Parent:LocalDeclarationStatementSyntax statement }} ||
                statement.Parent is not BlockSyntax block || statement.Span.End>value.SpanStart ||
                value.FirstAncestorOrSelf<BlockSyntax>()!=block) return false;
            int next=block.Statements.IndexOf(statement)+1;
            if (next<=0 || next>=block.Statements.Count) return false;
            var flow=model.AnalyzeDataFlow(block.Statements[next],block.Statements.Last());
            if (flow is not {Succeeded:true} || flow.WrittenInside.Contains(local,SymbolEqualityComparer.Default) ||
                flow.Captured.Contains(local,SymbolEqualityComparer.Default) ||
                flow.UnsafeAddressTaken.Contains(local,SymbolEqualityComparer.Default)) return false;
            value=initializer.Value;
        }
        if (value is BinaryExpressionSyntax fallback && fallback.IsKind(SyntaxKind.CoalesceExpression) &&
            model.GetOperation(fallback) is ICoalesceOperation {Type.SpecialType:SpecialType.System_String} &&
            (fallback.Right is LiteralExpressionSyntax {Token.Text:"\"\""} ||
             fallback.Right is ThrowExpressionSyntax {Expression:ObjectCreationExpressionSyntax {ArgumentList.Arguments.Count:0,Initializer:null}}))
            value=fallback.Left;
        return value is ElementAccessExpressionSyntax access &&
            model.GetOperation(value) is IPropertyReferenceOperation {Property.IsIndexer:true,Arguments:[var key]} read &&
            CSharpSemantics.PlatformType<IConfiguration>(read.Property.ContainingType) &&
            access.Expression is IdentifierNameSyntax &&
            key.Value is ILiteralOperation {ConstantValue.Value:string name} &&
            name is "Smtp:Password" or "Mail:Password" or "Email:Password" or "Redis:Password" or
                "Authentication:ClientSecret" or "OAuth:ClientSecret" or "Jwt:Secret" or "Password" or
                "Jwt:SigningKey" or "Jwt:Key" or "ClientSecret" or "ApiKey";
    }

    internal static bool JwtLiteral(SemanticModel model,LiteralExpressionSyntax literal) =>
        literal.Parent is ArgumentSyntax arg &&
        model.GetOperation(arg) is IArgumentOperation {Parameter.Name:"issuer" or "audience" or "jwtEncodedString",
            Parent:IObjectCreationOperation {Constructor:{ } ctor}} &&
        CSharpSemantics.PlatformType<JwtSecurityToken>(ctor.ContainingType);

    internal static bool Timestamp(SemanticModel model,ExpressionSyntax value)
    {
        if (model.GetOperation(value) is not IInvocationOperation call ||
            !CSharpSemantics.PlatformType<DateTime>(call.TargetMethod.ContainingType) ||
            call.TargetMethod.Name is not ("AddSeconds" or "AddMinutes" or "AddHours" or "AddDays") ||
            call.Instance is not IPropertyReferenceOperation {Property.Name:"UtcNow" or "Now"} clock ||
            !CSharpSemantics.PlatformType<DateTime>(clock.Property.ContainingType) ||
            call.Arguments is not [var interval]) return false;
        return interval.Value.Syntax is LiteralExpressionSyntax n && n.IsKind(SyntaxKind.NumericLiteralExpression) ||
            interval.Value.Syntax is IdentifierNameSyntax id && model.GetSymbolInfo(id).Symbol is IParameterSymbol;
    }
}
