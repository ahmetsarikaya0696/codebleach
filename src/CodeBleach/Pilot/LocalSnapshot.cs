using System.Security.AccessControl;
using System.Security.Principal;

namespace CodeBleach.Pilot;

// This record is serialized exclusively into the DPAPI envelope, never into the export.
public sealed record LocalSnapshot(Dictionary<string,byte[]> Originals, Dictionary<string,byte[]> Redacted)
{
    public Dictionary<string,ExpressionSlot[]> Expressions {get;init;}=new(StringComparer.Ordinal);

    public static byte[] ReadBounded(string path)
    {
        using var stream=File.OpenRead(path);
        if (stream.Length>4*1024*1024) throw new InvalidDataException();
        var bytes=new byte[stream.Length];
        stream.ReadExactly(bytes);
        if (stream.ReadByte()!=-1) throw new InvalidDataException();
        return bytes;
    }

    static bool IsMetadata(string name) =>
        name.ToLowerInvariant() is ".git" or ".hg" or ".svn" or "$tf" or "$tf1" or ".tf" or ".tfs"
            or ".codebleach" or ".codebleach-rules.json" ||
        name.EndsWith(".dpapi",StringComparison.OrdinalIgnoreCase);

    internal static void CreatePrivateStage(string path)
    {
        // Restored credentials must never be exposed to a shared parent's readers,
        // including while the review is being assembled.
        if (Directory.Exists(path) || File.Exists(path)) throw new IOException();
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(path,UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute);
            return;
        }

        using var identity=WindowsIdentity.GetCurrent();
        var user=identity.User ?? throw new UnauthorizedAccessException();
        var security=new DirectorySecurity();
        security.SetAccessRuleProtection(true,false);
        security.AddAccessRule(new FileSystemAccessRule(user,FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,
            PropagationFlags.None,AccessControlType.Allow));
        var directory=new DirectoryInfo(path);
        directory.Create(security);
        try
        {
            var acl=directory.GetAccessControl(AccessControlSections.Access);
            var rules=acl.GetAccessRules(true,true,typeof(SecurityIdentifier));
            if (!acl.AreAccessRulesProtected || rules.Count!=1 ||
                rules[0] is not FileSystemAccessRule rule || !user.Equals(rule.IdentityReference) ||
                rule.AccessControlType!=AccessControlType.Allow ||
                rule.InheritanceFlags!=(InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit))
                throw Inventory.Failure("REVIEW_PRIVATE_ACL_REQUIRED","");
        }
        catch
        {
            directory.Delete();
            throw;
        }
    }

    static void VerifyOriginal(string root,Change change)
    {
        var path=Inventory.Resolve(root,change.Path);
        if (change.ExpectedHash==null ? File.Exists(path) :
            !File.Exists(path) || Ledger.Hash(ReadBounded(path))!=change.ExpectedHash)
            throw Inventory.Failure("REVIEW_SOURCE_CHANGED",change.Path);
    }

    // Build a new private review tree from the current original, even without Git.
    // Never execute or copy files from the untrusted returned tree directly.
    internal static void Apply(string source,string review,List<Change> changes,CancellationToken ct)
    {
        source=Inventory.Root(source);
        review=Inventory.Root(review);
        Inventory.Separate(source,review);
        if (Directory.Exists(review) || File.Exists(review)) throw new IOException();
        if (!Directory.Exists(source)) throw new DirectoryNotFoundException();
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var change in changes)
        {
            ct.ThrowIfCancellationRequested();
            Inventory.CheckImportPath(change.Path);
            if (change.Path.Split('/').Any(IsMetadata) || !seen.Add(change.Path.Normalize()) ||
                (change.Kind switch
                {
                    "add" => change.ExpectedHash!=null || change.Content==null,
                    "edit" => change.ExpectedHash==null || change.Content==null,
                    "delete" or "rename-from" => change.ExpectedHash==null || change.Content!=null,
                    _ => true
                }))
                throw Inventory.Failure("REVIEW_INVALID_CHANGE",change.Path);
            VerifyOriginal(source,change);
        }

        var parent=Path.GetDirectoryName(review)!;
        var stage=Path.Combine(parent,".cb-review-"+Guid.NewGuid().ToString("N"));
        CreatePrivateStage(stage);
        try
        {
            void Copy(DirectoryInfo dir,string relative)
            {
                foreach(var entry in dir.EnumerateFileSystemInfos())
                {
                    ct.ThrowIfCancellationRequested();
                    if (IsMetadata(entry.Name)) continue;
                    if (entry is DirectoryInfo && entry.Name.ToLowerInvariant() is "bin" or "obj" or ".vs") continue;
                    if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
                        throw Inventory.Failure("REVIEW_SOURCE_LINK",relative+entry.Name);
                    var path=relative+entry.Name;
                    if (entry is DirectoryInfo child)
                    {
                        Inventory.Root(child.FullName);
                        var dest=Inventory.Root(Path.Combine(stage,path));
                        Directory.CreateDirectory(dest);
                        Copy(child,path+"/");
                    }
                    else
                    {
                        // Copy just the main stream. File.Copy can propagate alternate
                        // streams and read-only flags from the original Windows file.
                        using var read=File.OpenRead(Inventory.Resolve(source,path));
                        using var write=File.Open(Inventory.Resolve(stage,path),FileMode.CreateNew,FileAccess.Write);
                        read.CopyToAsync(write,ct).GetAwaiter().GetResult();
                    }
                }
            }
            Copy(new DirectoryInfo(source),"");
            foreach(var change in changes)
            {
                ct.ThrowIfCancellationRequested();
                VerifyOriginal(stage,change);
                var path=Inventory.Resolve(stage,change.Path);
                if (change.Content==null) File.Delete(path);
                else
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    using var stream=File.Open(path,change.Kind=="add" ? FileMode.CreateNew : FileMode.Truncate);
                    stream.Write(change.Content);
                }
            }
            foreach (var change in changes)
            {
                ct.ThrowIfCancellationRequested();
                VerifyOriginal(source,change);
            }
            ct.ThrowIfCancellationRequested();
            Directory.Move(stage,review);
        }
        finally { if (Directory.Exists(stage)) Directory.Delete(stage,true); }
    }
}
