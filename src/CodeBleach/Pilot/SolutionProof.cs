using System.Security.Cryptography;
using static CodeBleach.Pilot.ProcessRunner;

namespace CodeBleach.Pilot;

// Only the protected local ledger knows the original names and the generated-file hashes.
public sealed record SolutionProof(Rules Policy, Dictionary<string,string> Generated)
{
    public static Ledger Capture(Ledger book, Rules rules, string stage, string state,
        IReadOnlyDictionary<string,string> originals, Dictionary<string,string> generated, CancellationToken ct)
    {
        if (CleanHead(book.Source)!=book.Commit) throw new InvalidDataException();
        var tracked=Git(book.Source,"ls-files","-z").Split('\0').ToHashSet(StringComparer.Ordinal);
        var stamps=new List<Stamp>();
        var map=new Mask(book.Map);
        foreach (var stamp in book.Files)
        {
            ct.ThrowIfCancellationRequested();
            var path=Inventory.Resolve(book.Source,stamp.Path);
            var hash=originals.GetValueOrDefault(stamp.Path,stamp.OriginalHash);
            using var input=File.OpenRead(path);
            if (Convert.ToHexString(SHA256.HashData(input))!=hash) throw new InvalidDataException();
            // Scrubbed MSBuild files and replacements cannot safely be reversed.
            bool locked=stamp.Synthetic || hash!=stamp.OriginalHash;
            if (!locked && (!tracked.Contains(stamp.Path) || map.Decode(stamp.Mask)!=stamp.Path))
                throw new InvalidDataException();
            stamps.Add(stamp with { Synthetic=locked, OriginalHash=hash });
        }
        // Do not persist replacement file contents or original settings.
        var policy=new Rules(rules.Names,rules.Targets);
        var result=book with { Files=stamps.ToArray(), RulesHash=Ledger.RuleHash(policy),
            Solution=new SolutionProof(policy,generated) };
        var lookup=result.Files.ToDictionary(f=>f.Mask);
        foreach (var file in StandIns.Read(stage,result,ct))
        {
            var stamp=lookup[file.Path];
            if (!stamp.Synthetic && Ledger.Hash((file with { Text=map.Decode(file.Text) }).Bytes)!=stamp.OriginalHash)
                throw new InvalidDataException();
        }
        if (Import.Plan(result,policy,stage,state,ct).Count!=0 || CleanHead(book.Source)!=book.Commit)
            throw new InvalidDataException();
        return result;
    }

    public void VerifyGenerated(string output,CancellationToken ct)
    {
        // Reject added entries, links, nested folders, and missing or changed archives.
        var local=Inventory.Root(Path.Combine(output,"_local"));
        if (!Generated.ContainsKey("NuGet.Config")) throw new InvalidDataException();
        var paths=new HashSet<string>(StringComparer.Ordinal) { "NuGet.Config" };
        // Git does not transport an empty _local directory. Root already rejected links/files.
        if (Directory.Exists(local))
        foreach (var entry in new DirectoryInfo(local).EnumerateFileSystemInfos())
        {
            ct.ThrowIfCancellationRequested();
            if (entry is not FileInfo || entry.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
                !entry.Name.EndsWith(".nupkg",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException();
            paths.Add("_local/"+entry.Name);
        }
        if (!paths.SetEquals(Generated.Keys)) throw new InvalidDataException();
        foreach (var path in paths)
        {
            ct.ThrowIfCancellationRequested();
            using var input=File.OpenRead(Inventory.Resolve(output,path));
            if (Convert.ToHexString(SHA256.HashData(input))!=Generated[path]) throw new InvalidDataException();
        }
    }
}
