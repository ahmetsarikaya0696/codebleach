using CodeBleach.Pilot;

public partial class PilotTests
{
    [Fact]
    public void WrongUsbCopyIsRejectedEvenWhenAllSourceAndPackageNamesMatch()
    {
        var book=SnapshotFixture();
        var generated=book.Solution!.Generated;
        Assert.True(generated.ContainsKey(SolutionProof.SessionFile));
        var file=Path.Combine(Output,SolutionProof.SessionFile);
        var bytes=File.ReadAllBytes(file);
        Assert.Empty(Import.Plan(book,Policy,Output,State,default));
        File.Delete(file);
        var missing=Assert.Throws<InvalidDataException>(()=>Import.Plan(book,Policy,Output,State,default));
        Assert.Equal("SESSION_MARKER_MISSING",missing.Data["InventoryReason"]);
        SolutionProof.WriteSessionMarker(Output,new());
        var mismatch=Assert.Throws<InvalidDataException>(()=>Import.Plan(book,Policy,Output,State,default));
        Assert.Equal("SESSION_MARKER_MISMATCH",mismatch.Data["InventoryReason"]);
        File.WriteAllBytes(file,bytes);
        File.WriteAllText(Path.Combine(Output,"New.cs"),"class New {}");
        var changes=Import.Plan(book,Policy,Output,State,default);
        Assert.Equal("New.cs",Assert.Single(changes).Path);
        var digest=Import.ApprovalDigest(book,book.Commit,changes);
        generated[SolutionProof.SessionFile]="another";
        Assert.NotEqual(digest,Import.ApprovalDigest(book,book.Commit,changes));
    }

    [Fact]
    public void SessionMarkerNeverOverwritesAnExistingSourceFile()
    {
        Directory.CreateDirectory(Output);
        var path=Path.Combine(Output,SolutionProof.SessionFile.ToLowerInvariant());
        File.WriteAllText(path,"owned");
        Assert.Throws<InvalidDataException>(()=>SolutionProof.WriteSessionMarker(Output,new()));
        Assert.Equal("owned",File.ReadAllText(path));
    }

    [Fact]
    public void NewSnapshotFormatPreventsOldReadersFromLineMergingProtectedProjects()
    {
        var book=SnapshotFixture();
        Assert.Equal(7,book.Version);
        Assert.True((book with {Version=6}).ValidFormat());
        Assert.True((book with {Version=5}).ValidFormat());
        Assert.True((book with {Version=4}).ValidFormat());
        Assert.True(book.ValidFormat());
        Assert.False((book with { Version=8 }).ValidFormat());
        Assert.False((book with { Snapshot=null }).ValidFormat());
        book.Solution!.Generated.Remove(SolutionProof.SessionFile);
        Assert.False(book.ValidFormat());
        Assert.True((book with { Version=3 }).ValidFormat());
    }

    [Fact]
    public void StaleSnapshotWithRevertedEditsCannotReportSuccessfulPublication()
    {
        var book=SnapshotFixture();
        var review=Path.Combine(root,"review");
        var path=Path.Combine(Output,"New.cs");
        File.WriteAllText(path,"class New {}");
        var digest=Import.ApprovalDigest(book,book.Commit,Import.Plan(book,Policy,Output,State,default));
        File.Delete(path);
        Assert.Equal(1,Import.Review(book,Policy,State,Output,["--approve",digest,review],default));
        Assert.False(Directory.Exists(review));
        Assert.Equal(0,Import.Review(book,Policy,State,Output,["--dry-run"],default));
    }
}
