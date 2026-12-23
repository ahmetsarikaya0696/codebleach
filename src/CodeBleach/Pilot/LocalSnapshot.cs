using System.Text.Json;
namespace CodeBleach.Pilot;

// This record is serialized exclusively into the DPAPI envelope, never into the export.
public sealed record LocalSnapshot(Dictionary<string,byte[]> Originals, Dictionary<string,byte[]> Redacted)
{
    public static byte[] ReadBounded(string path)
    {
        using var stream=File.OpenRead(path);
        if (stream.Length>4*1024*1024) throw new InvalidDataException();
        var bytes=new byte[stream.Length];
        stream.ReadExactly(bytes);
        if (stream.ReadByte()!=-1) throw new InvalidDataException();
        return bytes;
    }

    // Build a new private review tree from the current original, even without Git.
    // Never execute or copy files from the untrusted returned tree directly.
    internal static void Apply(string source,string review,List<Change> changes,CancellationToken ct)
    {
        Inventory.Separate(source,review);
        if (Directory.Exists(review) || File.Exists(review)) throw new IOException();
        var parent=Path.GetDirectoryName(review)!;
        var stage=Path.Combine(parent,".cb-review-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try
        {
            void Copy(DirectoryInfo dir,string relative)
            {
                foreach(var entry in dir.EnumerateFileSystemInfos())
                {
                    ct.ThrowIfCancellationRequested();
                    if (entry.Name.Equals(".git",StringComparison.OrdinalIgnoreCase)) continue;
                    if (entry is DirectoryInfo && entry.Name.ToLowerInvariant() is "bin" or "obj" or ".vs" or ".tf" or "$tf") continue;
                    if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
                        throw Inventory.Failure("REVIEW_SOURCE_LINK",relative+entry.Name);
                    var path=relative+entry.Name;
                    if (entry is DirectoryInfo child)
                    {
                        var dest=Inventory.Root(Path.Combine(stage,path));
                        Directory.CreateDirectory(dest);
                        Copy(child,path+"/");
                    }
                    else File.Copy(Inventory.Resolve(source,path),Inventory.Resolve(stage,path));
                }
            }
            Copy(new DirectoryInfo(source),"");
            foreach(var change in changes)
            {
                ct.ThrowIfCancellationRequested();
                var path=Inventory.Resolve(stage,change.Path);
                var original=Inventory.Resolve(source,change.Path);
                if (change.ExpectedHash==null ? File.Exists(path)||File.Exists(original) :
                    !File.Exists(path)||!File.Exists(original)||Ledger.Hash(ReadBounded(path))!=change.ExpectedHash||
                    Ledger.Hash(ReadBounded(original))!=change.ExpectedHash)
                    throw Inventory.Failure("REVIEW_SOURCE_CHANGED",change.Path);
                if (change.Content==null) File.Delete(path);
                else
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    using var stream=File.Open(path,change.Kind=="add" ? FileMode.CreateNew : FileMode.Truncate);
                    stream.Write(change.Content);
                }
            }
            ct.ThrowIfCancellationRequested();
            Directory.Move(stage,review);
        }
        finally { if (Directory.Exists(stage)) Directory.Delete(stage,true); }
    }
}
