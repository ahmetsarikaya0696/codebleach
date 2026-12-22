using System.Security.Cryptography;
using System.Text;

namespace CodeBleach.Pilot;

// Protect only the aggregate digest in the user vault. Never copy excluded content to staging.
internal static class SourceSnapshot
{
    public static string Digest(string source, IEnumerable<string> excluded, CancellationToken ct)
    {
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void Visit(string relative)
        {
            ct.ThrowIfCancellationRequested();
            if (relative.Equals(".git",StringComparison.OrdinalIgnoreCase)) return;
            string path = Path.Combine(source,relative);
            var attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException();
            bool directory = (attributes & FileAttributes.Directory) != 0;
            digest.AppendData(Encoding.UTF8.GetBytes((directory ? "D" : "F")+relative+"\0"));
            if (directory)
            {
                foreach (var child in Directory.EnumerateFileSystemEntries(path).Order(StringComparer.Ordinal))
                    Visit(relative+"/"+Path.GetFileName(child));
                return;
            }
            using var file = File.OpenRead(path);
            digest.AppendData(SHA256.HashData(file));
        }

        foreach (string path in excluded.Order(StringComparer.Ordinal)) Visit(path);
        return Convert.ToHexString(digest.GetHashAndReset());
    }
}
