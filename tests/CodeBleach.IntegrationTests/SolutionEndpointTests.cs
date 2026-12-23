using CodeBleach.Solutions;

public partial class PilotTests
{
    [LocalFeedFact]
    public void RedactsCompleteUrlsWithoutDiscardingSource()
    {
        var slnx=Path.Combine(Source,"Acme.slnx");
        File.WriteAllText(slnx,"""<Solution><Project Path="Web.csproj"/></Solution>""");
        File.WriteAllText(Path.Combine(Source,"Web.csproj"),"<Project/>");
        var original=Path.Combine(Source,"Worker.cs");
        File.WriteAllText(original,"""class Worker { string uri = "https://user:example@secret.test:5001/data?token=PrivateExample#more"; }""");
        File.WriteAllText(Path.Combine(Source,"Page.razor"),"""<a href="https://secret.test/login">Label</a>""");
        string[] args=[slnx,"--skip-local-nuget","-o",Output];
        Assert.Equal(1,SolutionExport.Run(args));
        Assert.Equal(0,SolutionExport.Run([..args,"--redact-source"]));
        Assert.Contains("PrivateExample",File.ReadAllText(original));
        Assert.Equal("""class Worker { string uri = "https://redacted.invalid/"; }""",
            File.ReadAllText(Path.Combine(Output,"Worker.cs")));
        Assert.Equal("""<a href="https://redacted.invalid/">Label</a>""",
            File.ReadAllText(Path.Combine(Output,"Page.razor")));
    }
}
