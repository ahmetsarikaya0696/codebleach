using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using CodeBleach.Pilot;
using NuGet.Versioning;

namespace CodeBleach.Solutions;

public record LocalPackage(string Id, NuGetVersion Version, string File, XElement? Dependencies)
{
    static readonly Regex Identifier = new(@"^[a-zA-Z0-9_][a-zA-Z0-9_.-]{0,99}$", RegexOptions.CultureInvariant);
    public static void ValidateId(string id)
    {
        if (!Identifier.IsMatch(id) || id.Contains("..") || id.EndsWith('.')) throw new InvalidDataException();
    }

    public static LocalPackage Open(string path)
    {
        if (new FileInfo(path).Length > 64*1024*1024) throw new InvalidDataException();
        using var zip=ZipFile.OpenRead(path);
        if (zip.Entries.Count > 2048 || zip.Entries.Sum(e=>e.Length)>128L*1024*1024) throw new InvalidDataException();
        var entry=zip.Entries.Single(e=>e.FullName.EndsWith(".nuspec",StringComparison.OrdinalIgnoreCase));
        using var stream=entry.Open();
        var metadata=SolutionGraph.Xml(stream).Descendants().Single(e=>e.Name.LocalName=="metadata");
        string Field(string name)=>metadata.Elements().Single(e=>e.Name.LocalName==name).Value.Trim();
        var id=Field("id");
        ValidateId(id);
        return new(id,NuGetVersion.Parse(Field("version")),path,
            metadata.Elements().SingleOrDefault(e=>e.Name.LocalName=="dependencies"));
    }

    public IEnumerable<(string Id,string? Range)> Children()
    {
        if (Dependencies==null) yield break;
        foreach (var node in Dependencies.Descendants().Where(e=>e.Name.LocalName=="dependency"))
            yield return ((string?)node.Attribute("id") ?? throw new InvalidDataException(),(string?)node.Attribute("version"));
    }
}

public sealed class LocalPackages
{
    readonly HashSet<string> feeds;
    readonly HashSet<string> cacheRoots = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string,List<LocalPackage>> candidates = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> localIds = new(StringComparer.OrdinalIgnoreCase);
    public List<LocalPackage> Selected { get; } = [];
    public HashSet<string> External { get; } = new(StringComparer.OrdinalIgnoreCase);

    public LocalPackages(SolutionGraph graph,CancellationToken ct=default)
    {
        feeds=graph.Feeds;
        foreach (var folder in new[] {"packages","nupkgs","local-packages","LocalNuGet",".nuget/packages"})
        {
            var path=Path.Combine(graph.Root,folder);
            if (Directory.Exists(path)) feeds.Add(Inventory.Root(path));
        }
        var global=Environment.GetEnvironmentVariable("NUGET_PACKAGES") ??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".nuget","packages");
        if (Directory.Exists(global)) cacheRoots.Add(Inventory.Root(global));
        foreach (var project in graph.Projects)
        {
            var assets=Inventory.Resolve(graph.Root,Path.GetRelativePath(graph.Root,
                Path.Combine(Path.GetDirectoryName(Path.Combine(graph.Root,project))!,"obj","project.assets.json")).Replace('\\','/'));
            if (!File.Exists(assets) || new FileInfo(assets).Length>32*1024*1024) continue;
            using var doc=JsonDocument.Parse(File.ReadAllBytes(assets));
            if (doc.RootElement.TryGetProperty("packageFolders",out var roots))
                foreach (var path in roots.EnumerateObject())
                    if (Path.IsPathFullyQualified(path.Name) && Directory.Exists(path.Name)) cacheRoots.Add(Inventory.Root(path.Name));
        }

        var pending=new Queue<(string Id,string? Range)>(graph.References);
        while (pending.TryDequeue(out var request))
        {
            ct.ThrowIfCancellationRequested();
            LocalPackage.ValidateId(request.Id);
            var found=Find(request.Id,ct);
            if (found.Count==0)
            {
                if (localIds.Contains(request.Id)) throw new InvalidDataException();
                External.Add(request.Id);
                continue;
            }
            var range=VersionRange.Parse(request.Range ?? throw new InvalidDataException());
            var match=range.FindBestMatch(found.Select(p=>p.Version)) ?? throw new InvalidDataException();
            var choices=found.Where(p=>p.Version==match).ToList();
            if (choices.Count>1 && choices.Select(p=>Ledger.Hash(File.ReadAllBytes(p.File))).Distinct().Count()>1)
                throw new InvalidDataException();
            var package=choices.First();
            if (Selected.Contains(package)) continue;
            if (Selected.Count>=256) throw new InvalidDataException();
            Selected.Add(package);
            foreach (var child in package.Children()) pending.Enqueue(child);
        }
    }

    List<LocalPackage> Find(string id,CancellationToken ct)
    {
        if (candidates.TryGetValue(id,out var existing)) return existing;
        var list=candidates[id]=[];
        var paths=new HashSet<string>(StringComparer.Ordinal);
        void Add(string path)
        {
            ct.ThrowIfCancellationRequested();
            if (!paths.Add(path)) return;
            var package=LocalPackage.Open(path);
            if (package.Id.Equals(id,StringComparison.OrdinalIgnoreCase)) list.Add(package);
        }
        foreach (string root in feeds)
        {
            foreach (string path in Directory.EnumerateFiles(root,"*.nupkg"))
            {
                var name=Path.GetFileName(path);
                if (name.StartsWith(id+".",StringComparison.OrdinalIgnoreCase) &&
                    !name.EndsWith(".symbols.nupkg",StringComparison.OrdinalIgnoreCase))
                    Add(Inventory.Resolve(root,name));
            }
            foreach (string dir in Directory.EnumerateDirectories(root))
            {
                string name=Path.GetFileName(dir);
                if (!name.Equals(id,StringComparison.OrdinalIgnoreCase) &&
                    !name.StartsWith(id+".",StringComparison.OrdinalIgnoreCase)) continue;
                Inventory.Root(dir);
                foreach (var path in Directory.EnumerateFiles(dir,"*.nupkg"))
                    Add(Inventory.Resolve(dir,Path.GetFileName(path)));
                if (!name.Equals(id,StringComparison.OrdinalIgnoreCase)) continue;
                foreach (var version in Directory.EnumerateDirectories(dir))
                {
                    Inventory.Root(version);
                    foreach (var path in Directory.EnumerateFiles(version,"*.nupkg"))
                        Add(Inventory.Resolve(version,Path.GetFileName(path)));
                }
            }
        }
        if (list.Count!=0) return list;
        foreach (string root in cacheRoots)
        {
            string dir=Inventory.Root(Path.Combine(root,id.ToLowerInvariant()));
            if (!Directory.Exists(dir)) continue;
            foreach (string folder in Directory.EnumerateDirectories(dir))
            {
                Inventory.Root(folder);
                var metadata=Inventory.Resolve(folder,".nupkg.metadata");
                if (!File.Exists(metadata) || new FileInfo(metadata).Length>65536) continue;
                using var doc=JsonDocument.Parse(File.ReadAllBytes(metadata));
                if (!doc.RootElement.TryGetProperty("source",out var source) || source.GetString() is not string location ||
                    !(Path.IsPathFullyQualified(location) || location.StartsWith("file:",StringComparison.OrdinalIgnoreCase))) continue;
                localIds.Add(id);
                foreach (var path in Directory.EnumerateFiles(folder,"*.nupkg"))
                    Add(Inventory.Resolve(folder,Path.GetFileName(path)));
            }
        }
        return list;
    }
}
