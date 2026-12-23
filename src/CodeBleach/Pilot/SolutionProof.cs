using System.Security.Cryptography;
using static CodeBleach.Pilot.ProcessRunner;

namespace CodeBleach.Pilot;

// Only the protected local ledger knows the original names and the generated-file hashes.
public sealed record SolutionProof(Rules Policy, Dictionary<string,string> Generated)
{
    public ExportNotes? Notes { get; init; }

    // Public correlation marker only. The authenticated hash stays in the local
    // DPAPI ledger. It catches accidentally returning another project's USB copy.
    internal const string SessionFile="CodeBleach.Session.json";

    internal static void WriteSessionMarker(string stage,Dictionary<string,string> hashes)
    {
        if (Directory.EnumerateFileSystemEntries(stage).Any(entry =>
            string.Equals(Path.GetFileName(entry),SessionFile,StringComparison.OrdinalIgnoreCase)))
            throw Inventory.Failure("RESERVED_SESSION_PATH",SessionFile);
        var payload=System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new { session=Guid.NewGuid() });
        using var stream=File.Open(Inventory.Resolve(stage,SessionFile),FileMode.CreateNew,FileAccess.Write,FileShare.None);
        stream.Write(payload);
        hashes.Add(SessionFile,Ledger.Hash(payload));
    }

    internal bool IncludeReturnedEntry(string path,bool directory) =>
        path is not ("NuGet.Config" or "_local") && !(path==SessionFile && Generated.ContainsKey(SessionFile));

    public static Ledger Capture(Ledger book, Rules rules, string stage, string state,
        IReadOnlyDictionary<string,string> originals, Dictionary<string,string> generated, CancellationToken ct, bool snapshot=false)
    {
        if (snapshot && !generated.ContainsKey(SessionFile))
            throw Inventory.Failure("SESSION_MARKER_MISSING",SessionFile);
        if (!snapshot && CleanHead(book.Source)!=book.Commit) throw new InvalidDataException();
        var tracked=snapshot ? null : Git(book.Source,"ls-files","-z").Split('\0').ToHashSet(StringComparer.Ordinal);
        var baselines=new Dictionary<string,byte[]>();
        var redacted=new Dictionary<string,byte[]>();
        var stamps=new List<Stamp>();
        var map=new Mask(book.Map);
        foreach (var stamp in book.Files)
        {
            ct.ThrowIfCancellationRequested();
            var path=Inventory.Resolve(book.Source,stamp.Path);
            var hash=originals.GetValueOrDefault(stamp.Path,stamp.OriginalHash);
            using var input=File.OpenRead(path);
            if (Convert.ToHexString(SHA256.HashData(input))!=hash) throw Inventory.Failure("PROTECTED_SOURCE_CHANGED",stamp.Path);
            // A trimmed or synthetic project is never eligible for metadata restoration.
            bool reversible=snapshot && !stamp.Synthetic && hash!=stamp.OriginalHash &&
                Path.GetExtension(stamp.Path).ToLowerInvariant() is ".cs" or ".razor" or ".cshtml" or ".js" or ".ts" or ".css" or ".scss";
            bool locked=stamp.Synthetic || hash!=stamp.OriginalHash && !reversible;
            if (snapshot && !stamp.Synthetic && (hash!=stamp.OriginalHash || rules.Targets.Count!=0) &&
                stamp.Path.EndsWith(".csproj",StringComparison.OrdinalIgnoreCase))
            {
                var staged=LocalSnapshot.ReadBounded(Inventory.Resolve(stage,stamp.Mask));
                if (Ledger.Hash(staged)!=stamp.ExportHash) throw Inventory.Failure("STAGED_CONTENT_CHANGED",stamp.Mask);
                var utf8=new System.Text.UTF8Encoding(false,true);
                var text=utf8.GetString(staged);
                var xml=map.Decode(text,rules.Targets);
                // Project edits cannot replay a target substitution outside scrubbed metadata.
                locked=xml!=map.Decode(text);
                if (!locked && hash!=stamp.OriginalHash)
                {
                    reversible=ProjectEdits.CanRestore(LocalSnapshot.ReadBounded(path),utf8.GetBytes(xml));
                    locked=!reversible;
                }
            }
            if (!locked && tracked!=null && !tracked.Contains(stamp.Path))
                throw Inventory.Failure("PROTECTED_SOURCE_NOT_TRACKED",stamp.Path);
            if (!locked && map.Decode(stamp.Mask)!=stamp.Path)
                throw Inventory.Failure("PROTECTED_PATH_MISMATCH",stamp.Path);
            if (snapshot && !locked)
            {
                var bytes=LocalSnapshot.ReadBounded(path);
                if (Ledger.Hash(bytes)!=hash) throw Inventory.Failure("PROTECTED_SOURCE_CHANGED",stamp.Path);
                baselines.Add(stamp.Path,bytes);
                if (reversible) redacted.Add(stamp.Path,[]);
            }
            stamps.Add(stamp with { Synthetic=locked, OriginalHash=hash });
        }
        // Do not persist replacement file contents or original settings.
        var policy=new Rules(rules.Names,rules.Targets);
        var result=book with { Version=snapshot ? Ledger.SnapshotVersion : book.Version, Files=stamps.ToArray(), RulesHash=Ledger.RuleHash(policy),
            Solution=new SolutionProof(policy,generated), Snapshot=snapshot ? new LocalSnapshot(baselines,redacted) : null };
        var lookup=result.Files.ToDictionary(f=>f.Mask);
        foreach (var file in StandIns.Read(stage,result,ct))
        {
            if (!lookup.TryGetValue(file.Path,out var stamp))
                throw Inventory.Failure("PROTECTED_UNEXPECTED_ENTRY",file.Path);
            if (stamp.Synthetic) continue;
            var decoded=(file with { Text=map.Decode(file.Text) }).Bytes;
            if (!redacted.ContainsKey(stamp.Path) && Ledger.Hash(decoded)!=stamp.OriginalHash)
                throw Inventory.Failure("PROTECTED_ROUNDTRIP_MISMATCH",stamp.Path);
            if (snapshot)
            {
                var namesOnly=(file with { Text=map.Decode(file.Text,rules.Targets) }).Bytes;
                if (redacted.ContainsKey(stamp.Path) || !namesOnly.SequenceEqual(decoded))
                    redacted[stamp.Path]=namesOnly;
            }
        }
        if (Import.Plan(result,policy,stage,state,ct).Count!=0 || !snapshot && CleanHead(book.Source)!=book.Commit)
            throw new InvalidDataException();
        return result;
    }

    public void VerifyGenerated(string output,CancellationToken ct)
    {
        // Reject added entries, links, nested folders, and missing or changed archives.
        var local=Inventory.Root(Path.Combine(output,"_local"));
        if (!Generated.ContainsKey("NuGet.Config")) throw new InvalidDataException();
        var paths=new HashSet<string>(StringComparer.Ordinal) { "NuGet.Config" };
        // Existing v2/v3 sessions without a marker remain readable.
        if (Generated.TryGetValue(SessionFile,out var expected))
        {
            var marker=Inventory.Resolve(output,SessionFile);
            if (!File.Exists(marker)) throw Inventory.Failure("SESSION_MARKER_MISSING",SessionFile);
            using var input=File.OpenRead(marker);
            if (input.Length>128 || Convert.ToHexString(SHA256.HashData(input))!=expected)
                throw Inventory.Failure("SESSION_MARKER_MISMATCH",SessionFile);
            paths.Add(SessionFile);
        }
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
