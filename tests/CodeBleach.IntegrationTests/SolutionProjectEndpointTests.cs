using CodeBleach.Solutions;
using CodeBleach.Pilot;

public partial class PilotTests
{
    [Fact]
    public void VersionExemptionIsLocalToBuildMetadata()
    {
        const string xmlns="""<Project xmlns="http://schemas.microsoft.com/developer/msbuild/2003"/>""";
        Assert.DoesNotContain(Scanner.Scan(new("Web.csproj","text",xmlns),0,[]),f=>f.Rule=="endpoint");
        Assert.Contains(Scanner.Scan(new("Web.csproj","text",xmlns+"<Host>private.test</Host>"),0,[]),f=>f.Rule=="endpoint");
        const string version="""<PackageReference Include="Sample" Version="1.2.3.4" /><AssemblyVersion>1.2.3.4</AssemblyVersion>""";
        Assert.DoesNotContain(Scanner.Scan(new("Web.csproj","text",version),0,[]),f=>f.Rule=="endpoint");
        Assert.Contains(Scanner.Scan(new("Web.csproj","text",version+"<Host>1.2.3.4</Host>"),0,[]),f=>f.Rule=="endpoint");
        Assert.Contains(Scanner.Scan(new("Web.config","text",version),0,[]),f=>f.Rule=="endpoint");
    }

    [LocalFeedFact]
    public void ReviewKeepsProjectGraphAndPackageIdsWhileRemovingEndpoints()
    {
        var slnx=Path.Combine(Source,"Acme.slnx");
        File.WriteAllText(slnx,"""<Solution><Project Path="Web.csproj"/></Solution>""");
        var project=Path.Combine(Source,"Web.csproj");
        File.WriteAllText(project,"""
            <Project Sdk="Microsoft.NET.Sdk">
              <!-- https://private.test -->
              <PropertyGroup><DeployHost>private.test</DeployHost><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <ItemGroup><ProjectReference Include="Core.csproj"/><PackageReference Include="Sample" Version="1.2.3.4" /></ItemGroup>
            </Project>
            """);
        File.WriteAllText(Path.Combine(Source,"Core.csproj"),"<Project/>");
        File.WriteAllText(Path.Combine(Source,"web.config"),"""<configuration><add value="https://private.test"/></configuration>""");
        string[] args=[slnx,"--skip-local-nuget","--redact-source","-o",Output];
        Assert.Equal(1,SolutionExport.Run(args));
        Assert.False(Directory.Exists(Output));
        Assert.Equal(0,SolutionExport.Run([..args,"--stub-blocked"]));
        var text=File.ReadAllText(Path.Combine(Output,"Web.csproj"));
        Assert.Contains("Core.csproj",text);
        Assert.Contains("Sample",text);
        Assert.Contains("1.2.3.4",text);
        Assert.Contains("net10.0",text);
        Assert.Contains("private.test",File.ReadAllText(project));
        Assert.DoesNotContain("private.test",text);
        Assert.Contains("CodeBleach omitted",File.ReadAllText(Path.Combine(Output,"web.config")));
    }
}
