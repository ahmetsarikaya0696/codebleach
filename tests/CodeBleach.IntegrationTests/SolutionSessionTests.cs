using CodeBleach.Pilot;
using CodeBleach.Solutions;
using static CodeBleach.Pilot.ProcessRunner;
using System.Text.Json;

public partial class PilotTests
{
    Ledger CreateSolutionSession()
    {
        Git(Source,"init","-q");
        Git(Source,"config","core.autocrlf","false");
        File.WriteAllText(Path.Combine(Source,"OrnekKent.cs"),"class OrnekKentController {}");
        File.WriteAllText(Path.Combine(Source,"Web.csproj"),"<Project><Company>private</Company></Project>");
        File.WriteAllText(Path.Combine(Source,"appsettings.json"),"""{"Password":"private"}""");
        CommitPilot();
        var input=Inventory.Read(Source).Where(i=>i.Decision=="text").ToList();
        var originals=new Dictionary<string,string> { ["Web.csproj"]=Ledger.Hash(input.Single(i=>i.Path=="Web.csproj").Bytes) };
        input[input.FindIndex(i=>i.Path=="Web.csproj")]=new("Web.csproj","text","<Project/>");
        var rules=Policy with { Stubs=new() { ["appsettings.json"]="{}" } };
        var (book,files)=Mask.Prepare(Source,CleanHead(Source),rules,input);
        Inventory.Stage(Source,State,Output,files,_=>{},default);
        Directory.CreateDirectory(Path.Combine(Output,"_local"));
        var generated=new Dictionary<string,string>();
        foreach (var path in new[]{"NuGet.Config","_local/example.nupkg"})
        {
            File.WriteAllText(Path.Combine(Output,path),"protected");
            generated[path]=Ledger.Hash(File.ReadAllBytes(Path.Combine(Output,path)));
        }
        var proof=SolutionProof.Capture(book,rules,Output,State,originals,generated,default);
        var json=JsonSerializer.Serialize(proof);
        Assert.DoesNotContain("Password",json);
        Assert.DoesNotContain("<Company>",json);
        return JsonSerializer.Deserialize<Ledger>(json)!;
    }

    [Fact]
    public void SolutionReviewRestoresOnlySourceEditsToSeparateWorktree()
    {
        var session=CreateSolutionSession();
        var policy=session.Solution!.Policy;
        var head=CleanHead(Source);
        var alias=session.Map["OrnekKent"];
        File.WriteAllText(Path.Combine(Output,alias+".cs"),"class "+alias+"Controller { public int Value => 7; }");
        File.WriteAllText(Path.Combine(Output,alias+".razor"),"<p>"+alias+"</p>");
        var plan=Import.Plan(session,policy,Output,State,default);
        Assert.Equal(2,plan.Count);
        var digest=Ledger.Hash(JsonSerializer.SerializeToUtf8Bytes(new {head,changes=plan}));
        var review=Path.Combine(root,"review");
        Assert.Equal(0,Import.Review(session,policy,State,Output,["--dry-run"],default));
        Assert.Equal(1,Import.Review(session,policy,State,Output,["--approve","stale",review],default));
        Assert.False(Directory.Exists(review));
        Assert.Equal(0,Import.Review(session,policy,State,Output,["--approve",digest,review],default));
        Assert.Contains("class OrnekKentController { public int Value",File.ReadAllText(Path.Combine(review,"OrnekKent.cs")));
        Assert.Equal("<p>OrnekKent</p>",File.ReadAllText(Path.Combine(review,"OrnekKent.razor")));
        Assert.Contains("private",File.ReadAllText(Path.Combine(review,"appsettings.json")));
        Assert.Contains("private",File.ReadAllText(Path.Combine(review,"Web.csproj")));
        Assert.Equal(head,CleanHead(Source));
        Assert.False(File.Exists(Path.Combine(Source,"OrnekKent.razor")));
    }

    [Theory]
    [InlineData("NuGet.Config")]
    [InlineData("_local/example.nupkg")]
    [InlineData("_local/extra.nupkg")]
    [InlineData("appsettings.json")]
    [InlineData("Web.csproj")]
    public void SolutionReviewRejectsModifiedOrAddedArtifacts(string path)
    {
        var session=CreateSolutionSession();
        File.AppendAllText(Path.Combine(Output,path),"changed");
        Assert.Throws<InvalidDataException>(()=>Import.Plan(session,session.Solution!.Policy,Output,State,default));
    }

    [Fact]
    public async Task SolutionSessionCliRequiresProtectedStateAndACleanGitRoot()
    {
        var solution=Path.Combine(Source,"OrnekKent.slnx");
        File.WriteAllText(solution,"""<Solution><Project Path="Web.csproj"/></Solution>""");
        File.WriteAllText(Path.Combine(Source,"Web.csproj"),"<Project/>");
        Assert.Equal(0,await CodeBleach.ProgramRoot.InvokeAsync(["solution-import","--help"]));
        Assert.Equal(1,SolutionExport.Run([solution,"-o",Output,"--state",State]));
        Assert.False(Directory.Exists(Output));
        Assert.False(Directory.Exists(State));
    }

    [Fact]
    public void SolutionImportIgnoresBuildFoldersButRejectsUnexpectedFiles()
    {
        var session=CreateSolutionSession();
        foreach (var path in new[]{"Project/bin/Debug","Project/obj",".git/hooks",".vs"})
        {
            var folder=Directory.CreateDirectory(Path.Combine(Output,path));
            File.WriteAllText(Path.Combine(folder.FullName,"Generated.cs"),"must not come back");
        }
        File.WriteAllText(Path.Combine(Output,"New.cs"),"class New {}");
        var changes=Import.Plan(session,session.Solution!.Policy,Output,State,default);
        Assert.Equal("New.cs",Assert.Single(changes).Path);
        File.WriteAllText(Path.Combine(Output,"untrusted.dll"),"untrusted");
        Assert.Throws<InvalidDataException>(()=>Import.Plan(session,session.Solution.Policy,Output,State,default));
    }

    [Fact]
    public void IgnoredSolutionBuildFoldersCannotBeLinks()
    {
        if (OperatingSystem.IsWindows()) return;
        var session=CreateSolutionSession();
        Directory.CreateSymbolicLink(Path.Combine(Output,"obj"),Source);
        Assert.Throws<InvalidDataException>(()=>Import.Plan(session,session.Solution!.Policy,Output,State,default));
    }
}
