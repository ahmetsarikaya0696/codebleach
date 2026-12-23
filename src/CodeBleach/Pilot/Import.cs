using System.Text;
using System.Text.Json;
using CodeBleach.Solutions;
using static CodeBleach.Pilot.ProcessRunner;

namespace CodeBleach.Pilot;

public record Change(string Kind,string Path,byte[]? Content)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? ExpectedHash { get; init; }
}
public static class Import
{
    static byte[] Baseline(Ledger book, Stamp stamp)
    {
        byte[] bytes = book.Snapshot!=null ? book.Snapshot.Originals[stamp.Path] :
            Bytes(book.Source,"git","cat-file","blob",book.Commit+":"+stamp.Path);
        if (Ledger.Hash(bytes) != stamp.OriginalHash && stamp.Eol == "CRLF")
            bytes = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(bytes).ReplaceLineEndings("\r\n"));
        if (Ledger.Hash(bytes) != stamp.OriginalHash) throw Inventory.Failure("BASELINE_HASH_MISMATCH",stamp.Path);
        return bytes;
    }

    static byte[] Merge(string state, byte[] current, byte[] original, byte[] incoming)
    {
        var dir = Directory.CreateDirectory(Path.Combine(state,Guid.NewGuid().ToString("N")));
        try
        {
            var names = new[] { "current","original","incoming" };
            foreach (var (name,bytes) in names.Zip(new[] { current,original,incoming }))
                File.WriteAllBytes(Path.Combine(dir.FullName,name),bytes);
            return Bytes(dir.FullName,"git","merge-file","-p","current","original","incoming");
        }
        finally { dir.Delete(true); }
    }

    public static List<Change> Plan(Ledger book, Rules rules, string output, string state, CancellationToken ct)
        => Plan(book,rules,output,state,ct,null);

    static List<Change> Plan(Ledger book,Rules rules,string output,string state,CancellationToken ct,List<Item>? incoming)
    {
        Inventory.Separate(book.Source,output,state);
        var files = StandIns.Read(output,book,ct);
        var symbols=new SolutionSymbols(files,ct);
        var map = new Mask(book.Map);
        var stamps = book.Files.ToDictionary(f => f.Mask);
        var changes = new List<Change>();
        var dependentFiles=new List<Item>();
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            if (stamps.TryGetValue(file.Path,out var locked) && locked.Synthetic)
            {
                if (!paths.Add(locked.Path)) throw new InvalidDataException();
                stamps.Remove(file.Path);
                continue;
            }
            // A reviewed solution may have been built in place. Inventory has already
            // rejected links. Never open, decode or transfer the contents of these folders.
            if (book.Solution!=null && file.Decision=="excluded" &&
                Path.GetFileName(file.Path).ToLowerInvariant() is "bin" or "obj" or ".vs" or ".git" &&
                Directory.Exists(Path.Combine(output,file.Path))) continue;
            if (file.Decision != "text") throw Inventory.Failure("IMPORT_UNSUPPORTED_ENTRY",file.Path);
            string path = map.Decode(file.Path);
            try { Inventory.CheckImportPath(path); }
            catch (InvalidDataException) { throw Inventory.Failure("IMPORT_FORBIDDEN_PATH",path); }
            var local = Inventory.Resolve(book.Source,path);
            if (!paths.Add(path)) throw Inventory.Failure("IMPORT_DUPLICATE_PATH",path);
            bool known = stamps.Remove(file.Path,out var stamp);
            if (known && stamp!.ExportHash == Ledger.Hash(file.Bytes))
            {
                if (book.Version>=7 && Path.GetExtension(file.Path).ToLowerInvariant() is ".cs" or ".razor" or ".cshtml")
                    dependentFiles.Add(file);
                continue;
            }
            if (Scanner.Scan(file,0,[..rules.Names,..rules.Targets.Keys],symbols).Any(f => f.Severity=="block"))
                throw Inventory.Failure("IMPORT_BLOCKED_CONTENT",file.Path);
            incoming?.Add(file);
            byte[]? before = known ? Baseline(book,stamp!) : null;
            bool protectedEdit=known && book.Snapshot?.Redacted.ContainsKey(path)==true;
            bool protectedProject=book.Version>=4 && protectedEdit && path.EndsWith(".csproj",StringComparison.OrdinalIgnoreCase);
            var decoded = file with { Path=path,Text=map.Decode(file.Text,protectedEdit ? rules.Targets : null) };
            if (rules.Targets.Any(t => file.Path.Contains(t.Value) || path.Contains(t.Key) ||
                !protectedEdit && (file.Text.Contains(t.Value) ||
                before != null && Encoding.UTF8.GetString(before).Contains(t.Key))))
                throw new InvalidDataException();
            byte[] after = decoded.Bytes;
            if (known && book.Snapshot?.Redacted.TryGetValue(path,out var sanitized)==true)
            {
                // A scrubbed project must pass its XML policy. No line-based fallback.
                after=protectedProject ? ProjectEdits.Restore(before!,sanitized,after,path)
                    : book.Version>=6 && book.Snapshot.Expressions.TryGetValue(path,out var slots)
                        ? ExpressionIsolation.Restore(before!,sanitized,after,slots,path,book.Version>=7)
                        : SnapshotMerge.Merge(before!,sanitized,after,path,true,book.Version>=4,book.Version>=5);
                if (rules.Targets.Values.Any(value=>Encoding.UTF8.GetString(after).Contains(value)))
                    throw Inventory.Failure("NEW_SYNTHETIC_TARGET",path);
            }
            string? expectedHash=null;
            if (File.Exists(local))
            {
                var current = book.Snapshot!=null ? LocalSnapshot.ReadBounded(local) : File.ReadAllBytes(local);
                expectedHash=Ledger.Hash(current);
                if (current.SequenceEqual(after)) continue;
                if (!known) throw Inventory.Failure("IMPORT_NEW_PATH_EXISTS",path);
                if (protectedProject && !current.SequenceEqual(before!))
                    throw Inventory.Failure("PROJECT_LOCAL_CONFLICT",path);
                if (!current.SequenceEqual(before!)) after = book.Snapshot!=null ? SnapshotMerge.Merge(current,before!,after,path) : Merge(state,current,before!,after);
                if (current.SequenceEqual(after)) continue;
            }
            else if (known) throw Inventory.Failure("IMPORT_ORIGINAL_MISSING",path);
            changes.Add(new Change(known ? "edit" : "add",path,after) { ExpectedHash=book.Snapshot!=null ? expectedHash : null });
        }
        foreach (var missing in stamps.Values)
        {
            if (book.Snapshot?.Redacted.ContainsKey(missing.Path)==true)
                throw Inventory.Failure("REDACTED_FILE_MISSING",missing.Path);
            var local = Inventory.Resolve(book.Source,missing.Path);
            if (paths.Contains(missing.Path) || rules.Targets.Keys.Any(k => missing.Path.Contains(k) ||
                Encoding.UTF8.GetString(Baseline(book,missing)).Contains(k))) throw new InvalidDataException();
            if (!File.Exists(local)) continue;
            if (Ledger.Hash(File.ReadAllBytes(local)) != missing.OriginalHash) throw new InvalidDataException();
            var matches = changes.Where(c => c.Kind=="add" && Ledger.Hash(c.Content!)==missing.OriginalHash).ToList();
            if (matches.Count>1) throw new InvalidDataException();
            changes.Add(new Change(matches.Count==1 ? "rename-from" : "delete",missing.Path,null) { ExpectedHash=book.Snapshot!=null ? missing.OriginalHash : null });
        }
        // A changed constant, reference or declaration can alter another
        // file's binding without changing any bytes in that dependent file.
        if (changes.Count!=0)
            foreach (var dependent in dependentFiles)
            {
                ct.ThrowIfCancellationRequested();
                if (Scanner.Scan(dependent,0,[..rules.Names,..rules.Targets.Keys],symbols).Any(f=>f.Severity=="block"))
                    throw Inventory.Failure("IMPORT_DEPENDENT_CONTENT",dependent.Path);
            }
        return changes;
    }

    public static void Apply(string source, string head, string review, List<Change> changes, CancellationToken ct)
    {
        Inventory.Separate(source,review);
        if (Directory.Exists(review) || CleanHead(source)!=head) throw new InvalidDataException();
        var branch = "review/codebleach-"+Guid.NewGuid().ToString("N");
        Git(source,"worktree","add","-b",branch,review,head);
        try
        {
            foreach (var change in changes)
            {
                ct.ThrowIfCancellationRequested();
                var path = Inventory.Resolve(review,change.Path);
                if (change.Content == null) File.Delete(path);
                else
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    using var stream = File.Open(path,change.Kind=="add" ? FileMode.CreateNew : FileMode.Truncate);
                    stream.Write(change.Content);
                }
            }
            Console.WriteLine(branch);
        }
        catch
        {
            Git(source,"worktree","remove","--force",review);
            Git(source,"branch","-D",branch);
            throw;
        }
    }

    public static int Execute(string[] args,string source,Rules rules,CancellationToken ct)
    {
        if (args.Length<6) return 2;
        var state=Inventory.Root(args[3]);
        var output=Inventory.Root(args[4]);
        Inventory.Separate(source,state,output);
        return Review(Ledger.Load(state,output,source,rules),rules,state,output,args[5..],ct);
    }

    internal static string ApprovalDigest(Ledger book,string head,List<Change> changes)
    {
        // Preserve the legacy git digest. Snapshot approval is specific to one
        // source, one export and the exact planned operations, including deletions.
        if (book.Snapshot==null)
            return Ledger.Hash(JsonSerializer.SerializeToUtf8Bytes(new {head,changes}));
        var operations=changes.Select(c=>new { c.Kind,c.Path,c.ExpectedHash,
            contentHash=c.Content==null ? null : Ledger.Hash(c.Content) });
        var session=book.Solution!.Generated.GetValueOrDefault(SolutionProof.SessionFile);
        return Ledger.Hash(JsonSerializer.SerializeToUtf8Bytes(new { book.Source,book.RulesHash,session,operations }));
    }

    public static int Review(Ledger book,Rules rules,string state,string output,string[] options,CancellationToken ct,bool diagnostics=false)
    {
        if (options is not (["--dry-run"] or ["--approve",_,_] or ["--approve",_,_,"--allow-delete"])) return 2;
        var source=book.Source;
        var head=book.Snapshot==null ? CleanHead(source) : book.Commit;
        if (book.Snapshot==null) Git(source,"merge-base","--is-ancestor",book.Commit,head);
        List<Item>? incoming=book.Snapshot==null ? null : [];
        var changes=Plan(book,rules,output,state,ct,incoming);
        if (incoming is { Count: >0 })
            SolutionAudit.CheckReturned(source,state,output,incoming,ct);
        var digest=ApprovalDigest(book,head,changes);
        int index=0;
        foreach (var c in changes)
        {
            string category = Path.GetExtension(c.Path).ToLowerInvariant() switch
            {
                ".csproj" or ".props" or ".targets" or ".sh" or ".cmd" or ".bat" or ".ps1"
                    or ".json" or ".config" or ".yaml" or ".yml" => "build-or-config",
                _ => "source"
            };
            Console.WriteLine($"F{++index:D5} {c.Kind} {category}");
            if (diagnostics) Console.Error.WriteLine($"Review path (local only): {JsonSerializer.Serialize(c.Path)}");
        }
        Console.WriteLine(digest);
        if (options[0]=="--dry-run") return 0;
        if (digest!=options[1]) { Console.Error.WriteLine("STALE_APPROVAL"); return 1; }
        if (changes.Count==0) { Console.Error.WriteLine("NO_CHANGES_TO_APPLY"); return 1; }
        if (changes.Any(c => c.Content==null) && options.Length!=4)
        { Console.Error.WriteLine("DELETE_APPROVAL_REQUIRED"); return 1; }
        string review=Inventory.Root(options[2]);
        Inventory.Separate(source,state,output,review);
        if (book.Snapshot!=null)
        {
            LocalSnapshot.Apply(source,review,changes,ct);
            Console.WriteLine("Private restored review directory created.");
        }
        else Apply(source,head,review,changes,ct);
        return 0;
    }
}
