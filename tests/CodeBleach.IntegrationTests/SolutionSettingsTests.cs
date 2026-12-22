using CodeBleach.Solutions;

public partial class PilotTests
{
    [LocalFeedFact]
    public void SolutionExportReplacesSettingsBeforeMaskingAndHonorsReviewedStubs()
    {
        var solution=Path.Combine(Source,"OrnekKent.slnx");
        File.WriteAllText(solution,"""<Solution><Project Path="Web.csproj"/></Solution>""");
        File.WriteAllText(Path.Combine(Source,"Web.csproj"),
            """<Project Sdk="Microsoft.NET.Sdk.Web"><PropertyGroup><UserSecretsId>private-id</UserSecretsId><Product>private-product</Product><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>""");
        Directory.CreateDirectory(Path.Combine(Source,"Properties"));
        var launch=Path.Combine(Source,"Properties","launchSettings.json");
        File.WriteAllText(launch,"""{"profiles":{"ABC":{"applicationUrl":"http://localhost:5001"}}}""");
        const string original="""{"ConnectionStrings":{"Main":"Server=internal;Password=NeverExport"}}""";
        foreach (var name in new[]{"appsettings.json","AppSettings.Staging.json"})
            File.WriteAllText(Path.Combine(Source,name),original);
        var rules=Path.Combine(root,"rules.json");
        File.WriteAllText(rules,"""{"Names":[],"Targets":{},"Stubs":{"appsettings.json":"{\"Demo\":true}"}}""");
        Assert.Equal(0,SolutionExport.Run([solution,"--rules",rules,"-o",Output]));
        Assert.Equal(original,File.ReadAllText(Path.Combine(Source,"appsettings.json")));
        Assert.Equal("""{"profiles":{}}""",File.ReadAllText(Path.Combine(Output,"Properties","launchSettings.json")));
        Assert.Equal("""{"Demo":true}""",File.ReadAllText(Path.Combine(Output,"appsettings.json")));
        Assert.Equal("{}",File.ReadAllText(Path.Combine(Output,"AppSettings.Staging.json")));
        var project=File.ReadAllText(Path.Combine(Output,"Web.csproj"));
        Assert.Contains("net10.0",project);
        Assert.DoesNotContain("private-",project);
    }

    [LocalFeedFact]
    public void SolutionSettingsDoNotExemptOtherJson()
    {
        var solution=Path.Combine(Source,"OrnekKent.slnx");
        File.WriteAllText(solution,"""<Solution><Project Path="Web.csproj"/></Solution>""");
        File.WriteAllText(Path.Combine(Source,"Web.csproj"),"<Project/>");
        File.WriteAllText(Path.Combine(Source,"appsettingsBackup.json"),"""{"password":"test"}""");
        Assert.Equal(1,SolutionExport.Run([solution,"-o",Output]));
        Assert.False(Directory.Exists(Output));
    }
}
