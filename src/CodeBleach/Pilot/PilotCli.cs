using System.Text.Json;

namespace CodeBleach.Pilot;

public record Rules(string[] Names, Dictionary<string,string> Targets)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string[]? Images { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string,string>? Stubs { get; init; }
}

public static class PilotCli
{
    public static int Run(string[] args)
    {
        bool showDiagnostics=args.Contains("--diagnostics");
        using var stop = new CancellationTokenSource();
        void Cancel(object? sender, ConsoleCancelEventArgs e) { e.Cancel = true; stop.Cancel(); }
        Console.CancelKeyPress += Cancel;
        try
        {
            if (args is ["solution-import",..])
            {
                if (args.Length<5)
                {
                    Console.WriteLine("solution-import SOURCE STATE OUTPUT (--readiness | --list-locked | --dry-run | --approve DIGEST REVIEW [--allow-delete]) [--diagnostics]");
                    return args is [_,"--help"] ? 0 : 2;
                }
                bool diagnostics=args[^1]=="--diagnostics";
                if (diagnostics) args=args[..^1];
                var checkout=Inventory.Root(args[1]);
                var vault=Inventory.Root(args[2]);
                var directory=Inventory.Root(args[3]);
                Inventory.Separate(checkout,vault,directory);
                var session=Ledger.LoadSolution(vault,directory,checkout);
                if (args is [_,_,_,_,"--readiness"])
                {
                    Console.WriteLine(DevelopmentReport.Create(session,directory,diagnostics,stop.Token));
                    return 0;
                }
                if (args is [_,_,_,_,"--list-locked"])
                {
                    foreach (var file in session.Files.Where(f=>f.Synthetic))
                        Console.WriteLine(JsonSerializer.Serialize(file.Mask));
                    foreach (var path in session.Solution!.Generated.Keys)
                        Console.WriteLine(JsonSerializer.Serialize(path));
                    return 0;
                }
                return Import.Review(session,session.Solution!.Policy,vault,directory,args[4..],stop.Token,diagnostics);
            }
            if (args is [_, "--help"])
            {
                Console.WriteLine("scan SOURCE RULES | export SOURCE RULES STATE OUTPUT --reviewed | audit SOURCE RULES STATE OUTPUT | roundtrip SOURCE RULES STATE OUTPUT | import SOURCE RULES STATE OUTPUT (--dry-run | --approve DIGEST REVIEW [--allow-delete])");
                return 0;
            }
            if (args.Length < 3) return 2;
            string source = Inventory.Root(args[1]);
            string rulesPath = Path.GetFullPath(args[2]);
            if (rulesPath.StartsWith(source + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                return 2;
            var rules = JsonSerializer.Deserialize<Rules>(File.ReadAllText(rulesPath), new JsonSerializerOptions
            {
                UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,
                AllowDuplicateProperties = false
            })!;
            if (rules.Names.Length == 0 || rules.Names.Any(string.IsNullOrWhiteSpace)) return 2;
            if (args is ["scan", _, _])
            {
                int status = 0;
                var files = Inventory.Read(source, stop.Token);
                for (int i = 0; i < files.Count; i++)
                {
                    foreach (var f in Scanner.Scan(files[i], i+1, rules.Names).Distinct())
                    {
                        Console.WriteLine($"F{f.File:D5} L{f.Line} {f.Severity} {f.Rule}");
                        if (f.Severity == "block") status = 1;
                    }
                }
                Console.WriteLine("Review free text and dynamic destinations locally.");
                return status;
            }
            if (args is ["roundtrip",_,_,_,_])
            {
                var state = Inventory.Root(args[3]);
                var output = Inventory.Root(args[4]);
                Inventory.Separate(source,state,output);
                var book = Ledger.Load(state,output,source,rules);
                RoundTrip.Verify(book,output,rules,stop.Token);
                return 0;
            }
            if (args[0] == "import") return Import.Execute(args,source,rules,stop.Token);
            return Transfer.Execute(args,source,rules,stop.Token);
        }
        catch (OperationCanceledException) { return 130; }
        catch (Exception ex)
        {
            if (ex.Data["InventoryReason"] is string reason)
            {
                Console.Error.WriteLine($"Inventory: {reason}");
                // Never print stack traces or exception messages. Paths are local only.
                if (showDiagnostics && ex.Data["InventoryPath"] is string path)
                    Console.Error.WriteLine($"Local path (do not share): {JsonSerializer.Serialize(path)}");
            }
            Console.Error.WriteLine($"Local validation failed ({ex.GetType().Name}). No approval.");
            return 1;
        }
        finally { Console.CancelKeyPress -= Cancel; }
    }
}
