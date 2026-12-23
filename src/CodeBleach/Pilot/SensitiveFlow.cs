using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace CodeBleach.Pilot;

// Propagate only towards possible secret sources. This pass never authorizes
// a runtime-read exemption. A visited set terminates recursive call graphs.
internal sealed class SensitiveFlow(Func<SyntaxTree,SemanticModel> bind,
    Dictionary<SyntaxTree,HashSet<TextSpan>> result,CancellationToken ct,IEnumerable<SyntaxTree> trees)
{
    readonly FlowDefinitions definitions=new(ct);
    readonly FlowCallers callers=new(trees,bind,ct);
    readonly HashSet<ISymbol> tracedParameters=new(SymbolEqualityComparer.Default);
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
            if (e is BaseObjectCreationExpressionSyntax creation)
            {
                if (creation.ArgumentList is {} arguments)
                    foreach (var arg in arguments.Arguments) pending.Enqueue(arg.Expression);
                if (creation.Initializer is {} init)
                    foreach (var entry in init.Expressions) pending.Enqueue(entry);
                continue;
            }
            if (e is InvocationExpressionSyntax call)
            {
                var method=model.GetSymbolInfo(call,ct).Symbol as IMethodSymbol;
                if (call.Expression is MemberAccessExpressionSyntax receiver) pending.Enqueue(receiver.Expression);
                if (method!=null && CSharpSemantics.RuntimeRead(model,call) &&
                    method.Name is "GetEnvironmentVariable" or "GetSection") continue;
                foreach (var arg in call.ArgumentList.Arguments) pending.Enqueue(arg.Expression);
                if (method==null) continue;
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
                if (symbol is ILocalSymbol or IParameterSymbol)
                    definitions.Enqueue(model,e,symbol,pending);
                if (symbol is IParameterSymbol parameter && tracedParameters.Add(parameter))
                    callers.Enqueue(parameter,pending);
                if (symbol is not (ILocalSymbol or IFieldSymbol or IPropertySymbol)) continue;
                foreach (var location in symbol.DeclaringSyntaxReferences)
                    switch (location.GetSyntax(ct))
                    {
                        case VariableDeclaratorSyntax {Initializer:{ } init}: pending.Enqueue(init.Value); break;
                        case PropertyDeclarationSyntax property:
                            if (property.ExpressionBody!=null) pending.Enqueue(property.ExpressionBody.Expression);
                            if (property.Initializer!=null) pending.Enqueue(property.Initializer.Value);
                            if (property.AccessorList is {} accessors)
                                foreach (var getter in accessors.Accessors.Where(a=>a.IsKind(SyntaxKind.GetAccessorDeclaration)))
                                {
                                    if (getter.ExpressionBody!=null) pending.Enqueue(getter.ExpressionBody.Expression);
                                    if (getter.Body!=null)
                                        foreach (var ret in getter.Body.DescendantNodes().OfType<ReturnStatementSyntax>())
                                            if (ret.Expression!=null) pending.Enqueue(ret.Expression);
                                }
                            break;
                    }
                continue;
            }
            if (e is AssignmentExpressionSyntax assignment) pending.Enqueue(assignment.Right);
            if (e is TupleExpressionSyntax tuple)
                foreach (var arg in tuple.Arguments) pending.Enqueue(arg.Expression);
            if (e is ParenthesizedExpressionSyntax or CastExpressionSyntax or ConditionalExpressionSyntax or
                BinaryExpressionSyntax or PostfixUnaryExpressionSyntax or AwaitExpressionSyntax)
                foreach (var child in e.ChildNodes().OfType<ExpressionSyntax>()) pending.Enqueue(child);
        }
    }
}
