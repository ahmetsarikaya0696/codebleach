using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.FlowAnalysis;
using Microsoft.CodeAnalysis.Operations;
using Microsoft.CodeAnalysis.Text;

namespace CodeBleach.Pilot;

// Backward may-analysis. A write can stop a path only when the compiler
// represents a direct reassignment in a regular method body. Initializers
// remain independently protected by SensitiveFlow (including overwritten ones).
internal sealed class FlowDefinitions(CancellationToken ct)
{
    readonly Dictionary<SyntaxNode,Body> bodies=[];
    readonly CancellationToken cancellation=ct;
    int budget=2_000_000;

    void Step()
    {
        cancellation.ThrowIfCancellationRequested();
        if (--budget<0) throw new InvalidDataException("FLOW_LIMIT");
    }

    public void Enqueue(SemanticModel model,ExpressionSyntax use,ISymbol symbol,Queue<ExpressionSyntax> queue)
    {
        var owner=use.Ancestors().FirstOrDefault(n=>n is BaseMethodDeclarationSyntax or AccessorDeclarationSyntax)
            ?? use.SyntaxTree.GetRoot(cancellation);
        if (!bodies.TryGetValue(owner,out var body)) bodies[owner]=body=new Body(owner,model,this);
        body.Enqueue(use,symbol,queue,this);
    }

    sealed class Body
    {
        readonly Dictionary<ISymbol,List<AssignmentExpressionSyntax>> writes=new(SymbolEqualityComparer.Default);
        readonly Dictionary<TextSpan,(BasicBlock Block,int Order)> reads=[];
        readonly Dictionary<int,List<(int Order,AssignmentExpressionSyntax Write)>> byBlock=[];
        readonly HashSet<TextSpan> indexed=[];
        readonly bool conservative;

        public Body(SyntaxNode owner,SemanticModel model,FlowDefinitions analysis)
        {
            foreach (var node in owner.DescendantNodes())
            {
                analysis.Step();
                if (node is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax or
                    TryStatementSyntax or RefExpressionSyntax) conservative=true;
                if (node is not AssignmentExpressionSyntax write) continue;
                if (!write.IsKind(SyntaxKind.SimpleAssignmentExpression)) conservative=true;
                // For deconstruction retain the complete right side for each local.
                if (write.Left is TupleExpressionSyntax) conservative=true;
                if (write.Left is not (IdentifierNameSyntax or TupleExpressionSyntax or ParenthesizedExpressionSyntax)) continue;
                foreach (var id in write.Left.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>())
                {
                    var target=model.GetSymbolInfo(id,analysis.cancellation).Symbol;
                    if (target is not (ILocalSymbol or IParameterSymbol)) continue;
                    if (!writes.TryGetValue(target,out var list)) writes[target]=list=[];
                    list.Add(write);
                }
            }
            // Roslyn predecessor edges omit some exceptional, nested and captured
            // flows. Never discard possible source expressions in those cases.
            if (writes.Count==0 || conservative || owner is CompilationUnitSyntax || owner.ContainsDiagnostics ||
                model.GetOperation(owner,analysis.cancellation) is not (IMethodBodyOperation or IConstructorBodyOperation)) return;
            var graph=ControlFlowGraph.Create(owner,model,analysis.cancellation);
            if (graph==null || graph.Blocks.Length>4096) return;
            foreach (var block in graph.Blocks)
            {
                int order=0;
                foreach (var op in block.Operations) Index(op);
                if (block.BranchValue is {} branch) Index(branch);

                void Index(IOperation root)
                {
                    foreach (var operation in root.DescendantsAndSelf())
                    {
                        analysis.Step();
                        if (operation is ILocalReferenceOperation or IParameterReferenceOperation)
                            reads[operation.Syntax.Span]=(block,order);
                        if (operation is not ISimpleAssignmentOperation {Syntax:AssignmentExpressionSyntax write} ||
                            write.Left is not IdentifierNameSyntax || !indexed.Add(write.Span)) continue;
                        if (!byBlock.TryGetValue(block.Ordinal,out var list)) byBlock[block.Ordinal]=list=[];
                        list.Add((order,write));
                    }
                    order++;
                }
            }
        }

        public void Enqueue(ExpressionSyntax use,ISymbol symbol,Queue<ExpressionSyntax> queue,FlowDefinitions analysis)
        {
            if (!writes.TryGetValue(symbol,out var candidates)) return;
            var spans=new HashSet<TextSpan>();
            foreach (var candidate in candidates)
            {
                analysis.Step();
                spans.Add(candidate.Span);
            }
            if (!reads.TryGetValue(use.Span,out var read) || !spans.IsSubsetOf(indexed))
            {
                foreach (var candidate in candidates) queue.Enqueue(candidate.Right);
                return;
            }
            var pending=new Stack<(BasicBlock Block,int Before)>();
            var seen=new HashSet<int>();
            pending.Push((read.Block,read.Order));
            while (pending.TryPop(out var walk))
            {
                analysis.Step();
                bool killed=false;
                if (byBlock.TryGetValue(walk.Block.Ordinal,out var blockWrites))
                {
                    for (int i=blockWrites.Count-1;i>=0;i--)
                    {
                        analysis.Step();
                        var (order,write)=blockWrites[i];
                        if (order>walk.Before || !spans.Contains(write.Span)) continue;
                        queue.Enqueue(write.Right);
                        // Same-operation assignments may execute before or after
                        // the read. Include them, and keep looking for prior writes.
                        if (order<walk.Before && write.Parent is ExpressionStatementSyntax)
                        {
                            killed=true;
                            break;
                        }
                    }
                }
                if (killed) continue;
                foreach (var edge in walk.Block.Predecessors)
                    if (seen.Add(edge.Source.Ordinal)) pending.Push((edge.Source,int.MaxValue));
            }
        }
    }
}
