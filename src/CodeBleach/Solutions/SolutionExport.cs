using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using CodeBleach.Pilot;

namespace CodeBleach.Solutions;

public static class SolutionExport
{
    const string Usage="codebleach <solution.slnx> [-o <new-directory>] [--rules <json>] [--root <source-root>] [--feed <local-directory> | --skip-local-nuget] [--gitleaks <executable>] [--state <private-directory>] [--snapshot] [--diagnostics] [--auto-exclude] [--redact-source] [--stub-blocked] [--list-excluded] [--exclude <relative-path>]";
    static readonly HashSet<string> FrameworkNames=new(StringComparer.OrdinalIgnoreCase)
        {"System","Microsoft","App","Client","Web","Api","Server","Shared","Tests","Solution","Core","Common","Library","Test","Services","Domain","Data","Program","Application","Infrastructure","Blazor","Model","Models","Service","Project","Sample"};

    public static int Run(string[] args)
    {
        if (args is ["--help"] or ["-h"]) { Console.WriteLine(Usage); return 0; }
        if (args.Length<1) { Console.Error.WriteLine(Usage); return 2; }
        string? output=null,root=null,rulesPath=null,state=null;
        string? scanner=Environment.GetEnvironmentVariable("CODEBLEACH_GITLEAKS");
        var feeds=new List<string>();
        var exclude=new List<string>();
        bool snapshot=false,partialCopy=false,redact=false,listExcluded=false,autoExclude=false,diagnostics=false,skipLocalNuget=false;
        for (int i=1;i<args.Length;i++)
        {
            if (args[i]=="--snapshot") { snapshot=true; continue; }
            if (args[i]=="--list-excluded") { listExcluded=true; continue; }
            if (args[i]=="--stub-blocked") { partialCopy=true; continue; }
            if (args[i]=="--redact-source") { redact=true; continue; }
            if (args[i]=="--auto-exclude") { autoExclude=true; continue; }
            if (args[i]=="--diagnostics") { diagnostics=true; continue; }
            if (args[i]=="--skip-local-nuget")
            {
                skipLocalNuget=true;
                continue;
            }
            if (i+1>=args.Length || args[i+1].StartsWith("--",StringComparison.Ordinal))
            {
                Console.Error.WriteLine(Usage);
                return 2;
            }
            switch (args[i])
            {
                case "-o" or "--output": output=args[i+1]; break;
                case "--state": state=args[i+1]; break;
                case "--root": root=args[i+1]; break;
                case "--rules": rulesPath=args[i+1]; break;
                case "--exclude": exclude.Add(args[i+1]); break;
                case "--feed": feeds.Add(args[i+1]); break;
                case "--gitleaks": scanner=args[i+1]; break;
                default: Console.Error.WriteLine(Usage); return 2;
            }
            i++;
        }
        if (snapshot && state==null) { Console.Error.WriteLine("--snapshot requires --state."); return 2; }
        if (partialCopy && !redact)
        {
            Console.Error.WriteLine("--stub-blocked requires --redact-source and creates an incomplete review copy.");
            return 2;
        }
        if (listExcluded && !autoExclude) { Console.Error.WriteLine(Usage); return 2; }
        if ((redact || autoExclude || exclude.Count>0) && !skipLocalNuget)
        {
            Console.Error.WriteLine("Exclusions and source redaction require --skip-local-nuget.");
            return 2;
        }
        if (skipLocalNuget && feeds.Count!=0)
        {
            Console.Error.WriteLine("Remove --feed when using --skip-local-nuget.");
            return 2;
        }
        using var stop=new CancellationTokenSource();
        void Cancel(object? sender,ConsoleCancelEventArgs e) { e.Cancel=true; stop.Cancel(); }
        Console.CancelKeyPress+=Cancel;
        string step="paths";
        try
        {
            var ct=stop.Token;
            var sourceRoot=Inventory.Root(root ?? Path.GetDirectoryName(Path.GetFullPath(args[0]))!);
            string destination=Inventory.Root(output ?? Path.Combine(Path.GetDirectoryName(sourceRoot)!,
                "CodeBleach-"+Guid.NewGuid().ToString("N")[..12]));
            string parent=Path.GetDirectoryName(destination)!;
            if (Directory.Exists(destination) || !Directory.Exists(parent)) throw new IOException();
            string head="local-copy";
            if (state!=null)
            {
                step=snapshot ? "protected Windows snapshot" : "protected Windows session (clean Git root required)";
                if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
                state=Inventory.Root(state);
                Inventory.Separate(sourceRoot,state,destination);
                head=snapshot ? "snapshot" : ProcessRunner.CleanHead(sourceRoot);
            }
            scanner=SolutionAudit.ResolveScanner(scanner,sourceRoot,destination);
            if (scanner==null)
            {
                Console.Error.WriteLine("Set CODEBLEACH_GITLEAKS or pass --gitleaks with a trusted absolute path outside the project.");
                return 2;
            }
            step="solution references";
            var graph=new SolutionGraph(args[0],root,skipLocalNuget);
            Inventory.Separate(graph.Root,destination);
            foreach (var feed in feeds)
            {
                if (!Directory.Exists(feed)) throw new DirectoryNotFoundException();
                graph.Feeds.Add(Inventory.Root(feed));
            }
            step="NuGet resolution";
            var packages=new LocalPackages(graph,ct);
            step="rules";
            if (rulesPath!=null && Path.GetFullPath(rulesPath).StartsWith(graph.Root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException();
            var input=rulesPath==null ? new Rules([],new()) :
                JsonSerializer.Deserialize<Rules>(File.ReadAllText(rulesPath),new JsonSerializerOptions
                {
                    UnmappedMemberHandling=System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,
                    AllowDuplicateProperties=false
                })!;
            var names=new HashSet<string>(input.Names,StringComparer.Ordinal);
            foreach (var value in graph.Prefixes.Concat(graph.Projects.Select(f=>Path.GetFileNameWithoutExtension(f).Split('.')[0]))
                .Concat(packages.Selected.Select(p=>p.Id.Split('.')[0])))
                if (!FrameworkNames.Contains(value) && Regex.IsMatch(value,@"^\p{L}[\p{L}\p{N}_-]+$")) names.Add(value);
            foreach (var pkg in packages.Selected)
                if (!names.Any(n=>pkg.Id.Contains(n,StringComparison.Ordinal))) names.Add(pkg.Id);
            if (names.Count==0) names.Add(Path.GetFileNameWithoutExtension(graph.Entry));
            var rules=input with { Names=names.Order(StringComparer.Ordinal).ToArray() };
            step="input inventory";
            void Report(string reason,string relative)
            {
                Console.Error.WriteLine($"Inventory: {reason}");
                if (diagnostics) Console.Error.WriteLine($"Local path (do not share): {JsonSerializer.Serialize(relative)}");
            }
            var counts=new SortedDictionary<string,int>();
            void Skipped(string category,string path)
            {
                counts[category]=counts.GetValueOrDefault(category)+1;
                if (listExcluded) Console.Error.WriteLine($"Excluded {category} (local only): {JsonSerializer.Serialize(path)}");
            }
            List<Item> files;
            try
            {
                files=graph.Read(ct,exclude,Report,autoExclude ? Skipped : null,rules.Images)
                    .Where(i=>i.Decision!="excluded" || rules.Images?.Contains(i.Path)==true).ToList();
            }
            finally
            {
                if (autoExclude)
                    Console.Error.WriteLine($"Auto-excluded {counts.Values.Sum()} files. "+
                        string.Join(", ",counts.Select(pair=>$"{pair.Key}={pair.Value}")));
            }
            step="project settings";
            // Never propagate deployment settings or local launch profiles by default.
            // An explicit per-file stub can preserve a reviewed application contract.
            var originals=new Dictionary<string,string>();
            var expressions=new Dictionary<string,ExpressionSlot[]>();
            var isolation=new Dictionary<string,Dictionary<string,int>>(StringComparer.Ordinal);
            var stubs=new Dictionary<string,string>(input.Stubs ?? new(),StringComparer.Ordinal);
            int replaced=0;
            foreach (var file in files.Where(i=>i.Decision=="text"))
            {
                var name=Path.GetFileName(file.Path);
                if (autoExclude && name.Equals("nlog.config",StringComparison.OrdinalIgnoreCase))
                {
                    if (stubs.TryAdd(file.Path,"<nlog />")) replaced++;
                }
                else if (autoExclude && name.Equals("efpt.config.json",StringComparison.OrdinalIgnoreCase))
                {
                    if (stubs.TryAdd(file.Path,"{}")) replaced++;
                }
                else if (Regex.IsMatch(name,@"^appsettings(?:\..+)?\.json$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))
                {
                    if (stubs.TryAdd(file.Path,"{}")) replaced++;
                }
                else if (name.Equals("launchSettings.json",StringComparison.OrdinalIgnoreCase))
                {
                    if (stubs.TryAdd(file.Path,"""{"profiles":{}}""")) replaced++;
                }
            }
            rules=rules with { Stubs=stubs };
            for (int i=0;i<files.Count;i++)
            {
                var file=files[i];
                if (file.Decision!="text" || !Regex.IsMatch(file.Path,@"\.(csproj|props|targets)$",RegexOptions.IgnoreCase)) continue;
                using var stream=new MemoryStream(file.Bytes);
                var document=SolutionGraph.Xml(stream);
                var settings=document.Descendants().Where(ProjectEdits.IsPrivateMetadata).ToArray();
                bool changed=false;
                foreach (var reference in document.Descendants().Where(e=>e.Name.LocalName is "PackageReference" or "PackageVersion"))
                {
                    if (reference.Attribute("Include") is not { } id) continue;
                    var localId=packages.Selected.FirstOrDefault(p=>p.Id.Equals(id.Value,StringComparison.OrdinalIgnoreCase))?.Id;
                    if (localId==null || localId==id.Value) continue;
                    id.Value=localId;
                    changed=true;
                }
                if (settings.Length==0 && !changed) continue;
                settings.Remove();
                if (state!=null) originals.Add(file.Path,Ledger.Hash(file.Bytes));
                files[i]=file with {Text=document.ToString(SaveOptions.DisableFormatting)};
            }
            if (redact)
            {
                step="source redaction";
                int changedFiles=0;
                var symbols=snapshot ? new SolutionSymbols(files,ct) : null;
                for (int i=0;i<files.Count;i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var file=files[i];
                    if (file.Decision!="text" || stubs.ContainsKey(file.Path)) continue;
                    var clean=SourceRedaction.Apply(file,ct,snapshot,symbols,snapshot ? expressions : null,snapshot ? isolation : null);
                    if (clean==file.Text) continue;
                    // Bind the pre-scrub bytes to the ledger. Preserve any earlier XML hash.
                    if (state!=null) originals.TryAdd(file.Path,Ledger.Hash(file.Bytes));
                    files[i]=file with { Text=clean };
                    changedFiles++;
                    if (diagnostics) Console.Error.WriteLine($"Redacted (local only): {JsonSerializer.Serialize(file.Path)}");
                }
                Console.Error.WriteLine($"Redacted values in {changedFiles} source files. Review changes before sharing.");
            }
            step="source masking";
            var failures=new SortedDictionary<string,int>();
            var byType=new SortedDictionary<string,int>(StringComparer.Ordinal);
            string? shape=null;
            void Block(string reason,string? path,int line)
            {
                failures[reason]=failures.GetValueOrDefault(reason)+1;
                if (path!=null)
                {
                    string extension=Path.GetExtension(path).ToLowerInvariant();
                    // Never print arbitrary suffixes from paths or user-provided rules.
                    string kind=extension is ".cs" or ".cshtml" or ".razor" or ".js" or ".ts" or ".ps1"
                        or ".config" or ".json" or ".sql" or ".html" or ".css" or ".scss" or ".csproj"
                        ? extension : "other";
                    string group=kind+" "+reason+(shape==null ? "" : " ["+shape+"]");
                    shape=null;
                    byType[group]=byType.GetValueOrDefault(group)+1;
                }
                if (diagnostics && path!=null)
                    Console.Error.WriteLine($"Blocked {reason} (local only): {JsonSerializer.Serialize(path)}"+
                        (line>0 ? $" line {line}" : ""));
            }
            void Summary()
            {
                foreach (var pair in byType.OrderByDescending(p=>p.Value))
                    Console.Error.WriteLine($"Blocked by type: {pair.Key}={pair.Value}");
                if (failures.Count>0)
                    Console.Error.WriteLine("Blocked: "+string.Join(", ",failures.Select(p=>$"{p.Key}={p.Value}")));
            }
            var omitted=new SortedDictionary<string,int>(StringComparer.Ordinal);
            var omittedPaths=new Dictionary<string,string>(StringComparer.Ordinal);
            var omittedDetails=new Dictionary<string,LockDetail>(StringComparer.Ordinal);
            void Detail(string path,Finding finding,string phase)
            {
                string shape=finding.Shape ?? "unclassified";
                int? line=finding.Line>0 ? finding.Line : null;
                if (!omittedDetails.TryGetValue(path,out var detail))
                    omittedDetails[path]=detail=new(phase,shape,line);
                if (detail.Findings.Count>=256) { detail.Truncated=true; return; }
                detail.Findings.Add(new(finding.Category ?? finding.Rule,shape,line,finding.SyntaxContext));
            }
            int trimmed=0;
            void Omit(string reason,string path)
            {
                omittedPaths[path]=reason;
                if (!omittedDetails.ContainsKey(path))
                    omittedDetails[path]=new(reason=="gitleaks" ? "external-audit" : "project-trim","unclassified",null);
                if (path.EndsWith(".csproj",StringComparison.OrdinalIgnoreCase)) trimmed++;
                else omitted[reason]=omitted.GetValueOrDefault(reason)+1;
                if (diagnostics) Console.Error.WriteLine($"Stubbed {reason} (local only): {JsonSerializer.Serialize(path)}");
            }
            void ReportOmissions()
            {
                if (trimmed>0) Console.Error.WriteLine($"Trimmed endpoint metadata in {trimmed} project files.");
                if (omitted.Count>0)
                    Console.Error.WriteLine($"Incomplete review copy. Stubbed {omitted.Values.Sum()} entire files. "+
                        string.Join(", ",omitted.Select(p=>$"{p.Key}={p.Value}")));
            }
            Ledger book;
            Item[] masked;
            try { (book,masked)=Mask.Prepare(graph.Root,head,rules,files,ct,Block,value=>shape=value,partialCopy ? Omit : null,Detail); }
            catch
            {
                Summary();
                ReportOmissions();
                throw;
            }
            var mask=new Mask(book.Map);
            if (packages.PublicIds.Any(id=>mask.Encode(id)!=id)) throw new InvalidDataException();
            string stageRoot=Path.Combine(parent,".cb-"+Guid.NewGuid().ToString("N"));
            Inventory.Separate(graph.Root,stageRoot,destination);
            bool saved=false;
            try
            {
                Inventory.Stage(graph.Root,stageRoot,destination,masked,stage=>
                {
                    step="source audit";
                    try { Transfer.Check(stage,book,rules,ct,Block,value=>shape=value); }
                    finally { Summary(); }
                    step="local package masking";
                    var local=Path.Combine(stage,"_local");
                    if (Directory.Exists(local)) throw new InvalidDataException();
                    Directory.CreateDirectory(local);
                    var hashes=new Dictionary<string,string>(StringComparer.Ordinal);
                    foreach (var pkg in packages.Selected)
                    {
                        var path=ManagedPackage.Write(pkg,local,mask,rules,ct);
                        var rebuilt=LocalPackage.Open(path);
                        if (rebuilt.Id!=mask.Encode(pkg.Id) || rebuilt.Version!=pkg.Version ||
                            !rebuilt.Children().SequenceEqual(pkg.Children().Select(c=>(mask.Encode(c.Id),c.Range))))
                            throw new InvalidDataException();
                        hashes.Add("_local/"+Path.GetFileName(path),Ledger.Hash(File.ReadAllBytes(path)));
                    }
                    string config=Path.Combine(stage,"NuGet.Config");
                    var sources=new XElement("packageSources",new XElement("clear"),
                        new XElement("add",new XAttribute("key","AnonymousLocal"),new XAttribute("value","./_local")));
                    var configuration=new XElement("configuration",sources);
                    if (packages.PublicIds.Count>0)
                    {
                        sources.Add(new XElement("add",new XAttribute("key","nuget.org"),
                            new XAttribute("value","https://api.nuget.org/v3/index.json")));
                        configuration.Add(new XElement("packageSourceMapping",
                            new XElement("packageSource",new XAttribute("key","AnonymousLocal"),
                                new XElement("package",new XAttribute("pattern","*"))),
                            new XElement("packageSource",new XAttribute("key","nuget.org"),
                                packages.PublicIds.Order(StringComparer.OrdinalIgnoreCase).Select(id=>
                                    new XElement("package",new XAttribute("pattern",id))))));
                    }
                    File.WriteAllText(config,configuration.ToString());
                    hashes.Add("NuGet.Config",Ledger.Hash(File.ReadAllBytes(config)));
                    if (snapshot) SolutionProof.WriteSessionMarker(stage,hashes);
                    var generated=state==null ? null : new Dictionary<string,string>(hashes,StringComparer.Ordinal);
                    // Use ledger-relative keys for every entry, including packages and generated settings.
                    foreach (var stamp in book.Files) hashes.Add(stamp.Mask,stamp.ExportHash);
                    for (int pass=0;;pass++)
                    {
                        ct.ThrowIfCancellationRequested();
                        step=pass==0 ? "final audit (Gitleaks)" : "final audit (Gitleaks rescan)";
                        var hits=SolutionAudit.Scan(stageRoot,scanner,stage,hashes);
                        step="final audit (file integrity)";
                        SolutionAudit.VerifyFiles(stage,hashes,ct);
                        if (hits.Count==0) break;
                        step="final audit (Gitleaks findings)";
                        try
                        {
                            SolutionAudit.ReviewFindings(stage,hits,book,rules,hashes,
                                partialCopy && pass==0 ? Omit : null,Block,ct);
                        }
                        finally { Summary(); }
                    }
                    step="final audit (solution references)";
                    var check=new SolutionGraph(Inventory.Resolve(stage,mask.Encode(graph.Entry)),stage,skipLocalNuget);
                    if (!check.Projects.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(graph.Projects.Select(mask.Encode)))
                        throw Inventory.Failure("STAGED_PROJECT_MISMATCH",check.Entry);
                    if (state!=null)
                    {
                        step="protected solution record";
                        var session=SolutionProof.Capture(book,rules,stage,state,originals,generated!,ct,snapshot);
                        if (session.Snapshot is {} snapshotData)
                            foreach (var (path,slots) in expressions)
                                if (snapshotData.Redacted.TryGetValue(path,out var baseline))
                                {
                                    var original=snapshotData.Originals[path];
                                    if (!ExpressionIsolation.Restore(original,baseline,baseline,slots,path).SequenceEqual(original))
                                        throw Inventory.Failure("EXPRESSION_ROUNDTRIP_FAILED",path);
                                    snapshotData.Expressions.Add(path,slots);
                                }
                        var notes=new ExportNotes(skipLocalNuget,counts.Values.Sum(),exclude.Count,omittedPaths) {Details=omittedDetails,Isolation=snapshot ? isolation : null};
                        session=session with { Solution=session.Solution! with { Notes=notes } };
                        Console.WriteLine($"Protected source files: {session.Files.Count(f=>f.Synthetic)} locked. Use solution-import SOURCE STATE OUTPUT --list-locked locally.");
                        Directory.CreateDirectory(state);
                        step="protected DPAPI write";
                        session.Save(state,destination);
                        saved=true;
                        step="protected DPAPI readback";
                        var stored=Ledger.LoadSolution(state,destination,graph.Root);
                        step="protected import proof";
                        if (Import.Plan(stored,stored.Solution!.Policy,stage,state,ct).Count!=0)
                            throw new InvalidDataException();
                    }
                    step="output publication";
                },ct);
            }
            catch
            {
                if (saved) File.Delete(Ledger.FileName(state!,destination));
                throw;
            }
            finally
            {
                if (Directory.Exists(stageRoot)) Directory.Delete(stageRoot,true);
                ReportOmissions();
            }
            if (omitted.Count>0 || trimmed>0) Console.WriteLine("Incomplete review only. Search for 'CodeBleach omitted' in output. Do not build or deploy.");
            if (skipLocalNuget) Console.WriteLine("Source review only. NuGet resolution skipped. Check private package names before sharing. Restore may require extra packages.");
            if (exclude.Count>0) Console.WriteLine($"Explicitly excluded {exclude.Count} source paths.");
            if (saved) Console.WriteLine("Protected solution session saved. Use solution-import SOURCE STATE OUTPUT --readiness for edit restrictions.");
            if (output==null) Console.WriteLine($"Output directory next to source root: {Path.GetFileName(destination)}");
            Console.WriteLine($"Local review copy: {graph.Projects.Count} projects, {masked.Length} source files, {packages.Selected.Count} local packages. Review before sharing.");
            if (replaced>0) Console.WriteLine($"{replaced} settings files replaced with empty defaults. Supply reviewed Stubs for required values.");
            if (packages.PublicIds.Count>0) Console.WriteLine($"{packages.PublicIds.Count} nuget.org package IDs preserved.");
            return 0;
        }
        catch (OperationCanceledException) { return 130; }
        catch (Exception ex)
        {
            if (ex.Data["InventoryReason"] is string reason)
            {
                Console.Error.WriteLine($"Inventory: {reason}");
                if (diagnostics && ex.Data["InventoryPath"] is string relative)
                    Console.Error.WriteLine($"Local path (do not share): {JsonSerializer.Serialize(relative)}");
            }
            Console.Error.WriteLine($"Solution export stopped during {step} ({ex.GetType().Name}).");
            return 1;
        }
        finally { Console.CancelKeyPress-=Cancel; }
    }
}
