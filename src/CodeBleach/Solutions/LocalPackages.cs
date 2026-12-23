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
    sealed record Origin(NuGetVersion Version,bool Public,string Archive);
    readonly Dictionary<string,List<Origin>> restored = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> PublicIds { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<LocalPackage> Selected { get; } = [];


    public LocalPackages(SolutionGraph graph,CancellationToken ct=default)
    {
        feeds=graph.Feeds;
        if (graph.SkipLocalNuget) return;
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
            if (!File.Exists(assets)) continue;
            if (new FileInfo(assets).Length>64*1024*1024) throw new InvalidDataException();
            using var doc=JsonDocument.Parse(File.ReadAllBytes(assets));
            if (!doc.RootElement.TryGetProperty("packageFolders",out var roots) ||
                !doc.RootElement.TryGetProperty("libraries",out var libraries)) continue;
            var folders=roots.EnumerateObject().Select(x=>x.Name).Where(path=>
                Path.IsPathFullyQualified(path) && Directory.Exists(path)).Select(path=>Inventory.Root(path)).ToArray();
            foreach (var library in libraries.EnumerateObject())
            {
                ct.ThrowIfCancellationRequested();
                if (library.Value.GetProperty("type").GetString()!="package") continue;
                var key=library.Name.Split('/');
                if (key.Length!=2) throw new InvalidDataException();
                var id=key[0];
                LocalPackage.ValidateId(id);
                var version=NuGetVersion.Parse(key[1]);
                if (!restored.TryGetValue(id,out var entries)) restored[id]=entries=[];
                // Each project's own cache must establish the source. A previous project
                // referencing the same identity is not proof of origin for this restore.
                var origin=folders.Select(folder=>ReadOrigin(folder,id,version))
                    .FirstOrDefault(item=>item!=null) ?? throw new InvalidDataException();
                if (entries.Any(o=>o.Public!=origin.Public)) throw new InvalidDataException();
                if (!entries.Contains(origin)) entries.Add(origin);
                if (origin.Public) PublicIds.Add(id);
            }
        }

        var pending=new Queue<(string Id,string? Range)>(graph.References);
        while (pending.TryDequeue(out var request))
        {
            ct.ThrowIfCancellationRequested();
            LocalPackage.ValidateId(request.Id);
            var range=request.Range==null ? VersionRange.All : VersionRange.Parse(request.Range);
            // An actual restore takes precedence over any same-ID mirror in a feed.
            var origins=restored.TryGetValue(request.Id,out var resolved) ? resolved : Cached(request.Id);
            var matching=origins.Where(o=>range.Satisfies(o.Version)).ToList();
            var best=range.FindBestMatch(matching.Select(o=>o.Version));
            List<LocalPackage> found;
            if (best!=null && (resolved!=null || best==range.MinVersion || range.IsFloating))
            {
                var exact=matching.Where(o=>o.Version==best).ToList();
                if (exact.Any(o=>o.Public))
                {
                    if (exact.Any(o=>!o.Public) || Selected.Any(p=>StringComparer.OrdinalIgnoreCase.Equals(p.Id,request.Id)))
                        throw new InvalidDataException();
                    PublicIds.Add(request.Id);
                    continue;
                }
                found=exact.Select(o=>LocalPackage.Open(o.Archive)).ToList();
                if (found.Any(p=>!StringComparer.OrdinalIgnoreCase.Equals(p.Id,request.Id) || p.Version!=best))
                    throw new InvalidDataException();
            }
            else
            {
                if (resolved!=null || matching.Any(o=>o.Public)) throw new InvalidDataException();
                found=Find(request.Id,ct);
                if (found.Count==0) found=matching.Select(o=>LocalPackage.Open(o.Archive)).ToList();
            }
            if (PublicIds.Contains(request.Id) || found.Any(p=>!StringComparer.OrdinalIgnoreCase.Equals(p.Id,request.Id)))
                throw new InvalidDataException();
            var match=range.FindBestMatch(found.Select(p=>p.Version)) ?? throw new InvalidDataException();
            var choices=found.Where(p=>p.Version==match).ToList();
            if (choices.Count>1 && choices.Select(p=>Ledger.Hash(File.ReadAllBytes(p.File))).Distinct().Count()>1)
                throw new InvalidDataException();
            var package=choices.First();
            // Reading a cached archive again creates fresh XML nodes. Deduplicate by
            // NuGet identity only after validating the candidate archives above.
            if (Selected.Any(p=>p.Version==package.Version &&
                StringComparer.OrdinalIgnoreCase.Equals(p.Id,package.Id))) continue;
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
        return list;
    }

    List<Origin> Cached(string id)
    {
        var result=new List<Origin>();
        foreach (var root in cacheRoots)
        {
            var dir=Inventory.Root(Path.Combine(root,id.ToLowerInvariant()));
            if (!Directory.Exists(dir)) continue;
            foreach (var folder in Directory.EnumerateDirectories(dir))
                if (NuGetVersion.TryParse(Path.GetFileName(folder),out var version) &&
                    ReadOrigin(root,id,version) is { } origin) result.Add(origin);
        }
        return result;
    }

    static Origin? ReadOrigin(string root,string id,NuGetVersion version)
    {
        var name=id.ToLowerInvariant();
        var number=version.ToNormalizedString().ToLowerInvariant();
        var folder=Inventory.Root(Path.Combine(root,name,number));
        var metadata=Inventory.Resolve(folder,".nupkg.metadata");
        if (!File.Exists(metadata)) return null;
        if (new FileInfo(metadata).Length>65536) throw new InvalidDataException();
        using var doc=JsonDocument.Parse(File.ReadAllBytes(metadata));
        if (!doc.RootElement.TryGetProperty("source",out var source) ||
            source.GetString() is not string location || string.IsNullOrWhiteSpace(location))
            throw new InvalidDataException();
        bool isPublic=false;
        if (!Path.IsPathFullyQualified(location))
        {
            if (!Uri.TryCreate(location,UriKind.Absolute,out var uri) ||
                uri.Scheme is not ("file" or "http" or "https")) throw new InvalidDataException();
            var host=uri.IdnHost.TrimEnd('.').ToLowerInvariant();
            isPublic=(uri.Scheme is "http" or "https") && (host is "nuget.org" or "www.nuget.org" or "api.nuget.org");
        }
        return new(version,isPublic,Inventory.Resolve(folder,name+"."+number+".nupkg"));
    }
}
