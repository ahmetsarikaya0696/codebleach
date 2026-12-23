using System.Text.Json;
using System.Security.Cryptography;
using CodeBleach.Pilot;

namespace CodeBleach.Solutions;

internal static class SolutionAudit
{
    const int FindingsExitCode=73;
    sealed record Hit(string File,int StartLine,string RuleID);

    internal static string? ResolveScanner(string? configured,params string[] untrusted)
    {
        string? Trusted(string path)
        {
            if (!Path.IsPathFullyQualified(path) || !File.Exists(path)) return null;
            path=Path.GetFullPath(path);
            if (untrusted.Any(root=>path.StartsWith(Inventory.Root(root)+Path.DirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase))) return null;
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) return null;
            for (var dir=new FileInfo(path).Directory;dir!=null;dir=dir.Parent)
                if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) return null;
            return path;
        }

        if (!string.IsNullOrWhiteSpace(configured)) return Trusted(configured);
        return (Environment.GetEnvironmentVariable("PATH")??"").Split(Path.PathSeparator)
            .Where(Path.IsPathFullyQualified)
            .Select(dir=>Trusted(Path.Combine(dir,OperatingSystem.IsWindows()?"gitleaks.exe":"gitleaks")))
            .FirstOrDefault(path=>path!=null);
    }

    // Audit the same in-memory masked bytes that produced the plan. Never invoke
    // the external scanner in the USB tree or hand it a restored secret.
    internal static void CheckReturned(string source,string state,string output,List<Item> items,CancellationToken ct)
    {
        var scanner=ResolveScanner(Environment.GetEnvironmentVariable("CODEBLEACH_GITLEAKS"),source,output,state)
            ?? throw Inventory.Failure("TRUSTED_GITLEAKS_REQUIRED","");
        var work=Path.Combine(Inventory.Root(state),".cb-audit-"+Guid.NewGuid().ToString("N"));
        LocalSnapshot.CreatePrivateStage(work);
        try
        {
            var stage=Directory.CreateDirectory(Path.Combine(work,"incoming")).FullName;
            var hashes=new Dictionary<string,string>(StringComparer.Ordinal);
            foreach (var item in items)
            {
                ct.ThrowIfCancellationRequested();
                var path=Inventory.Resolve(stage,item.Path);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var bytes=item.Bytes;
                using var stream=File.Open(path,FileMode.CreateNew,FileAccess.Write);
                stream.Write(bytes);
                hashes.Add(item.Path,Ledger.Hash(bytes));
            }
            var hits=Scan(work,scanner,stage,hashes);
            VerifyFiles(stage,hashes,ct);
            if (hits.Count!=0) throw Inventory.Failure("IMPORT_GITLEAKS",hits.Keys.First());
        }
        finally { Directory.Delete(work,true); }
    }

    // Only pass known relative names and line numbers to the caller. Never log scanner text.
    internal static Dictionary<string,int> Scan(string work,string scanner,string stage,
        Dictionary<string,string> hashes)
    {
        string[] overrides=["GITLEAKS_CONFIG","GITLEAKS_CONFIG_TOML"];
        string[] args=["dir","--redact=100","--no-banner","--no-color","--ignore-gitleaks-allow",
            "--exit-code",FindingsExitCode.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "--report-format","json","--report-path","-",stage];
        Dictionary<string,int> Run(string[] unset)
        {
            (int code,byte[] output) report;
            try { report=ProcessRunner.Capture(work,scanner,args,16*1024*1024,unset); }
            catch (InvalidDataException)
            {
                Console.Error.WriteLine("GITLEAKS_REPORT_TOO_LARGE");
                throw;
            }
            return ReadReport(report.code,report.output,stage,hashes);
        }
        // Run any configured policy in addition to the built-in rules.
        var findings=Run(overrides);
        if (overrides.Any(key=>!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(key))))
            foreach (var pair in Run([])) findings.TryAdd(pair.Key,pair.Value);
        return findings;
    }

    internal static Dictionary<string,int> ReadReport(int code,byte[] output,string stage,
        Dictionary<string,string> hashes)
    {
        if (code is not (0 or FindingsExitCode))
        {
            Console.Error.WriteLine($"GITLEAKS_PROCESS_FAILED exit={code}");
            throw new InvalidDataException();
        }
        try
        {
            var hits=JsonSerializer.Deserialize<Hit[]>(output,new JsonSerializerOptions { AllowDuplicateProperties=false });
            if (hits==null || (hits.Length==0)!=(code==0)) throw new InvalidDataException();
            var result=new Dictionary<string,int>(StringComparer.Ordinal);
            foreach (var hit in hits)
            {
                if (hit==null || string.IsNullOrWhiteSpace(hit.RuleID) || hit.StartLine<1 ||
                    string.IsNullOrWhiteSpace(hit.File) || !Path.IsPathFullyQualified(hit.File))
                    throw new InvalidDataException();
                var native=hit.File.Replace(Path.AltDirectorySeparatorChar,Path.DirectorySeparatorChar);
                if (!native.StartsWith(stage+Path.DirectorySeparatorChar,StringComparison.Ordinal) ||
                    Path.GetFullPath(native)!=native) throw new InvalidDataException();
                var key=Path.GetRelativePath(stage,native).Replace(Path.DirectorySeparatorChar,'/');
                if (!hashes.ContainsKey(key)) throw new InvalidDataException();
                result.TryAdd(key,hit.StartLine);
            }
            return result;
        }
        catch (Exception e) when (e is JsonException or InvalidDataException or ArgumentException)
        {
            Console.Error.WriteLine("GITLEAKS_INVALID_REPORT");
            throw;
        }
    }

    internal static void ReviewFindings(string stage,Dictionary<string,int> hits,Ledger book,Rules rules,
        Dictionary<string,string> hashes,Action<string,string>? omit,Action<string,string?,int> block,CancellationToken ct)
    {
        var known=book.Files.ToDictionary(f=>f.Mask,StringComparer.Ordinal);
        var replacements=new List<(Stamp Stamp,Item Stub)>();
        foreach (var (key,line) in hits)
        {
            ct.ThrowIfCancellationRequested();
            var stamp=known.GetValueOrDefault(key);
            if (omit!=null && stamp is { Synthetic:false } && Mask.ReviewPlaceholder(stamp.Path) is { } text)
            {
                var stub=new Item(stamp.Mask,"text",text,stamp.Bom);
                if (!Scanner.Scan(stub,0,[..rules.Names,..rules.Targets.Keys]).Any(f=>f.Severity=="block"))
                {
                    replacements.Add((stamp,stub));
                    continue;
                }
            }
            block("gitleaks",stamp?.Path ?? key,line);
        }
        if (replacements.Count!=hits.Count) throw new InvalidDataException();
        foreach (var (stamp,stub) in replacements)
        {
            ct.ThrowIfCancellationRequested();
            // Recreate only a ledger-owned entry. Do not write through a path from the report.
            var path=Inventory.Resolve(stage,stamp.Mask);
            File.Delete(path);
            using (var file=File.Open(path,FileMode.CreateNew)) file.Write(stub.Bytes);
            hashes[stamp.Mask]=Ledger.Hash(stub.Bytes);
            // Keep the final audited placeholder immutable during subsequent imports.
            int index=Array.IndexOf(book.Files,stamp);
            book.Files[index]=stamp with { Synthetic=true, ExportHash=hashes[stamp.Mask] };
            omit!("gitleaks",stamp.Path);
        }
    }

    internal static void VerifyFiles(string stage,Dictionary<string,string> hashes,CancellationToken ct)
    {
        var pending=new HashSet<string>(hashes.Keys,StringComparer.Ordinal);
        void Visit(DirectoryInfo dir)
        {
            foreach (var entry in dir.EnumerateFileSystemInfos())
            {
                ct.ThrowIfCancellationRequested();
                var key=Path.GetRelativePath(stage,entry.FullName).Replace(Path.DirectorySeparatorChar,'/');
                if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    throw Inventory.Failure("STAGED_LINK",key);
                if (entry is DirectoryInfo child)
                {
                    Visit(child);
                    continue;
                }
                if (!pending.Remove(key)) throw Inventory.Failure("STAGED_UNEXPECTED_FILE",key);
                using var input=File.OpenRead(entry.FullName);
                if (Convert.ToHexString(SHA256.HashData(input))!=hashes[key])
                    throw Inventory.Failure("STAGED_CONTENT_CHANGED",key);
            }
        }
        Visit(new DirectoryInfo(Inventory.Root(stage)));
        if (pending.Count!=0) throw Inventory.Failure("STAGED_MISSING_FILE",pending.First());
    }
}
