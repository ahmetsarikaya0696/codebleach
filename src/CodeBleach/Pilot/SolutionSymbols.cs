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
    readonly ProjectModels? projects;
    readonly CancellationToken cancellation;
    readonly Lazy<Dictionary<SyntaxTree,HashSet<TextSpan>>> sensitive;


    internal SolutionSymbols(IEnumerable<Item> items,CancellationToken ct=default)
    {
        cancellation=ct;
        sensitive=new(FindSensitiveConstants);
        var inventory=items.ToArray();
        var sources=inventory.Where(i=>i.Decision=="text" && i.Path.EndsWith(".cs",StringComparison.OrdinalIgnoreCase)).ToArray();
        // Fall back to the existing file-local scanner for very large inventories.
        if (sources.Length>5000 || sources.Sum(i=>(long)i.Text.Length)>32*1024*1024) return;
        foreach (var item in sources)
        {
            ct.ThrowIfCancellationRequested();
            trees.Add(item.Path,(item.Text,CSharpSyntaxTree.ParseText(item.Text,cancellationToken:ct)));
        }
        projects=new ProjectModels(inventory,trees,ct);
        compilation=CSharpSemantics.CreateCompilation(trees.Values.Select(t=>t.Tree));
    }

    internal SemanticModel? Bind(Item item) =>
        trees.TryGetValue(item.Path,out var entry) && entry.Text==item.Text
            ? Model(item.Path,entry.Tree) : null;

    SemanticModel Model(string path,SyntaxTree tree) =>
        (projects?.HasProjects==true ? projects.For(path) : compilation)?.GetSemanticModel(tree) ?? CSharpSemantics.Bind(tree);

    Dictionary<SyntaxTree,HashSet<TextSpan>> FindSensitiveConstants()
    {
        var result=new Dictionary<SyntaxTree,HashSet<TextSpan>>();
        if (projects==null) return result;
        var owners=trees.ToDictionary(p=>p.Value.Tree,p=>p.Key);
        var models=new Dictionary<SyntaxTree,SemanticModel>();
        SemanticModel Get(SyntaxTree tree) => models.TryGetValue(tree,out var m) ? m :
            models[tree]=Model(owners[tree],tree);
        var flow=new SensitiveFlow(Get,result,cancellation,owners.Keys);
        foreach (var (path,entry) in trees)
        {
            cancellation.ThrowIfCancellationRequested();
            SemanticModel? legacy=null;
            foreach (var expression in entry.Tree.GetRoot().DescendantNodes().OfType<ExpressionSyntax>())
            {
                cancellation.ThrowIfCancellationRequested();
                if (expression is AssignmentExpressionSyntax {Left:ElementAccessExpressionSyntax or ImplicitElementAccessSyntax} write &&
                    (Scanner.SensitiveIndexerWrite(write,Get(entry.Tree)) ||
                     Scanner.SensitiveIndexerWrite(write,legacy??=compilation!.GetSemanticModel(entry.Tree))))
                    flow.Trace(write.Right);
                if (!Scanner.HasSensitiveTarget(expression)) continue;
                if (expression is not LiteralExpressionSyntax) flow.Trace(expression);
                if (expression is not (IdentifierNameSyntax or MemberAccessExpressionSyntax)) continue;
                // Retain the previous inventory-wide constant check as an extra
                // deny-only pass even for unsupported project references.
                var symbol=(legacy??=compilation!.GetSemanticModel(entry.Tree)).GetSymbolInfo(expression).Symbol;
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

    internal string? Component(string path)=>projects?.Component(path);

    internal SemanticModel BindFragment(SyntaxTree tree,string path="") =>
        (projects?.HasProjects==true ? projects.For(path) : compilation)?.AddSyntaxTrees(tree).GetSemanticModel(tree) ?? CSharpSemantics.Bind(tree);
}
