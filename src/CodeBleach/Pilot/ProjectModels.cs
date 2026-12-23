using CodeBleach.Solutions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace CodeBleach.Pilot;

// Static subset of MSBuild. Resolve only inventory entries, never open a path
// from an item or evaluate an import, property function, task or analyzer.
internal sealed class ProjectModels
{
    readonly Dictionary<string,CSharpCompilation> models=new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string,string?> directories=new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string,SyntaxTree> sources=new(StringComparer.OrdinalIgnoreCase);
    internal bool HasProjects {get;}
    static string Folder(string path)=>path[..(path.LastIndexOf('/')+1)];
    string? Owner(string path)
    {
        var dir=Folder(path);
        while (true)
        {
            if (directories.TryGetValue(dir,out var project)) return project;
            if (dir.Length==0) return null;
            dir=Folder(dir[..^1]);
        }
    }

    static string? Resolve(string project,string value)
    {
        value=value.Replace('\\','/');
        if (value.StartsWith('/') || value.IndexOfAny(['$',':','*','?',';','%','@'])>=0) return null;
        var parts=new List<string>();
        foreach (var part in (Folder(project)+value).Split('/'))
        {
            if (part is "" or ".") continue;
            if (part=="..")
            {
                if (parts.Count==0) return null;
                parts.RemoveAt(parts.Count-1);
            }
            else parts.Add(part);
        }
        return string.Join('/',parts);
    }

    internal ProjectModels(Item[] items,Dictionary<string,(string Text,SyntaxTree Tree)> trees,CancellationToken ct)
    {
        var projects=items.Where(i=>i.Decision=="text" && i.Path.EndsWith(".csproj",StringComparison.OrdinalIgnoreCase)).ToArray();
        HasProjects=projects.Length>0;
        if (projects.Length>256) return;
        var imports=new Dictionary<string,SyntaxTree>(StringComparer.OrdinalIgnoreCase);
        var edges=new Dictionary<string,List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in projects)
        {
            ct.ThrowIfCancellationRequested();
            if (!directories.TryAdd(Folder(p.Path),p.Path)) directories[Folder(p.Path)]=null;
            var refs=edges[p.Path]=[];
            try
            {
                using var stream=new MemoryStream(p.Bytes);
                var xml=SolutionGraph.Xml(stream);
                if (xml.Root?.Name.LocalName!="Project") continue;
                // Only literal, unconditional SDK defaults. Never inject arbitrary project text.
                var sdk=(string?)xml.Root.Attribute("Sdk");
                if (sdk is "Microsoft.NET.Sdk" or "Microsoft.NET.Sdk.Web" &&
                    !xml.Descendants().Any(n=>n.Name.LocalName is "Using" or "Import") &&
                    xml.Descendants().Where(n=>n.Name.LocalName=="ImplicitUsings").Take(2).ToArray() is [var setting] &&
                    setting.Parent?.Name.LocalName=="PropertyGroup" && setting.Parent.Parent==xml.Root &&
                    !setting.HasElements && !setting.HasAttributes && !setting.Parent.HasAttributes &&
                    setting.Value.Trim().ToLowerInvariant() is "enable" or "true")
                {
                    const string core="global using System; global using System.Collections.Generic; global using System.IO; "+
                        "global using System.Linq; global using System.Net.Http; global using System.Threading; global using System.Threading.Tasks;";
                    const string web="global using Microsoft.Extensions.Configuration; global using Microsoft.Extensions.DependencyInjection;";
                    imports[p.Path]=CSharpSyntaxTree.ParseText(core+(sdk=="Microsoft.NET.Sdk.Web" ? web : ""),cancellationToken:ct);
                }
                foreach (var e in xml.Descendants().Where(n=>n.Name.LocalName=="ProjectReference"))
                {
                    if (e.AncestorsAndSelf().Any(n=>n.Attribute("Condition")!=null || n.Name.LocalName is "Choose" or "Target") ||
                        e.Parent?.Name.LocalName!="ItemGroup" || e.Parent.Parent!=xml.Root ||
                        e.Elements().Any() || e.Attributes().Any(a=>a.Name.LocalName!="Include") ||
                        e.Attribute("Include") is not {} include) continue;
                    if (Resolve(p.Path,include.Value) is {} path && refs.Count<256) refs.Add(path);
                }
            }
            catch (System.Xml.XmlException) { /* no reference proof */ }
        }
        var groups=new Dictionary<string,List<SyntaxTree>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path,entry) in trees)
        {
            sources[path]=entry.Tree;
            if (Owner(path) is not {} project) continue;
            if (!groups.TryGetValue(project,out var list)) groups[project]=list=[];
            list.Add(entry.Tree);
        }
        var pending=new HashSet<string>(edges.Keys,StringComparer.OrdinalIgnoreCase);
        while (pending.Count>0)
        {
            ct.ThrowIfCancellationRequested();
            var ready=pending.Where(p=>!edges[p].Any(pending.Contains)).ToArray();
            if (ready.Length==0) break; // cycles cannot provide a proof
            foreach (var project in ready)
            {
                pending.Remove(project);
                var references=edges[project].Where(models.ContainsKey).Distinct(StringComparer.OrdinalIgnoreCase)
                    .Select(r=>models[r].ToMetadataReference());
                var sourcesForProject=groups.GetValueOrDefault(project) ?? [];
                if (imports.TryGetValue(project,out var defaults)) sourcesForProject.Add(defaults);
                models[project]=CSharpSemantics.CreateCompilation(sourcesForProject)
                    .WithAssemblyName("SourceProject"+models.Count).AddReferences(references);
            }
        }
    }

    internal CSharpCompilation? For(string path) =>
        Owner(path) is {} project ? models.GetValueOrDefault(project) : null;

    internal string? Component(string path)
    {
        if (!sources.TryGetValue(path+".cs",out var tree) || For(path) is not {} model ||
            !model.ContainsSyntaxTree(tree)) return null;
        var component=Path.GetFileNameWithoutExtension(path);
        var declarations=tree.GetRoot().DescendantNodes().OfType<ClassDeclarationSyntax>().Where(c=>
            c.Identifier.ValueText==component && c.Modifiers.Any(SyntaxKind.PartialKeyword) &&
            c.TypeParameterList==null && c.Parent is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax).ToArray();
        if (declarations is not [var cls] || model.GetSemanticModel(tree).GetDeclaredSymbol(cls) is not {} type) return null;
        string ns=type.ContainingNamespace.IsGlobalNamespace ? "" : "namespace "+type.ContainingNamespace.ToDisplayString()+"; ";
        return ns+"partial class "+cls.Identifier.Text+" { ";
    }
}
