using System.Security.Cryptography;

namespace CodeBleach.Pilot;

public static class RoundTrip
{
    static void CheckSource(Ledger book, CancellationToken ct)
    {
        var inventory = Inventory.Read(book.Source,ct);
        var excluded = inventory.Where(i=>i.Decision=="excluded").Select(i=>i.Path);
        if (!book.Exclusions.SequenceEqual(excluded) ||
            book.ExcludedDigest != SourceSnapshot.Digest(book.Source,book.Exclusions,ct) ||
            ProcessRunner.CleanHead(book.Source)!=book.Commit)
            throw new InvalidDataException();
        var paths = book.Files.Select(f=>f.Path).ToHashSet(StringComparer.Ordinal);
        if (inventory.Any(i=>i.Decision!="excluded" && !paths.Contains(i.Path)))
            throw new InvalidDataException();
    }

    public static void Verify(Ledger book,string output,Rules rules,CancellationToken ct)
    {
        Inventory.Separate(book.Source,output);
        if (book.Version != Ledger.CurrentVersion || book.RulesHash != Ledger.RuleHash(rules) ||
            ProcessRunner.CleanHead(book.Source)!=book.Commit) throw new InvalidDataException();
        CheckSource(book,ct);
        Transfer.Check(output,book,rules,ct);
        var mask = new Mask(book.Map);
        var expected = book.Files.ToDictionary(s => s.Mask);
        foreach (var file in StandIns.Read(output,book,ct))
        {
            ct.ThrowIfCancellationRequested();
            var stamp = expected[file.Path];
            if (stamp.Synthetic)
            {
                using var original = File.OpenRead(Inventory.Resolve(book.Source,stamp.Path));
                if (Convert.ToHexString(SHA256.HashData(original)) != stamp.OriginalHash)
                    throw new InvalidDataException();
                continue;
            }
            var rebuilt = file with {Path=mask.Decode(file.Path),Text=mask.Decode(file.Text)};
            if (rebuilt.Path != stamp.Path || Ledger.Hash(rebuilt.Bytes)!=stamp.OriginalHash ||
                !File.ReadAllBytes(Inventory.Resolve(book.Source,rebuilt.Path)).SequenceEqual(rebuilt.Bytes))
                throw new InvalidDataException();
        }
        CheckSource(book,ct);
    }
}
