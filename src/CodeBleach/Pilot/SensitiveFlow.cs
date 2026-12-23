using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace CodeBleach.Pilot;

// Propagate only towards possible secret sources. This pass never authorizes
// a runtime-read exemption. A visited set terminates recursive call graphs.
internal sealed class SensitiveFlow(Func<SyntaxTree,SemanticModel> bind,
    Dictionary<SyntaxTree,HashSet<TextSpan>> result,CancellationToken ct)
{
    readonly HashSet<(SyntaxTree,TextSpan)> visited=[];
    readonly Queue<ExpressionSyntax> pending=new();

    internal void Trace(ExpressionSyntax value)
    {
        pending.Enqueue(value);
        while (pending.TryDequeue(out var e))
        {
            ct.ThrowIfCancellationRequested();
            if (!visited.Add((e.SyntaxTree,e.Span))) continue;
            if (visited.Count>100000) throw new InvalidDataException("FLOW_LIMIT");
            var model=bind(e.SyntaxTree);
            if (e is LiteralExpressionSyntax literal && literal.IsKind(SyntaxKind.StringLiteralExpression))
            {
                if (literal.Token.ValueText.Length==0) continue;
                if (!result.TryGetValue(e.SyntaxTree,out var spans)) result[e.SyntaxTree]=spans=[];
                spans.Add(e.Span);
                continue;
            }
            if (e is InvocationExpressionSyntax call)
            {
                if (model.GetSymbolInfo(call,ct).Symbol is not IMethodSymbol method ||
                    method.DeclaringSyntaxReferences.Length==0) continue;
                foreach (var arg in call.ArgumentList.Arguments) pending.Enqueue(arg.Expression);
                foreach (var location in method.DeclaringSyntaxReferences)
                    if (location.GetSyntax(ct) is MethodDeclarationSyntax declaration)
                    {
                        if (declaration.ExpressionBody!=null) pending.Enqueue(declaration.ExpressionBody.Expression);
                        if (declaration.Body!=null)
                            foreach (var ret in declaration.Body.DescendantNodes().OfType<ReturnStatementSyntax>())
                                if (ret.Expression!=null) pending.Enqueue(ret.Expression);
                    }
                continue;
            }
            if (e is IdentifierNameSyntax or MemberAccessExpressionSyntax)
            {
                var symbol=model.GetSymbolInfo(e,ct).Symbol;
                if (symbol is not (ILocalSymbol or IFieldSymbol or IPropertySymbol)) continue;
                foreach (var location in symbol.DeclaringSyntaxReferences)
                    switch (location.GetSyntax(ct))
                    {
                        case VariableDeclaratorSyntax {Initializer:{ } init}: pending.Enqueue(init.Value); break;
                        case PropertyDeclarationSyntax property:
                            if (property.ExpressionBody!=null) pending.Enqueue(property.ExpressionBody.Expression);
                            if (property.Initializer!=null) pending.Enqueue(property.Initializer.Value);
                            break;
                    }
                continue;
            }
            if (e is ParenthesizedExpressionSyntax or CastExpressionSyntax or ConditionalExpressionSyntax or
                BinaryExpressionSyntax or PostfixUnaryExpressionSyntax or AwaitExpressionSyntax)
                foreach (var child in e.ChildNodes().OfType<ExpressionSyntax>()) pending.Enqueue(child);
        }
    }
}
