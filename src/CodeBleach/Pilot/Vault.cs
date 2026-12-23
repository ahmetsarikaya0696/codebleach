using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CodeBleach.Pilot;

public record Stamp(string Path, string Mask, string OriginalHash, string ExportHash, bool Bom, string Eol, bool Synthetic = false);
public record Ledger(int Version, string Source, string Commit, string RulesHash,
    Dictionary<string,string> Map, Stamp[] Files, string[] Exclusions)
{
    // Keep the original DPAPI context stable for existing Git and v3 sessions.
    public const int CurrentVersion = 2;
    public const int SnapshotVersion = 7;
    internal bool ValidFormat() => Version switch
    {
        CurrentVersion => Snapshot==null,
        3 => Snapshot!=null && Solution!=null,
        4 or 5 or 6 or SnapshotVersion => Snapshot!=null && Solution!=null &&
            Solution.Generated.ContainsKey(SolutionProof.SessionFile),
        _ => false
    };
    public SolutionProof? Solution { get; init; }
    public LocalSnapshot? Snapshot { get; init; }
    public string? ExcludedDigest { get; init; }

    // Bind protected state to this checkout and this specific output, not just the Windows account.
    static byte[] Context(string source, string output) =>
        JsonSerializer.SerializeToUtf8Bytes(new { CurrentVersion, Source=Inventory.Root(source), Output=Inventory.Root(output) });

    public static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    public static string RuleHash(Rules rules) => Hash(JsonSerializer.SerializeToUtf8Bytes(rules));

    public static string FileName(string state, string output) =>
        Inventory.Resolve(state, Hash(Encoding.UTF8.GetBytes(Inventory.Root(output))) + ".dpapi");

    public void Save(string state, string output)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        var bytes = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(this),
            Context(Source,output), DataProtectionScope.CurrentUser);
        var path = FileName(state, output);
        var temp = Path.Combine(state, Path.GetRandomFileName());
        try
        {
            using (var stream = File.Open(temp, FileMode.CreateNew))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, path, false);
        }
        finally { File.Delete(temp); }
    }

    public static Ledger Load(string state, string output, string source, Rules rules)
    {
        var ledger=Open(state,output,source);
        if (ledger.Solution!=null || ledger.RulesHash!=RuleHash(rules)) throw new InvalidDataException();
        return ledger;
    }

    public static Ledger LoadSolution(string state,string output,string source)
    {
        var ledger=Open(state,output,source);
        if (ledger.Solution==null || ledger.RulesHash!=RuleHash(ledger.Solution.Policy))
            throw new InvalidDataException();
        return ledger;
    }

    static Ledger Open(string state,string output,string source)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        var data = ProtectedData.Unprotect(File.ReadAllBytes(FileName(state,output)),
            Context(source,output), DataProtectionScope.CurrentUser);
        var ledger = JsonSerializer.Deserialize<Ledger>(data)!;
        if (ledger.Source!=source || !ledger.ValidFormat())
            throw new InvalidDataException();
        return ledger;
    }
}
