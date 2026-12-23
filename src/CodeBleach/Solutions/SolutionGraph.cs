using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using CodeBleach.Pilot;

namespace CodeBleach.Solutions;

// Read declarative project metadata only. Never invoke MSBuild, restore or project tasks on the input.
public sealed class SolutionGraph
{
    static readonly StringComparer IgnoreCase = StringComparer.OrdinalIgnoreCase;
    readonly HashSet<string> required = new(IgnoreCase);
    readonly HashSet<string> projects = new(IgnoreCase);
    readonly HashSet<string> folders = new(IgnoreCase);
    readonly HashSet<string> evaluated = new(IgnoreCase);
    readonly Dictionary<string,string> versions = new(IgnoreCase);
    readonly List<(string Id,string? Version)> requests = [];
    public string Root { get; }
    public string Entry { get; }
    public HashSet<string> Feeds { get; } = new(IgnoreCase);
    public HashSet<string> Prefixes { get; } = new(IgnoreCase);
    public IReadOnlyCollection<string> Projects => projects;
    public IEnumerable<(string Id,string? Version)> References =>
        requests.Select(r => (r.Id, r.Version ?? versions.GetValueOrDefault(r.Id))).Distinct();

    public static XDocument Xml(Stream stream)
    {
        using var reader = XmlReader.Create(stream,new XmlReaderSettings
        {
            DtdProcessing=DtdProcessing.Prohibit, XmlResolver=null, MaxCharactersInDocument=4194304
        });
        return XDocument.Load(reader,LoadOptions.PreserveWhitespace);
    }

    internal bool SkipLocalNuget { get; }

