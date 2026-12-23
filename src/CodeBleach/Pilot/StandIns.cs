namespace CodeBleach.Pilot;

internal static class StandIns
{
    // Fixed, metadata-free 16x16 swatches. Never decode a source image.
    public static byte[] Image(string path) => Convert.FromBase64String(Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".png" => "iVBORw0KGgoAAAANSUhEUgAAABAAAAAQAQMAAAAlPW0iAAAAA1BMVEWHlqy7e/KAAAAADElEQVQI12NgIA0AAAAwAAHHqoWOAAAAAElFTkSuQmCC",
        ".jpg" or ".jpeg" => "/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAAMCAgICAgMCAgIDAwMDBAYEBAQEBAgGBgUGCQgKCgkICQkKDA8MCgsOCwkJDRENDg8QEBEQCgwSExIQEw8QEBD/2wBDAQMDAwQDBAgEBAgQCwkLEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBD/wAARCAAQABADAREAAhEBAxEB/8QAFQABAQAAAAAAAAAAAAAAAAAAAAb/xAAUEAEAAAAAAAAAAAAAAAAAAAAA/8QAFgEBAQEAAAAAAAAAAAAAAAAAAAUG/8QAFBEBAAAAAAAAAAAAAAAAAAAAAP/aAAwDAQACEQMRAD8AtWlRwAAH/9k=",
        ".gif" => "R0lGODlhEAAQAPAAAIeWrAAAACH5BAAAAAAALAAAAAAQABAAAAIOhI+py+0Po5y02ouzPgUAOw==",
        ".webp" => "UklGRi4AAABXRUJQVlA4ICIAAABQAQCdASoQABAAAgA0JQBOgCgAAP7jd3AkrVm6WGEvywAA",
        ".ico" => "AAABAAEAEBAAAAEAIABoBAAAFgAAACgAAAAQAAAAIAAAAAEAIAAAAAAAAAQAAAAAAAAAAAAAAAAAAAAAAACslof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/rJaH/6yWh/+slof/AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA==",
        ".svg" => "PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHdpZHRoPSIxNiIgaGVpZ2h0PSIxNiI+PHJlY3Qgd2lkdGg9IjE2IiBoZWlnaHQ9IjE2IiBmaWxsPSIjODc5NmFjIi8+PC9zdmc+",
        _ => throw new InvalidDataException()
    });

    public const string OfflineConfig = "<configuration><packageSources><clear /></packageSources></configuration>";

    public static bool IsNuGet(string path) =>
        string.Equals(Path.GetFileName(path),"NuGet.Config",StringComparison.OrdinalIgnoreCase);

    public static List<Item> Read(string root, Ledger book, CancellationToken ct)
    {
        book.Solution?.VerifyGenerated(root,ct);
        var files = Inventory.Read(root, ct, rejectEmptyDirectories: true,
            include: book.Solution==null ? null : (path,_)=>path is not ("NuGet.Config" or "_local"));
        var locked = book.Files.Where(f => f.Synthetic).ToDictionary(f => f.Mask);
        for (int i = 0; i < files.Count; i++)
        {
            var file = files[i];
            if (!locked.Remove(file.Path, out var stamp)) continue;
            if (file.Decision == "excluded")
            {
                var path = Inventory.Resolve(root, file.Path);
                bool config = IsNuGet(file.Path);
                var expected = config ? System.Text.Encoding.UTF8.GetBytes(OfflineConfig) : Image(file.Path);
                using var input = File.OpenRead(path);
                if (input.Length != expected.Length) throw new InvalidDataException();
                var actual = new byte[expected.Length];
                input.ReadExactly(actual);
                if (!actual.SequenceEqual(expected)) throw new InvalidDataException();
                files[i] = config ? new Item(file.Path,"text",OfflineConfig) : file with { Decision = "image" };
            }
            if (Ledger.Hash(files[i].Bytes) != stamp.ExportHash) throw Inventory.Failure("LOCKED_FILE_CHANGED",stamp.Mask);
        }
        if (locked.Count != 0) throw Inventory.Failure("LOCKED_FILE_MISSING",locked.Keys.First());
        return files;
    }
}
