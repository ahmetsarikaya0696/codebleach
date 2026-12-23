using CodeBleach.Solutions;

public partial class PilotTests
{
    [LocalFeedFact]
    public void IncompleteReviewOnlyReplacesBlockedSourceBodies()
    {
        var slnx=Path.Combine(Source,"Acme.slnx");
        File.WriteAllText(slnx,"""<Solution><Project Path="Web.csproj"/></Solution>""");
        var project=Path.Combine(Source,"Web.csproj");
        File.WriteAllText(project,"<Project/>");
        File.WriteAllText(Path.Combine(Source,"Safe.cs"),"class Safe {}");
        var blocked=Path.Combine(Source,"Acme.cs");
        File.WriteAllText(blocked,"var token = \"Canary\" + \"suffix\";");
        File.WriteAllText(Path.Combine(Source,"View.cshtml"),"<p>https://example.test</p>");
        string[] args=[slnx,"--skip-local-nuget","-o",Output];
        Assert.Equal(2,SolutionExport.Run([..args,"--stub-blocked"]));
        Assert.Equal(2,SolutionExport.Run([..args,"--redact-source","--stub-blocked","--state",State]));
        Assert.Equal(1,SolutionExport.Run([..args,"--redact-source"]));
        Assert.False(Directory.Exists(Output));
        Assert.Equal(0,SolutionExport.Run([..args,"--redact-source","--stub-blocked"]));
        Assert.Equal("class Safe {}",File.ReadAllText(Path.Combine(Output,"Safe.cs")));
        Assert.Contains("Canary",File.ReadAllText(blocked));
        Assert.Contains("CodeBleach omitted",File.ReadAllText(Path.Combine(Output,"View.cshtml")));
        Assert.Contains("CodeBleach omitted",File.ReadAllText(Directory.GetFiles(Output,"CbAlias*.cs").Single()));
        Assert.All(Directory.GetFiles(Output),file=>Assert.DoesNotContain("Canary",File.ReadAllText(file)));
        File.WriteAllText(project,"<Project><!-- Password=Canary --></Project>");
        args[^1]=Path.Combine(root,"blocked");
        Assert.Equal(1,SolutionExport.Run([..args,"--redact-source","--stub-blocked"]));
        Assert.False(Directory.Exists(args[^1]));
    }
}