    public SolutionGraph(string solution,string? root = null,bool skipLocalNuget=false)
    {
        SkipLocalNuget=skipLocalNuget;
        solution = Path.GetFullPath(solution);
        Root = Inventory.Root(root ?? Path.GetDirectoryName(solution)!);
        if (!solution.EndsWith(".slnx",StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
        Entry = Require(solution);
        var doc = Open(Entry);
        if (doc.Root?.Name.LocalName != "Solution") throw new InvalidDataException();
        Prefixes.Add(Path.GetFileNameWithoutExtension(Entry).Split('.')[0]);
        foreach (var element in doc.Descendants())
        {
            if (element.Name.LocalName == "Project")
                Project(Relative(Entry,(string?)element.Attribute("Path") ?? throw new InvalidDataException()));
            if (element.Name.LocalName == "File" && element.Attribute("Path") is { } path)
                Require(Relative(Entry,path.Value));
        }
        if (projects.Count == 0) throw new InvalidDataException();
    }

    string Require(string full)
    {
        string path=Path.GetRelativePath(Root,full).Replace('\\','/');
        string resolved=Inventory.Resolve(Root,path);
        if (!File.Exists(resolved)) throw Inventory.Failure("MISSING_REFERENCE",path);
        if (new FileInfo(resolved).Length > 4194304) throw Inventory.Failure("REFERENCE_TOO_LARGE",path);
        required.Add(path);
        return path;
    }

    XDocument Open(string path)
    {
        using var input=File.OpenRead(Inventory.Resolve(Root,path));
        return Xml(input);
    }

    string Relative(string document,string value)
    {
        value=value.Replace('\\','/');
        if (string.IsNullOrWhiteSpace(value) || value.IndexOfAny(['*','?','$',';',':'])>=0 ||
            Path.IsPathRooted(value)) throw new InvalidDataException();
        return Path.GetFullPath(value,Path.GetDirectoryName(Path.Combine(Root,document))!);
    }

    void Project(string full)
    {
        string project=Require(full);
        if (!project.EndsWith(".csproj",StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
        if (!projects.Add(project)) return;
        var directory=Path.GetDirectoryName(full)!;
        string folder=Path.GetRelativePath(Root,directory).Replace('\\','/');
        folders.Add(folder=="." ? "" : folder+"/");
        var parents = new Stack<string>();
        for (var dir=directory;;dir=Path.GetDirectoryName(dir)!)
        {
            parents.Push(dir);
            if (IgnoreCase.Equals(dir,Root)) break;
        }
        var properties=new Dictionary<string,string>(IgnoreCase);
        foreach (var dir in parents)
        {
            foreach (var file in Directory.EnumerateFiles(dir))
            {
                var name=Path.GetFileName(file).ToLowerInvariant();
                if (!SkipLocalNuget && name=="nuget.config")
                {
                    var config=Require(file);
                    foreach (var source in Open(config).Descendants("packageSources").Elements("add"))
                        if (source.Attribute("value") is { } value) Feed(dir,value.Value);
                }
                if (name is "global.json" or ".editorconfig") Require(file);
            }
            foreach (string name in new[]{"Directory.Build.props","Directory.Packages.props","Directory.Build.targets"})
            {
                string path=Path.Combine(dir,name);
                if (File.Exists(path)) Evaluate(Require(path),project,properties);
            }
        }
        Evaluate(project,project,properties);
    }

    void Feed(string dir,string value)
    {
        if (value.StartsWith("https://",StringComparison.OrdinalIgnoreCase) ||
            value.StartsWith("http://",StringComparison.OrdinalIgnoreCase)) return;
        if (value.StartsWith("file:",StringComparison.OrdinalIgnoreCase)) value=new Uri(value).LocalPath;
        string path=Path.GetFullPath(value.Replace('\\','/'),dir);
        if (Directory.Exists(path)) Feeds.Add(Inventory.Root(path));
    }

    void Evaluate(string file,string project,Dictionary<string,string> props)
    {
        if (!evaluated.Add(project+"|"+file)) return;
        var doc=Open(file);
        // MSBuild imports are relative to their declaring file, items to the project.
        // Keep the anchor in property values until their use site is known.
        const string projectAnchor="$(MSBuildProjectDirectory)";
        string DirectoryOf(string path)=>Path.GetDirectoryName(Path.Combine(Root,path))!;
        var projectDir=DirectoryOf(project);
        string AnchoredDirectory(string path)=>
            projectAnchor+"/"+Path.GetRelativePath(projectDir,DirectoryOf(path))+"/";
        string Rebase(string value,string directory)=>value.Replace(projectAnchor,
            Path.GetRelativePath(directory,projectDir),StringComparison.OrdinalIgnoreCase);
        string Expand(string value) => Regex.Replace(value,@"\$\(([\w.]+)\)",m=>
            m.Groups[1].Value.ToUpperInvariant() switch
            {
                "MSBUILDTHISFILEDIRECTORY" => AnchoredDirectory(file),
                "SOLUTIONDIR" => AnchoredDirectory(Entry),
                "PROJECTDIR" => projectAnchor+"/",
                "MSBUILDPROJECTDIRECTORY" => projectAnchor,
                _ => props.GetValueOrDefault(m.Groups[1].Value,m.Value)
            });
        foreach (var e in doc.Descendants())
        {
            var tag=e.Name.LocalName;
            if (e.Parent?.Name.LocalName=="PropertyGroup" && !e.HasElements)
            {
                var value=Expand(e.Value.Trim());
                props[tag]=value;
                if (!SkipLocalNuget && tag is ("RestoreSources" or "RestoreAdditionalProjectSources"))
                    foreach (var feed in value.Split(';',StringSplitOptions.RemoveEmptyEntries))
                        Feed(projectDir,Rebase(feed,projectDir));
            }
            if (tag=="Import" && e.Attribute("Project") is { } import && e.Attribute("Sdk")==null)
            {
                var path=Rebase(Expand(import.Value),DirectoryOf(file));
                Evaluate(Require(Relative(file,path)),project,props);
            }
            var include=(string?)e.Attribute("Include");
            if (include==null) continue;
            include=Rebase(Expand(include),projectDir);
            if (tag=="ProjectReference") Project(Relative(project,include));
            if (tag is "Compile" or "Content" or "None" or "EmbeddedResource" or "AdditionalFiles" or "RazorComponent")
            {
                if (include.IndexOfAny(['*','?'])>=0 && !include.Contains("..")) continue;
                foreach (var value in include.Split(';',StringSplitOptions.RemoveEmptyEntries))
                    Require(Relative(project,value));
            }
            if (SkipLocalNuget || tag is not ("PackageReference" or "PackageVersion")) continue;
            string? version=(string?)e.Attribute("VersionOverride") ?? (string?)e.Attribute("Version")
                ?? e.Elements().FirstOrDefault(v=>v.Name.LocalName=="Version")?.Value;
            if (version!=null) version=Expand(version);
            if (tag=="PackageReference") requests.Add((include,version));
            else if (version!=null)
            {
                if (versions.TryGetValue(include,out var previous) && previous!=version) throw new InvalidDataException();
                versions[include]=version;
            }
        }
    }

    public List<Item> Read(CancellationToken ct=default,IEnumerable<string>? exclude=null,Action<string,string>? report=null,
        Action<string,string>? skipped=null, string[]? images=null)
    {
        var omitted=new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in exclude ?? [])
        {
            string relative=raw.Replace('\\','/').TrimEnd('/');
            if (!SkipLocalNuget || relative.Split('/').Any(part=>part is "" or "." or ".." || part.Contains(':')))
                throw Inventory.Failure("INVALID_EXCLUSION",relative);
            if (required.Any(f=>IgnoreCase.Equals(relative,f) || f.StartsWith(relative+"/",StringComparison.OrdinalIgnoreCase)))
                throw Inventory.Failure("REQUIRED_REFERENCE",relative);
            omitted.Add(relative);
        }
        bool Include(string path,bool directory)
        {
            if (omitted.Remove(path)) return false;
            if (required.Contains(path)) return true;
            if (directory && required.Any(f=>f.StartsWith(path+"/",StringComparison.OrdinalIgnoreCase))) return true;
            if (path.EndsWith(".nupkg",StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".snupkg",StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".slnx",StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".sln",StringComparison.OrdinalIgnoreCase)) return false;
            if (SkipLocalNuget && directory && Path.GetFileName(path).ToLowerInvariant() is
                "localnuget" or "local-packages" or "nupkgs") return false;
            if (directory && Feeds.Contains(Path.Combine(Root,path))) return false;
            if (directory && folders.Any(f=>path.StartsWith(f,StringComparison.OrdinalIgnoreCase)) &&
                !folders.Contains(path+"/") && !File.GetAttributes(Path.Combine(Root,path)).HasFlag(FileAttributes.ReparsePoint) &&
                Directory.EnumerateFiles(Path.Combine(Root,path),"*.csproj").Any()) return false;
            return folders.Any(f=>path.StartsWith(f,StringComparison.OrdinalIgnoreCase));
        }
        bool SkipFile(string path)
        {
            if (required.Contains(path) || images?.Contains(path)==true) return false;
            var reason=SourceExclusions.Reason(path);
            if (reason==null) return false;
            skipped!(reason,path);
            return true;
        }
        var files=Inventory.Read(Root,ct,include:Include,report:report,skipFile:skipped==null ? null : SkipFile);
        if (omitted.Count>0) throw Inventory.Failure("EXCLUSION_NOT_FOUND",omitted.First());
        var missing=required.Except(files.Select(f=>f.Path),IgnoreCase).FirstOrDefault();
        if (missing!=null) throw Inventory.Failure("MISSING_REFERENCE",missing);
        return files;
    }
}
