using CodeBleach.Solutions;

public partial class PilotTests
{
    [LocalFeedFact]
    public void HandlebarsTemplatesAreMaskedAndAudited()
    {
        var slnx=Path.Combine(Source,"OrnekKent.slnx");
        File.WriteAllText(slnx,"""<Solution><Project Path="Web.csproj"/></Solution>""");
        File.WriteAllText(Path.Combine(Source,"Web.csproj"),"<Project/>");
        var template=Path.Combine(Source,"Report.hbs");
        File.WriteAllText(template,"<div>OrnekKent {{name}}</div>");
        Assert.Equal(0,SolutionExport.Run([slnx,"--skip-local-nuget","-o",Output]));
        var masked=File.ReadAllText(Path.Combine(Output,"Report.hbs"));
        Assert.DoesNotContain("OrnekKent",masked);
        Assert.Contains("{{name}}",masked);
        File.WriteAllText(template,"Password=example");
        var other=Path.Combine(root,"blocked");
        Assert.Equal(1,SolutionExport.Run([slnx,"--skip-local-nuget","-o",other]));
        Assert.False(Directory.Exists(other));
    }
}
