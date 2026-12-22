using CodeBleach.Pilot;
using static CodeBleach.Pilot.ProcessRunner;

public partial class PilotTests
{
    Ledger StartPilot(string text)
    {
        Git(Source,"init","-q");
        Git(Source,"config","core.autocrlf","false");
        File.WriteAllText(Path.Combine(Source,"OrnekKent.cs"),text);
        CommitPilot();
        var (ledger,files) = Mask.Prepare(Source,CleanHead(Source),Policy,Inventory.Read(Source));
        Inventory.Stage(Source,State,Output,files,_=>{},default);
        return ledger;
    }

    void CommitPilot()
    {
        Git(Source,"add",".");
        Git(Source,"-c","user.name=Pilot","-c","user.email=test@example.test","-c","commit.gpgsign=false","commit","-qm","base");
    }

    [Fact]
    public void WorktreeKeepsConcurrentChangesAndNewFiles()
    {
        var book=StartPilot("first\na\nb\nc\nlast\n");
        File.WriteAllText(Path.Combine(Output,book.Files[0].Mask),"first\na\nb\nc\noutside\n");
        File.WriteAllText(Path.Combine(Output,"New.cs"),"class New {}");
        File.WriteAllText(Path.Combine(Output,"New.razor"),book.Map["OrnekKent"]);
        File.WriteAllText(Path.Combine(Source,"OrnekKent.cs"),"inside\na\nb\nc\nlast\n");
        CommitPilot();
        var changes=Import.Plan(book,Policy,Output,State,default);
        Assert.Equal(3,changes.Count);
        var review=Path.Combine(root,"review");
        Import.Apply(Source,CleanHead(Source),review,changes,default);
        Assert.Equal("inside\na\nb\nc\noutside\n",File.ReadAllText(Path.Combine(review,"OrnekKent.cs")));
        Assert.Equal("OrnekKent",File.ReadAllText(Path.Combine(review,"New.razor")));
        Assert.False(File.Exists(Path.Combine(Source,"New.cs")));
        Assert.Equal("",Git(Source,"status","--porcelain"));
    }

    [Fact]
    public void ConflictsStopBeforeWriting()
    {
        var book=StartPilot("first");
        File.WriteAllText(Path.Combine(Output,book.Files[0].Mask),"outside");
        File.WriteAllText(Path.Combine(Source,"OrnekKent.cs"),"inside");
        CommitPilot();
        Assert.Throws<InvalidDataException>(() => Import.Plan(book,Policy,Output,State,default));
        Assert.Equal("inside",File.ReadAllText(Path.Combine(Source,"OrnekKent.cs")));
    }
}
