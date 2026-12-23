using System.Security.Cryptography;
using CodeBleach.Pilot;

namespace CodeBleach.Solutions;

internal static class SolutionAudit
{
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
