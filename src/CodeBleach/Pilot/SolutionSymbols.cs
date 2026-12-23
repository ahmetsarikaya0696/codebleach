using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace CodeBleach.Pilot;

// Source-only semantic index. It never evaluates MSBuild, loads application
// assemblies, executes analyzers or follows compilation references from input.
internal sealed class SolutionSymbols
{
    readonly Dictionary<string,(string Text,SyntaxTree Tree)> trees=new(StringComparer.Ordinal);
    readonly CSharpCompilation? compilation;
    readonly CancellationToken cancellation;
    readonly Lazy<Dictionary<SyntaxTree,HashSet<TextSpan>>> sensitive;


    internal SolutionSymbols(IEnumerable<Item> items,CancellationToken ct=default)
    {
        cancellation=ct;
        sensitive=new(FindSensitiveConstants);
        var sources=items.Where(i=>i.Decision=="text" && i.Path.EndsWith(".cs",StringComparison.OrdinalIgnoreCase)).ToArray();
        // Fall back to the existing file-local scanner for very large inventories.
        if (sources.Length>5000 || sources.Sum(i=>(long)i.Text.Length)>32*1024*1024) return;
        foreach (var item in sources)
        {
            ct.ThrowIfCancellationRequested();
            trees.Add(item.Path,(item.Text,CSharpSyntaxTree.ParseText(item.Text,cancellationToken:ct)));
        }
        compilation=CSharpSemantics.CreateCompilation(trees.Values.Select(t=>t.Tree));
    }

    internal SemanticModel? Bind(Item item) =>
        compilation!=null && trees.TryGetValue(item.Path,out var entry) && entry.Text==item.Text
            ? compilation.GetSemanticModel(entry.Tree) : null;

    Dictionary<SyntaxTree,HashSet<TextSpan>> FindSensitiveConstants()
    {
        var result=new Dictionary<SyntaxTree,HashSet<TextSpan>>();
        if (compilation==null) return result;
        foreach (var entry in trees.Values)
        {
            cancellation.ThrowIfCancellationRequested();
            var model=compilation.GetSemanticModel(entry.Tree);
            foreach (var expression in entry.Tree.GetRoot().DescendantNodes().OfType<ExpressionSyntax>())
            {
                cancellation.ThrowIfCancellationRequested();
                if (expression is not (IdentifierNameSyntax or MemberAccessExpressionSyntax) ||
                    !Scanner.HasSensitiveTarget(expression)) continue;
                var symbol=model.GetSymbolInfo(expression).Symbol;
                if (symbol is not IFieldSymbol {IsConst:true, ConstantValue:string {Length:>0}} &&
                    symbol is not ILocalSymbol {IsConst:true, ConstantValue:string {Length:>0}}) continue;
                foreach (var location in symbol.DeclaringSyntaxReferences)
                {
                    if (location.GetSyntax() is not VariableDeclaratorSyntax {Initializer.Value:{ } value}) continue;
                    if (!result.TryGetValue(value.SyntaxTree,out var spans))
                        result[value.SyntaxTree]=spans=[];
                    spans.Add(value.Span);
                }
            }
        }
        return result;
    }

    internal bool SensitiveConstant(SyntaxTree tree,TextSpan span) =>
        sensitive.Value.TryGetValue(tree,out var spans) && spans.Contains(span);

    internal SemanticModel BindFragment(SyntaxTree tree) =>
        compilation?.AddSyntaxTrees(tree).GetSemanticModel(tree) ?? CSharpSemantics.Bind(tree);
}
