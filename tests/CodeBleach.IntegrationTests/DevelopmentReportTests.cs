using System.Text.Json;
using CodeBleach.Pilot;

public partial class PilotTests
{
    [Fact]
    public void ReadinessCountsGeneratedAndLockedFilesWithoutExposingSource()
    {
        var book=SnapshotFixture();
        var info=new ExportNotes(true,1499,2,new(){["Locked.cs"]="token-assignment"});
        book=book with {Solution=book.Solution! with {Notes=info}};
        book=JsonSerializer.Deserialize<Ledger>(JsonSerializer.Serialize(book))!;
        string summary=DevelopmentReport.Create(book,Output,false,default);
        Assert.DoesNotContain("Locked.cs",summary);
        Assert.DoesNotContain("CbAlias",summary);
        using var data=JsonDocument.Parse(summary);
        var row=data.RootElement;
        Assert.True(row.GetProperty("skippedLocalNuget").GetBoolean());
        Assert.Equal(1499,row.GetProperty("autoExcluded").GetInt32());
        Assert.Equal(1,row.GetProperty("constrained").GetInt32());
        Assert.Equal(1,row.GetProperty("editable").GetInt32());
        Assert.Equal(3,row.GetProperty("locked").GetInt32());
        Assert.Equal(2,row.GetProperty("generated").GetInt32());
        Assert.False(row.GetProperty("buildVerified").GetBoolean());
        File.AppendAllText(Path.Combine(Output,"Ignored.cs")," // edit");
        File.WriteAllText(Path.Combine(Output,"Unexpected.cs"),"class Added {}");
        var detailed=DevelopmentReport.Create(book,Output,true,default);
        Assert.Contains("token-assignment",detailed);
        Assert.Contains("protected-values",detailed);
        Assert.Contains("CbAlias",detailed);
        Assert.Contains("\"modified\":1",detailed);
        Assert.Contains("\"untracked\":1",detailed);
        foreach (var value in new[]{Source,"OrnekKent","PrivateExample","Unexpected.cs",book.RulesHash})
            Assert.DoesNotContain(value,detailed);
    }

    [Fact]
    public void ReadinessNeverApprovesTamperedSessionOrLockedBytes()
    {
        var book=SnapshotFixture();
        File.AppendAllText(Path.Combine(Output,"Locked.cs")," // edit");
        Assert.Throws<InvalidDataException>(()=>DevelopmentReport.Create(book,Output,false,default));
        File.Delete(Path.Combine(Output,SolutionProof.SessionFile));
        var failure=Assert.Throws<InvalidDataException>(()=>DevelopmentReport.Create(book,Output,true,default));
        Assert.Equal("SESSION_MARKER_MISSING",failure.Data["InventoryReason"]);
    }
}
