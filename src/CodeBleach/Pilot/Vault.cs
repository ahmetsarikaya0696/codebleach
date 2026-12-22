using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CodeBleach.Pilot;

public record Stamp(string Path, string Mask, string OriginalHash, string ExportHash, bool Bom, string Eol, bool Synthetic = false);
public record Ledger(int Version, string Source, string Commit, string RulesHash,
    Dictionary<string,string> Map, Stamp[] Files, string[] Exclusions)
{
    public static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    public static string RuleHash(Rules rules) => Hash(JsonSerializer.SerializeToUtf8Bytes(rules));

    public static string FileName(string state, string output) =>
        Inventory.Resolve(state, Hash(Encoding.UTF8.GetBytes(Inventory.Root(output))) + ".dpapi");

    public void Save(string state, string output)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        var bytes = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(this),
            Encoding.UTF8.GetBytes(Source), DataProtectionScope.CurrentUser);
        var path = FileName(state, output);
        var temp = Path.Combine(state, Path.GetRandomFileName());
        try
        {
            using (var stream = File.Open(temp, FileMode.CreateNew)) stream.Write(bytes);
            File.Move(temp, path, false);
        }
        finally { File.Delete(temp); }
    }

    public static Ledger Load(string state, string output, string source, Rules rules)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        var data = ProtectedData.Unprotect(File.ReadAllBytes(FileName(state,output)),
            Encoding.UTF8.GetBytes(source), DataProtectionScope.CurrentUser);
        var ledger = JsonSerializer.Deserialize<Ledger>(data)!;
        if (ledger.Version != 1 || ledger.Source != source || ledger.RulesHash != RuleHash(rules))
            throw new InvalidDataException();
        return ledger;
    }
}
