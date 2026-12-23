using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using Microsoft.CodeAnalysis.Text;

namespace CodeBleach.Pilot;

// Syntax references are stable across the in-memory project compilations.
// Bind arguments only for matching names; overloads and named arguments
// are identified from the resolved parameter, not their position in source.
internal sealed class FlowCallers(IEnumerable<SyntaxTree> trees,Func<SyntaxTree,SemanticModel> bind,CancellationToken ct)
{
    readonly Dictionary<string,List<ArgumentSyntax>> sites=new(StringComparer.Ordinal);
    readonly Dictionary<(SyntaxTree,TextSpan),List<ExpressionSyntax>> inputs=[];
    bool built;
    int budget=200_000;

    void Build()
    {
        foreach (var tree in trees)
            foreach (var arg in tree.GetRoot(ct).DescendantNodes().OfType<ArgumentSyntax>())
            {
                ct.ThrowIfCancellationRequested();
                if (--budget<0) throw new InvalidDataException("FLOW_LIMIT");
                string? name=arg.Parent?.Parent switch
                {
                    InvocationExpressionSyntax {Expression:SimpleNameSyntax id}=>id.Identifier.ValueText,
                    InvocationExpressionSyntax {Expression:MemberAccessExpressionSyntax member}=>member.Name.Identifier.ValueText,
                    InvocationExpressionSyntax {Expression:MemberBindingExpressionSyntax member}=>member.Name.Identifier.ValueText,
                    BaseObjectCreationExpressionSyntax or ConstructorInitializerSyntax=>".ctor",
                    _=>null
                };
                if (name==null) continue;
                if (!sites.TryGetValue(name,out var list)) sites[name]=list=[];
                list.Add(arg);
            }
        built=true;
    }

    internal void Enqueue(IParameterSymbol parameter,Queue<ExpressionSyntax> queue)
    {
        if (parameter.ContainingSymbol is not IMethodSymbol method ||
            method.MethodKind is not (MethodKind.Ordinary or MethodKind.Constructor or MethodKind.LocalFunction)) return;
        if (!built) Build();
        if (sites.Remove(method.Name,out var sitesForName))
            foreach (var site in sitesForName)
            {
                ct.ThrowIfCancellationRequested();
                if (bind(site.SyntaxTree).GetOperation(site,ct) is not IArgumentOperation {Parameter:{} p}) continue;
                foreach (var location in p.OriginalDefinition.DeclaringSyntaxReferences)
                {
                    var key=(location.SyntaxTree,location.Span);
                    if (!inputs.TryGetValue(key,out var list)) inputs[key]=list=[];
                    list.Add(site.Expression);
                }
            }
        foreach (var location in parameter.OriginalDefinition.DeclaringSyntaxReferences)
        {
            if (location.GetSyntax(ct) is ParameterSyntax {Default:{ } value}) queue.Enqueue(value.Value);
            if (inputs.TryGetValue((location.SyntaxTree,location.Span),out var list))
                foreach (var expression in list) queue.Enqueue(expression);
        }
    }
}
