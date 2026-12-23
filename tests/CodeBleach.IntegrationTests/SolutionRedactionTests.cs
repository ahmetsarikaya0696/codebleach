using CodeBleach.Solutions;

public partial class PilotTests
{
    [LocalFeedFact]
    public void SourceRedactionPreservesNamesAndBlocksUnresolvedValues()
    {
        string slnx=Path.Combine(Source,"Acme.slnx");
        File.WriteAllText(slnx,"""<Solution><Project Path="Web.csproj"/></Solution>""");
        File.WriteAllText(Path.Combine(Source,"Web.csproj"),"<Project/>");
        var cs=Path.Combine(Source,"Worker.cs");
        const string code="""
            class Worker {
                string password = "PrivateExample";
                string database = "Server=example;Database=demo;Password=PrivateExample";
                string auth = "Bearer PrivateExample";
                string display = "public";
            }
            """;
        File.WriteAllText(cs,code);
        File.WriteAllText(Path.Combine(Source,"form.js"),"const token = 'PrivateExample';");
        File.WriteAllText(Path.Combine(Source,"view.razor"),"<p>person@example.test 12345678901</p>");
        File.WriteAllText(Path.Combine(Source,"cfg.json"),"""{"Password":"PrivateExample"}""");
        Assert.Equal(2,SolutionExport.Run([slnx,"--redact-source","-o",Output]));
        Assert.Equal(1,SolutionExport.Run([slnx,"--skip-local-nuget","--state",State,"--redact-source","-o",Output]));
        Assert.Equal(1,SolutionExport.Run([slnx,"--skip-local-nuget","-o",Output]));
        string[] args=[slnx,"--skip-local-nuget","--auto-exclude","--redact-source","-o",Output];
        Assert.Equal(0,SolutionExport.Run(args));
        Assert.Equal(code,File.ReadAllText(cs));
        Assert.Contains("string password = \"\";",File.ReadAllText(Path.Combine(Output,"Worker.cs")));
        Assert.Contains("string display = \"public\";",File.ReadAllText(Path.Combine(Output,"Worker.cs")));
        Assert.Equal("<p>REDACTED_EMAIL 0</p>",File.ReadAllText(Path.Combine(Output,"view.razor")));
        foreach (var path in Directory.GetFiles(Output))
            Assert.DoesNotContain("PrivateExample",File.ReadAllText(path));
        File.WriteAllText(cs,"class Worker { string token = \"one\" + \"two\"; }");
        args[^1]=Path.Combine(root,"blocked");
        Assert.Equal(1,SolutionExport.Run(args));
        Assert.False(Directory.Exists(args[^1]));
    }
}
