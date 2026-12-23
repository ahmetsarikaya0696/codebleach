using CodeBleach.Solutions;

public partial class PilotTests
{
    [LocalFeedFact]
    public void SourceReviewSkipsBrokenNuGetMetadataButStillMasksSources()
    {
        var slnx=Path.Combine(Source,"OrnekKent.slnx");
        File.WriteAllText(slnx,"""<Solution><Project Path="Web.csproj"/></Solution>""");
        File.WriteAllText(Path.Combine(Source,"Web.csproj"),
            """<Project><ItemGroup><PackageReference Include="Missing.Library" Version="1.0.0"/></ItemGroup></Project>""");
        var obj=Directory.CreateDirectory(Path.Combine(Source,"obj"));
        File.WriteAllText(Path.Combine(obj.FullName,"project.assets.json"),
            """{"packageFolders":{},"libraries":{"Missing.Library/1.0.0":{"type":"package"}}}""");
        File.WriteAllText(Path.Combine(Source,"Demo.cs"),"namespace OrnekKent; class Demo {}");
        Assert.Equal(1,SolutionExport.Run([slnx,"-o",Output]));
        Assert.False(Directory.Exists(Output));
        File.WriteAllText(Path.Combine(Source,"NuGet.Config"),"invalid XML");
        var feed=Directory.CreateDirectory(Path.Combine(Source,"LocalNuget"));
        File.WriteAllText(Path.Combine(feed.FullName,"private.txt"),"Password=example");
        Assert.Equal(0,SolutionExport.Run([slnx,"--skip-local-nuget","-o",Output]));
        Assert.Empty(Directory.GetFiles(Path.Combine(Output,"_local"),"*",SearchOption.AllDirectories));
        Assert.False(Directory.Exists(Path.Combine(Output,"LocalNuget")));
        Assert.DoesNotContain("OrnekKent",File.ReadAllText(Path.Combine(Output,"Demo.cs")));
        Assert.Contains("Missing.Library",File.ReadAllText(Path.Combine(Output,"Web.csproj")));
        Assert.DoesNotContain("https:",File.ReadAllText(Path.Combine(Output,"NuGet.Config")));
    }

    [Fact]
    public void SkipCannotBeCombinedWithAnExplicitFeed()
    {
        Assert.Equal(2,SolutionExport.Run(["Demo.slnx","--feed","feed","--skip-local-nuget"]));
        Assert.Equal(2,SolutionExport.Run(["Demo.slnx","--skip-local-nuget","--rules"]));
    }
}
