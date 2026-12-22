using CodeBleach.Pilot;
public partial class PilotTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory().FullName;
    string Source => Directory.CreateDirectory(Path.Combine(root, "src")).FullName;
    string State => Path.Combine(root, "state");
    string Output => Path.Combine(root, "output");
    public void Dispose()
    {
        // Git for Windows marks loose objects read-only. Limit cleanup to this test's sandbox.
        if (OperatingSystem.IsWindows())
        {
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                AttributesToSkip = FileAttributes.ReparsePoint
            };
            foreach (var file in new DirectoryInfo(root).EnumerateFiles("*",options))
                if (file.IsReadOnly) file.IsReadOnly = false;
        }
        Directory.Delete(root, true);
    }

    [Fact]
    public void InventoryFailsClosed()
    {
        foreach (var name in new[] { "View.razor", "secret.xyz", ".env.dev", "cert.pfx", "App.csproj" })
            File.WriteAllText(Path.Combine(Source, name), "test");
        var files = Inventory.Read(Source);
        Assert.Equal(2, files.Count(f => f.Decision == "text"));
        Assert.Equal(2, files.Count(f => f.Decision == "excluded"));
        Assert.Throws<InvalidDataException>(() => Inventory.Stage(Source, State, Output,
            files.Where(f => f.Decision != "excluded"), _ => { }, default));
        Assert.False(Directory.Exists(Output));
        Assert.Throws<InvalidDataException>(() => Inventory.Separate(Source, Path.Combine(Source,"nested")));
        Assert.Throws<InvalidDataException>(() => Inventory.Resolve(Source,"../escape.cs"));
        File.WriteAllBytes(Path.Combine(Source,"a.cs"), [0xff]);
        Assert.Throws<System.Text.DecoderFallbackException>(() => Inventory.Read(Source));
    }

    [Fact]
    public void OnlyVerifiedTreesArePromoted()
    {
        Item[] files = [new("A.cs", "text", "safe")];
        Assert.Throws<IOException>(() => Inventory.Stage(Source, State, Output, files,
            _ => throw new IOException(), default));
        Assert.False(Directory.Exists(Output));
        Inventory.Stage(Source, State, Output, files, _ => { }, default);
        Assert.Throws<IOException>(() => Inventory.Stage(Source, State, Output, files, _ => { }, default));
    }
}
