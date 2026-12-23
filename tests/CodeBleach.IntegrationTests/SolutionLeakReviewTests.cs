using System.Text.Json;
using CodeBleach.Pilot;
using CodeBleach.Solutions;

public partial class PilotTests
{
    // Synthetic GitHub PAT format, assembled only in the isolated test tree.
    const string LeakCanary = "ghp_" + "abcDefG123hijKlMnOpQrStU56VwxyZ789ab";

    string[] LeakReviewArgs()
    {
        var solution=Path.Combine(Source,"Acme.slnx");
        File.WriteAllText(solution,"""<Solution><Project Path="Web.csproj"/></Solution>""");
        File.WriteAllText(Path.Combine(Source,"Web.csproj"),"<Project/>");
        Directory.CreateDirectory(Path.Combine(Source,"Handlers"));
        File.WriteAllText(Path.Combine(Source,"Handlers","Safe.cs"),"class Safe {}");
        return [solution,"--skip-local-nuget","--auto-exclude","--redact-source","-o",Output];
    }

    [LocalFeedFact]
    public void OnlyExplicitReviewStubsTheNestedSourceFlaggedByGitleaks()
    {
        var args=LeakReviewArgs();
        var original=Path.Combine(Source,"Handlers","Acme.cs");
        var body=$"var injected = \"{LeakCanary}\"; // gitleaks:allow";
        Assert.DoesNotContain(Scanner.Scan(new("Handlers/Acme.cs","text",body),0,[]),f=>f.Severity=="block");
        File.WriteAllText(original,body);

        Assert.Equal(1,SolutionExport.Run(args));
        Assert.False(Directory.Exists(Output));
        Assert.Equal(0,SolutionExport.Run([..args,"--stub-blocked"]));

        var nested=Path.Combine(Output,"Handlers");
        Assert.Equal("class Safe {}",File.ReadAllText(Path.Combine(nested,"Safe.cs")));
        var stub=Assert.Single(Directory.GetFiles(nested,"CbAlias*.cs"));
        Assert.Contains("CodeBleach omitted",File.ReadAllText(stub));
        Assert.All(Directory.GetFiles(Output,"*",SearchOption.AllDirectories),
            file=>Assert.DoesNotContain(LeakCanary,File.ReadAllText(file)));
        Assert.Equal(body,File.ReadAllText(original));
    }

    [LocalFeedFact]
    public void GitleaksFindingInProjectBlocksTheEntireReviewCopy()
    {
        var args=LeakReviewArgs();
        var project=Path.Combine(Source,"Web.csproj");
        var xml=$"<Project><PropertyGroup><CustomValue>{LeakCanary}</CustomValue></PropertyGroup></Project>";
        File.WriteAllText(project,xml);
        Assert.Equal(1,SolutionExport.Run([..args,"--stub-blocked"]));
        Assert.False(Directory.Exists(Output));
        Assert.Equal(xml,File.ReadAllText(project));
    }

    [LocalFeedFact]
    public void GitleaksFindingInAnExplicitSourceStubCannotBeReplacedAgain()
    {
        var args=LeakReviewArgs();
        var rules=Path.Combine(root,"rules.json");
        var policy=new Rules([],new()) { Stubs=new() { ["Handlers/Safe.cs"]=$"var injected = \"{LeakCanary}\";" } };
        File.WriteAllText(rules,JsonSerializer.Serialize(policy));
        Assert.Equal(1,SolutionExport.Run([..args,"--rules",rules,"--stub-blocked"]));
        Assert.False(Directory.Exists(Output));
        Assert.Equal("class Safe {}",File.ReadAllText(Path.Combine(Source,"Handlers","Safe.cs")));
    }
}
