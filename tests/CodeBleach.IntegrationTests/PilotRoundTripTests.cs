using CodeBleach.Pilot;

public partial class PilotTests
{
    [Fact]
    public void RoundTripChecksBytesIncludingBomCrLfAndUnicode()
    {
        var book=StartPilot("\uFEFFOrnekKent ıİ\r\nok\n");
        RoundTrip.Verify(book,Output,Policy,default);
        Assert.Throws<InvalidDataException>(() => RoundTrip.Verify(book with {Version=9},Output,Policy,default));
        Assert.Throws<InvalidDataException>(() => RoundTrip.Verify(book with {Map=new() { ["Other"]="CbAlias000002" }},Output,Policy,default));
        Assert.Empty(Import.Plan(book,Policy,Output,State,default));
    }

    [Fact]
    public void RenameAndDeleteRequireSeparateDecisions()
    {
        var book=StartPilot("first");
        var moved=Path.Combine(Output,"Moved.cs");
        File.Move(Path.Combine(Output,book.Files[0].Mask),moved);
        var changes=Import.Plan(book,Policy,Output,State,default);
        Assert.Contains(changes,c=>c.Kind=="rename-from");
        File.Delete(moved);
        Assert.Equal("delete",Assert.Single(Import.Plan(book,Policy,Output,State,default)).Kind);
        Assert.True(File.Exists(Path.Combine(Source,"OrnekKent.cs")));
    }

    [Fact]
    public void ExternalTargetsStayInertAndReimportIsEmpty()
    {
        var book=StartPilot("first");
        const string build = """<Project><Target Name="Build"><Error Text="must never run"/></Target></Project>""";
        File.WriteAllText(Path.Combine(Output,"Directory.Build.targets"),build);
        var changes=Import.Plan(book,Policy,Output,State,default);
        Assert.Single(changes);
        File.WriteAllText(Path.Combine(Source,"Directory.Build.targets"),build);
        CommitPilot();
        Assert.Empty(Import.Plan(book,Policy,Output,State,default));
    }

    [Fact]
    public void CancellationAndLinksCannotCreateOutput()
    {
        Assert.Throws<OperationCanceledException>(() => Inventory.Stage(Source,State,Output,
            [new("a.cs","text")],_=>{},new CancellationToken(true)));
        Assert.False(Directory.Exists(Output));
        if (OperatingSystem.IsWindows()) return;
        File.CreateSymbolicLink(Path.Combine(Source,"a.cs"),Path.Combine(root,"outside"));
        Assert.Throws<InvalidDataException>(() => Inventory.Read(Source));
    }

    [Theory]
    [InlineData("scan")]
    [InlineData("audit")]
    [InlineData("import")]
    [InlineData("export")]
    [InlineData("roundtrip")]
    public async Task InvalidPilotCallsFail(string command)
    {
        Assert.NotEqual(0,await CodeBleach.ProgramRoot.InvokeAsync([command]));
    }
}
