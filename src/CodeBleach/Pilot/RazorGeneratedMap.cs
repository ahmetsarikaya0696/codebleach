using Microsoft.AspNetCore.Razor.Language;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace CodeBleach.Pilot;

// Design-time C# puts local declarations and later display expressions into
// the same method. A fragment parsed in isolation cannot prove this binding.
// Keep only exact, non-overlapping C# spans also identified by the Razor IR.
internal sealed class RazorGeneratedMap
{
    readonly record struct Region(TextSpan Span,int GeneratedStart,string Label);
    readonly List<Region> regions=[];
    readonly HashSet<TextSpan> fragments=[];
    SyntaxNode? generated;

    internal void Markup(int start,int length,string label) =>
        regions.Add(new(new TextSpan(start,length),-1,label));

    internal void Fragment(int start,int length) => fragments.Add(new(start,length));

    internal void Bind(RazorCodeDocument doc,Item file,string path,SolutionSymbols? symbols,
        HashSet<(int Start,int Length)> members,CancellationToken ct)
    {
        if (fragments.Count>0)
        {
            var code=doc.GetCSharpDocument();
            if (code.GeneratedCode.Length<=8*1024*1024 && code.SourceMappings.Count<=16384 &&
                !code.Diagnostics.Any(d=>d.Severity==RazorDiagnosticSeverity.Error))
                MapCode(code,file,path,symbols,members,ct);
        }
        regions.Sort((a,b)=>a.Span.Start.CompareTo(b.Span.Start));
    }

    void MapCode(RazorCSharpDocument code,Item file,string path,SolutionSymbols? symbols,
        HashSet<(int Start,int Length)> members,CancellationToken ct)
    {
        var source=code.GeneratedCode;
        var tree=CSharpSyntaxTree.ParseText(source,cancellationToken:ct);
        generated=tree.GetRoot(ct);
        if (generated.ContainsDiagnostics || generated.ContainsSkippedText) return;
        SemanticModel? model=null;
        int end=0;
        foreach (var map in code.SourceMappings.OrderBy(m=>m.OriginalSpan.AbsoluteIndex))
        {
            ct.ThrowIfCancellationRequested();
            var original=map.OriginalSpan;
            var target=map.GeneratedSpan;
            int start=original.AbsoluteIndex, length=original.Length;
            if (original.FilePath!=path || start<end || length<=0 || length!=target.Length ||
                start>file.Text.Length-length || target.AbsoluteIndex<0 || target.AbsoluteIndex>source.Length-length ||
                !fragments.Contains(new(start,length)) ||
                !file.Text.AsSpan(start,length).SequenceEqual(source.AsSpan(target.AbsoluteIndex,length))) continue;
            end=start+length;
            regions.Add(new(new(start,length),target.AbsoluteIndex,"razor-generated-code"));
            var fragment=file.Text.Substring(start,length);
            if (!fragment.Contains('.')) continue;
            model??=symbols?.BindFragment(tree,file.Path) ?? CSharpSemantics.Bind(tree);
            foreach (var hit in Scanner.BoundMembers(model,fragment,target.AbsoluteIndex))
                members.Add((start+hit.Start,hit.Length));
        }
    }

    // Diagnostics never return source spelling, compiler messages or paths.
    internal string ContextAt(int offset)
    {
        int lo=0,hi=regions.Count-1;
        while (lo<=hi)
        {
            int i=lo+(hi-lo)/2;
            var region=regions[i];
            if (offset<region.Span.Start) hi=i-1;
            else if (offset>=region.Span.End) lo=i+1;
            else
            {
                if (region.GeneratedStart<0 || generated==null) return region.Label;
                int at=region.GeneratedStart+(offset-region.Span.Start);
                var token=generated.FindToken(at);
                if (!token.Span.Contains(at)) return "razor-generated-trivia";
                return token.Parent switch
                {
                    LiteralExpressionSyntax=>"razor-generated-literal",
                    InterpolatedStringTextSyntax=>"razor-generated-interpolated",
                    IdentifierNameSyntax { Parent:MemberAccessExpressionSyntax }=>"razor-generated-member",
                    _=>region.Label
                };
            }
        }
        return "razor-unmapped";
    }
}
