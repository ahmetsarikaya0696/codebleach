using System.Text;
using System.Text.RegularExpressions;

namespace CodeBleach.Pilot;

public record Item(string Path, string Decision, string Text = "", bool Bom = false)
{
    public byte[] Bytes => Decision == "image" ? StandIns.Image(Path) : [.. (Bom ? Encoding.UTF8.GetPreamble() : Array.Empty<byte>()), .. Encoding.UTF8.GetBytes(Text)];
}

public static class Inventory
{
    const int Limit = 4 * 1024 * 1024;
    static readonly HashSet<string> TextTypes = new(
        ".cs .razor .cshtml .hbs .handlebars .js .ts .css .scss .sql .resx .json .xml .config .sln .slnx .csproj .props .targets .txt .md .html .yml .yaml .editorconfig .sh .ps1 .cmd .bat .gitignore .gitattributes".Split(' '), StringComparer.OrdinalIgnoreCase);
    internal static bool IsText(string path)=>TextTypes.Contains(Path.GetExtension(path));
    static readonly HashSet<string> Omit = new(
        ".git .hg .svn $tf $tf1 .tf .tfs .vs .idea .vscode bin obj node_modules packages .codebleach .codebleach-rules.json .nuget nuget.config .pfx .p12 .cer .pem .key .crt .zip .tar .gz .7z .rar .db .sqlite .mdf .bak .log .png .jpg .jpeg .ico .svg .gif .webp .user .suo".Split(' '), StringComparer.OrdinalIgnoreCase);
    static readonly UTF8Encoding Strict = new(false, true);
    static readonly StringComparer IgnoreCase = StringComparer.OrdinalIgnoreCase;

