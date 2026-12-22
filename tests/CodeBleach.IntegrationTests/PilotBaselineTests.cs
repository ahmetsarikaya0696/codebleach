using System.Diagnostics;
using CodeBleach.Core.Models;
using CodeBleach.Core.Services;

public sealed class PilotBaselineTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory().FullName;
    public void Dispose() => Directory.Delete(root, true);

    [Fact]
    public async Task LegacyCopyIncludesRazorOutsideProcessingList()
    {
        var source = Directory.CreateDirectory(Path.Combine(root, "src")).FullName;
        var target = Path.Combine(root, "dst");
        File.WriteAllText(Path.Combine(source, "View.razor"), "OrnekKent");
        var files = new FileProcessor();
        Assert.Empty(files.GetFilesToProcess(source));
        await files.CopyDirectoryAsync(source, target);
        Assert.True(File.Exists(Path.Combine(target, "View.razor")));
    }

    [Fact]
    public async Task LegacyRestoreSkipsAddedFiles()
    {
        var mappings = new MappingTable();
        var alias = mappings.GetOrCreateAlias("OrnekKent", "ORG");
        foreach (var name in new[] { "Existing.cs", "Added.cs" })
            File.WriteAllText(Path.Combine(root, name), alias);
        await new ManifestManager().SaveManifestAsync(new Manifest
        {
            Version = Manifest.CurrentVersion, SourcePath = root, DestinationPath = root,
            CreatedAt = DateTime.UtcNow, Mappings = mappings, ProcessedFiles = ["Existing.cs"],
            Stats = new() { TotalFiles=1, ProcessedFiles=1, SkippedFiles=0, TotalReplacements=1,
                UniqueValuesReplaced=1, ProcessingTimeMs=0 }
        }, root);
        using var process = Process.Start(new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = root,
            ArgumentList = { typeof(CodeBleach.ProgramRoot).Assembly.Location, "restore", "--yes" }
        })!;
        await process.WaitForExitAsync();
        Assert.Equal(0, process.ExitCode);
        Assert.Equal("OrnekKent", File.ReadAllText(Path.Combine(root, "Existing.cs")));
        Assert.Equal(alias, File.ReadAllText(Path.Combine(root, "Added.cs")));
    }
}
