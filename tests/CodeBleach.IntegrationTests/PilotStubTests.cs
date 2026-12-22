using CodeBleach.Pilot;
using static CodeBleach.Pilot.ProcessRunner;

public partial class PilotTests
{
    [Fact]
    public void OnlyReviewedLocalSubstitutesCanLeave()
    {
        var rules = Policy with { Stubs = new()
        {
            ["Identity.cs"]="class Identity { public string User => \"LocalOnly\"; }",
            ["Client.cs"]="class Client { public int Fetch() => 7; }",
            ["settings.json"]="{}"
        }};
        Git(Source,"init","-q");
        foreach (var path in rules.Stubs.Keys.Append("NuGet.Config"))
            File.WriteAllText(Path.Combine(Source,path),"Password=never-copy-me");
        CommitPilot();
        var (book,files)=Mask.Prepare(Source,CleanHead(Source),rules,Inventory.Read(Source));
        Assert.All(book.Files,s=>Assert.True(s.Synthetic));
        Assert.DoesNotContain("never-copy-me",System.Text.Json.JsonSerializer.Serialize(book));
        Assert.All(files,f=>Assert.DoesNotContain("never-copy-me",f.Text));
        Assert.Contains("<clear />",files.Single(i=>i.Path=="NuGet.Config").Text);
        Inventory.Stage(Source,State,Output,files,p=>Transfer.Check(p,book,rules,default),default);
        RoundTrip.Verify(book,Output,rules,default);
        Assert.Empty(Import.Plan(book,rules,Output,State,default));
        File.AppendAllText(Path.Combine(Output,"Identity.cs"),"// edited");
        Assert.Throws<InvalidDataException>(()=>Import.Plan(book,rules,Output,State,default));
    }

    [Fact]
    public void UnknownOrSensitiveStubsFailClosed()
    {
        var rules = Policy with { Stubs = new() { ["A.cs"]="Password=example" } };
        Assert.Throws<InvalidDataException>(()=>Mask.Prepare(Source,"base",rules,[new("B.cs","text")]));
        Assert.Throws<InvalidDataException>(()=>Mask.Prepare(Source,"base",rules,[new("A.cs","text")]));
    }
}