    public static void CheckImportPath(string path)
    {
        if (!TextTypes.Contains(Path.GetExtension(path)) || path.Split('/').Any(part => Omit.Contains(part) ||
            Omit.Contains(Path.GetExtension(part)) || part.StartsWith(".env",StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException();
    }

    public static string Root(string path)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (Path.GetPathRoot(full) == full || full.StartsWith(@"\\") || File.Exists(full))
            throw new InvalidDataException();
        for (var dir = new DirectoryInfo(full); dir != null; dir = dir.Parent)
        {
            if (dir.LinkTarget != null || (dir.Exists && dir.Attributes.HasFlag(FileAttributes.ReparsePoint)))
                throw new InvalidDataException();
            if (dir.Parent != null) CheckName(dir.Name);
        }
        return full;
    }

    static void CheckName(string name)
    {
        if (name.Length == 0 || name.EndsWith('.') || name.EndsWith(' ') ||
            name.Any(c => char.IsControl(c) || "<>:\"/\\|?*".Contains(c)) ||
            Regex.IsMatch(name, @"^(con|prn|aux|nul|com[0-9¹²³]|lpt[0-9¹²³])(\.|$)", RegexOptions.IgnoreCase))
            throw new InvalidDataException();
    }

    public static void Separate(params string[] paths)
    {
        var roots = paths.Select(p => Root(p) + Path.DirectorySeparatorChar).ToArray();
        for (int i = 0; i < roots.Length; i++)
            for (int j = 0; j < roots.Length; j++)
                if (i != j && roots[i].StartsWith(roots[j], StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException();
    }

    public static string Resolve(string root, string relative)
    {
        foreach (var part in relative.Split('/')) CheckName(part);
        // Ledger paths always use '/'. Return the same native spelling as directory enumeration.
        var path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        Root(Path.GetDirectoryName(path)!);
        if (new FileInfo(path).LinkTarget != null || Directory.Exists(path)) throw new InvalidDataException();
        return path;
    }

    internal static InvalidDataException Failure(string reason,string relative)
    {
        var error=new InvalidDataException();
        error.Data["InventoryReason"]=reason;
        error.Data["InventoryPath"]=relative;
        return error;
    }

    public static List<Item> Read(string root, CancellationToken ct = default, bool rejectEmptyDirectories = false,
        Func<string,bool,bool>? include = null, Action<string,string>? report = null,
        Func<string,bool>? skipFile = null)
    {
        root = Root(root);
        var result = new List<Item>();
        long total = 0;
        int failures=0;
        void Visit(string dir)
        {
            var names = new HashSet<string>(IgnoreCase);
            if (rejectEmptyDirectories && dir != root && !Directory.EnumerateFileSystemEntries(dir).Any())
                throw new InvalidDataException();
            foreach (var entry in new DirectoryInfo(dir).EnumerateFileSystemInfos().OrderBy(e => e.Name, StringComparer.Ordinal))
            {
                ct.ThrowIfCancellationRequested();
                string relative = Path.GetRelativePath(root, entry.FullName).Replace('\\','/');
                try
                {
                    if (include != null && !include(relative,entry is DirectoryInfo)) continue;
                    try { CheckName(entry.Name); }
                    catch (InvalidDataException) { throw Failure("INVALID_NAME",relative); }
                    if (!names.Add(entry.Name.Normalize())) throw Failure("NAME_COLLISION",relative);
                    if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw Failure("LINK_OR_JUNCTION",relative);
                    if (entry is FileInfo && skipFile?.Invoke(relative)==true) continue;
                    string path = relative;
                    if (Omit.Contains(entry.Name) || Omit.Contains(entry.Extension) ||
                        entry.Name.StartsWith(".env", StringComparison.OrdinalIgnoreCase))
                        result.Add(new(path, "excluded"));
                    else if (entry is DirectoryInfo) Visit(entry.FullName);
                    else if (!TextTypes.Contains(entry.Extension) || ((FileInfo)entry).Length > Limit)
                    {
                        if (report!=null)
                            throw Failure(((FileInfo)entry).Length>Limit ? "FILE_OVER_4_MIB" : "UNSUPPORTED_TYPE",relative);
                        result.Add(new(path, "unsupported-or-large"));
                    }
                    else
                    {
                        using var input = File.OpenRead(entry.FullName);
                        if (input.Length > Limit) throw Failure("FILE_OVER_4_MIB",relative);
                        if ((total += input.Length) > 128L * 1024 * 1024)
                            throw Failure("TOTAL_OVER_128_MIB",relative);
                        var bytes = new byte[input.Length];
                        input.ReadExactly(bytes);
                        bool bom = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble);
                        string value;
                        try { value = Strict.GetString(bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0)); }
                        catch (DecoderFallbackException ex)
                        {
                            ex.Data["InventoryReason"]="INVALID_UTF8";
                            ex.Data["InventoryPath"]=relative;
                            throw;
                        }
                        if (value.Any(c => char.IsControl(c) && c is not ('\t' or '\r' or '\n')))
                            throw Failure("CONTROL_CHARACTER",relative);
                        result.Add(new(path, "text", value, bom));
                    }
                }
                catch (Exception e) when (report!=null && e.Data["InventoryReason"] is string)
                {
                    failures++;
                    report((string)e.Data["InventoryReason"]!,relative);
                }
            }
        }
        Visit(root);
        // Never return an incomplete inventory, even when the caller requests diagnostics.
        if (failures>0) throw new InvalidDataException();
        return result;
    }

    public static void Stage(string source, string state, string output, IEnumerable<Item> transformed,
        Action<string> verify, CancellationToken ct)
    {
        Separate(source, state, output);
        if (Directory.Exists(output)) throw new IOException();
        string stage = Path.Combine(state, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try
        {
            foreach (var file in transformed)
            {
                ct.ThrowIfCancellationRequested();
                if (file.Decision is not ("text" or "image")) throw new InvalidDataException();
                string path = Resolve(stage, file.Path);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using var stream = File.Open(path, FileMode.CreateNew);
                stream.Write(file.Bytes);
            }
            verify(stage);
            ct.ThrowIfCancellationRequested();
            Directory.Move(stage, output);
        }
        finally { if (Directory.Exists(stage)) Directory.Delete(stage, true); }
    }
}
