using CodeBleach.Pilot;
using CodeBleach.Solutions;

public partial class PilotTests
{
    static IEnumerable<Finding> ScanProject(string body,string[]? names=null)=>
        Scanner.Scan(new("Web.csproj","text","<Project><ItemGroup>"+body+"</ItemGroup></Project>"),1,names??[]);

    [Theory]
    [InlineData("<PackageReference Include='Example.NET' Version='1.0.0' />")]
    [InlineData("<PackageReference\r\n Version='1.0'\r\n Update = \"Example.IO.Client\" />")]
    [InlineData("<PackageReference Remove='Example.App'/>")]
    [InlineData("<PackageVersion Include='Example.Test' Version='2.0.1'/>")]
    [InlineData("<PackageReference Include='Example.NET'/><PackageReference Include='Sample.IO'/>")]
    public void PackageIdentityIsNotAHost(string body)=>
        Assert.DoesNotContain(ScanProject(body),f=>f.Rule=="endpoint");

    [Theory]
    [InlineData("<PackageReference Include='Example.NET' Source='private.test'/>")]
    [InlineData("<PackageReference Include='Example.NET'/><!-- internal.test -->")]
    [InlineData("<PackageReference Include='Example.NET'><Host>internal.test</Host></PackageReference>")]
    [InlineData("<PackageReference Include='Example.NET'/><Target Include='internal.test'/>")]
    [InlineData("<PackageReference Include='https://private.test/path'/>")]
    [InlineData("<PackageReference Include='10.2.3.4'/>")]
    [InlineData("<PackageReference Include='host.test:1234'/>")]
    [InlineData("<PackageReference Include='Example.NET' Source='private%2etest'/>")]
    [InlineData("<!-- <PackageReference Include='private.test'/> -->")]
    [InlineData("<PackageReference Include='private.test'/> <unclosed>")]
    public void OtherEndpointsStillBlock(string body)=>
        Assert.Contains(ScanProject(body),f=>f.Rule=="endpoint");

    [Fact]
    public void DictionaryAndSensitiveFindingsRemainVisible()
    {
        Assert.Contains(ScanProject("<PackageReference Include='Private.NET'/>",["Private.NET"]),f=>f.Rule=="dictionary");
        Assert.Contains(ScanProject("<PackageReference Include='Example.NET' Password='example'/>"),f=>f.Rule=="personal-or-secret");
    }

    [LocalFeedFact]
    public void FourPackageReferencesSurviveReviewAndRealAddressStopsExport()
    {
        var slnx=Path.Combine(Source,"Acme.slnx");
        string[] ids=["Example.NET","Demo.IO.Serialization","private.test","Library.Core.App"];
        File.WriteAllText(slnx,"<Solution>"+string.Concat(ids.Select((_,i)=>$"<Project Path='Web{i}.csproj'/>"))+"</Solution>");
        for (int i=0;i<ids.Length;i++)
            File.WriteAllText(Path.Combine(Source,$"Web{i}.csproj"),$"<Project><ItemGroup><PackageReference Include='{ids[i]}' Version='1.2.3'/></ItemGroup></Project>");
        string[] args=[slnx,"--skip-local-nuget","--auto-exclude","--redact-source","--stub-blocked","-o",Output];
        Assert.Equal(0,SolutionExport.Run(args));
        var copies=Directory.GetFiles(Output,"*.csproj").Select(File.ReadAllText).ToArray();
        Assert.Equal(ids.Length,copies.Length);
        for (int i=0;i<ids.Length;i++)
            Assert.Contains(File.ReadAllText(Path.Combine(Source,$"Web{i}.csproj")),copies);
        File.WriteAllText(Path.Combine(Source,"Web0.csproj"),"<Project><ItemGroup><PackageReference Include='https://private.test'/></ItemGroup></Project>");
        args[^1]=Path.Combine(root,"blocked");
        Assert.Equal(1,SolutionExport.Run(args));
        Assert.False(Directory.Exists(args[^1]));
    }
}
