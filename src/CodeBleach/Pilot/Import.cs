using System.Text;
using System.Text.Json;
using static CodeBleach.Pilot.ProcessRunner;

namespace CodeBleach.Pilot;

public record Change(string Kind,string Path,byte[]? Content);
public static class Import
{
    static byte[] Baseline(Ledger book, Stamp stamp)
    {
        byte[] bytes = Bytes(book.Source,"git","cat-file","blob",book.Commit+":"+stamp.Path);
        if (Ledger.Hash(bytes) != stamp.OriginalHash && stamp.Eol == "CRLF")
            bytes = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(bytes).ReplaceLineEndings("\r\n"));
        if (Ledger.Hash(bytes) != stamp.OriginalHash) throw new InvalidDataException();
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
    {
        Inventory.Separate(book.Source,output,state);
        var files = StandIns.Read(output,book,ct);
        var map = new Mask(book.Map);
        var stamps = book.Files.ToDictionary(f => f.Mask);
        var changes = new List<Change>();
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
            if (file.Decision != "text") throw new InvalidDataException();
            string path = map.Decode(file.Path);
            Inventory.CheckImportPath(path);
            var local = Inventory.Resolve(book.Source,path);
            if (!paths.Add(path)) throw new InvalidDataException();
            bool known = stamps.Remove(file.Path,out var stamp);
            if (known && stamp!.ExportHash == Ledger.Hash(file.Bytes)) continue;
            if (Scanner.Scan(file,0,[..rules.Names,..rules.Targets.Keys]).Any(f => f.Severity=="block"))
                throw new InvalidDataException();
            byte[]? before = known ? Baseline(book,stamp!) : null;
            var decoded = file with { Path=path,Text=map.Decode(file.Text) };
            if (rules.Targets.Any(t => file.Text.Contains(t.Value) || file.Path.Contains(t.Value) ||
                before != null && (Encoding.UTF8.GetString(before).Contains(t.Key) || path.Contains(t.Key))))
                throw new InvalidDataException();
            byte[] after = decoded.Bytes;
            if (File.Exists(local))
            {
                var current = File.ReadAllBytes(local);
                if (current.SequenceEqual(after)) continue;
                if (!known) throw new InvalidDataException();
                if (!current.SequenceEqual(before!)) after = Merge(state,current,before!,after);
                if (current.SequenceEqual(after)) continue;
            }
            else if (known) throw new InvalidDataException();
            changes.Add(new(known ? "edit" : "add",path,after));
        }
        foreach (var missing in stamps.Values)
        {
            var local = Inventory.Resolve(book.Source,missing.Path);
            if (paths.Contains(missing.Path) || rules.Targets.Keys.Any(k => missing.Path.Contains(k) ||
                Encoding.UTF8.GetString(Baseline(book,missing)).Contains(k))) throw new InvalidDataException();
            if (!File.Exists(local)) continue;
            if (Ledger.Hash(File.ReadAllBytes(local)) != missing.OriginalHash) throw new InvalidDataException();
            var matches = changes.Where(c => c.Kind=="add" && Ledger.Hash(c.Content!)==missing.OriginalHash).ToList();
            if (matches.Count>1) throw new InvalidDataException();
            changes.Add(new(matches.Count==1 ? "rename-from" : "delete",missing.Path,null));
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

    public static int Review(Ledger book,Rules rules,string state,string output,string[] options,CancellationToken ct)
    {
        if (options is not (["--dry-run"] or ["--approve",_,_] or ["--approve",_,_,"--allow-delete"])) return 2;
        var source=book.Source;
        var head=CleanHead(source);
        Git(source,"merge-base","--is-ancestor",book.Commit,head);
        var changes=Plan(book,rules,output,state,ct);
        var digest=Ledger.Hash(JsonSerializer.SerializeToUtf8Bytes(new {head,changes}));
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
        }
        Console.WriteLine(digest);
        if (options[0]=="--dry-run" || changes.Count==0) return 0;
        if (digest!=options[1] || changes.Any(c => c.Content==null) && options.Length!=4) return 1;
        string review=Inventory.Root(options[2]);
        Inventory.Separate(source,state,output,review);
        Apply(source,head,review,changes,ct);
        return 0;
    }
}
