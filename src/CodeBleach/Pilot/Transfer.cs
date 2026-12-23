namespace CodeBleach.Pilot;

public static class Transfer
{
    public static void Check(string directory, Ledger ledger, Rules rules, CancellationToken ct, Action<string,string?,int>? report=null, Action<string>? shape=null)
    {
        var actual = StandIns.Read(directory,ledger,ct);
        var expected = ledger.Files.ToDictionary(f => f.Mask);
        if (actual.Count != expected.Count) throw new InvalidDataException();
        var symbols=new SolutionSymbols(actual,ct);
        bool blocked=false;
        foreach (var item in actual)
        {
            ct.ThrowIfCancellationRequested();
            if (item.Decision is not ("text" or "image") || !expected.TryGetValue(item.Path, out var stamp) ||
                stamp.ExportHash != Ledger.Hash(item.Bytes))
                throw new InvalidDataException();
            var hit=Scanner.Scan(item with { Decision = "text" },0,[..rules.Names,..rules.Targets.Keys],symbols)
                .FirstOrDefault(f=>f.Severity=="block");
            if (hit==null) continue;
            if (report==null) throw new InvalidDataException();
            if (hit.Shape!=null) shape?.Invoke(hit.Shape);
            report(hit.Category ?? hit.Rule,stamp.Path,hit.Line);
            blocked=true;
        }
        if (blocked) throw new InvalidDataException();
    }

    public static void Audit(string directory, Ledger ledger, Rules rules, string state, CancellationToken ct)
    {
        Check(directory,ledger,rules,ct);
        var scanner = Environment.GetEnvironmentVariable("CODEBLEACH_GITLEAKS");
        if (scanner == null || !Path.IsPathFullyQualified(scanner)) throw new InvalidDataException();
        ProcessRunner.Run(state, scanner, "dir", "--redact", "--no-banner", "--exit-code", "1", directory);
        Check(directory,ledger,rules,ct);
    }

    public static int Execute(string[] args, string source, Rules rules, CancellationToken ct)
    {
        if (args is not (["export",_,_,_,_,"--reviewed"] or ["audit",_,_,_,_])) return 2;
        var state = Inventory.Root(args[3]);
        var output = Inventory.Root(args[4]);
        Inventory.Separate(source,state,output);
        if (Path.GetFullPath(args[2]).StartsWith(output + Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException();
        if (args[0] == "audit")
        {
            Audit(output,Ledger.Load(state,output,source,rules),rules,state,ct);
            return 0;
        }
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        string head = ProcessRunner.CleanHead(source);
        var inventory = Inventory.Read(source,ct);
        var tracked = ProcessRunner.Git(source,"ls-files","-z").Split('\0').ToHashSet();
        if (inventory.Any(i => i.Decision == "text" && !tracked.Contains(i.Path))) throw new InvalidDataException();
        var (record,files) = Mask.Prepare(source,head,rules,inventory,ct);
        bool saved = false;
        try
        {
            Inventory.Stage(source,state,output,files,stage =>
            {
                Audit(stage,record,rules,state,ct);
                if (ProcessRunner.CleanHead(source) != head) throw new InvalidDataException();
                record.Save(state,output);
                saved = true;
                var stored = Ledger.Load(state,output,source,rules);
                RoundTrip.Verify(stored,stage,rules,ct);
            },ct);
        }
        catch
        {
            if (saved) File.Delete(Ledger.FileName(state,output));
            throw;
        }
        Console.WriteLine("Local candidate only. Offline build, UI and disclosure review required.");
        return 0;
    }
}
