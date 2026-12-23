using CodeBleach.Solutions;

public partial class PilotTests
{
    [LocalFeedFact]
    public void CompleteInterpolatedSecretsAndBearerValuesAreRemovedOnlyFromReviewCopy()
    {
        var slnx=Path.Combine(Source,"Acme.slnx");
        File.WriteAllText(slnx,"""<Solution><Project Path="Web.csproj"/></Solution>""");
        File.WriteAllText(Path.Combine(Source,"Web.csproj"),"<Project/>");
        const string code="""
            class Worker {
                string Header(string part) => $"Bearer PrivateExample{part}";
                string Label(string part) => $"Hello {part}";
            }
            """;
        File.WriteAllText(Path.Combine(Source,"Worker.cs"),code);
        File.WriteAllText(Path.Combine(Source,"main.js"),"const auth = 'Bearer PrivateExample';");
        string[] args=[slnx,"--skip-local-nuget","-o",Output];
        Assert.Equal(1,SolutionExport.Run(args));
        Assert.Equal(0,SolutionExport.Run([..args,"--redact-source"]));
        Assert.Equal(code,File.ReadAllText(Path.Combine(Source,"Worker.cs")));
        var review=File.ReadAllText(Path.Combine(Output,"Worker.cs"));
        Assert.DoesNotContain("PrivateExample",review);
        Assert.Contains("Hello {part}",review);
        Assert.Equal("const auth = 'REDACTED';",File.ReadAllText(Path.Combine(Output,"main.js")));
    }
}
