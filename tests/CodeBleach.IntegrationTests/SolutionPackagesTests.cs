using CodeBleach.Solutions;
using System.IO.Compression;
using System.Xml.Linq;

public sealed class SolutionPackagesTests : IDisposable
{
    readonly string root=Directory.CreateTempSubdirectory().FullName;
    public void Dispose()=>Directory.Delete(root,true);

    void Package(string id,string version,string? child=null,string range="[1.0,2.0)")
    {
        using var archive=ZipFile.Open(Path.Combine(root,"feed",id+"."+version+".nupkg"),ZipArchiveMode.Create);
        using var stream=archive.CreateEntry(id+".nuspec").Open();
        new XElement("package",new XElement("metadata",new XElement("id",id),new XElement("version",version),
            child==null ? null : new XElement("dependencies",new XElement("dependency",
                new XAttribute("id",child),new XAttribute("version",range))))).Save(stream);
    }

    [Fact]
    public void ReadsOnlyReachablePackagesAndHonorsRanges()
    {
        Directory.CreateDirectory(Path.Combine(root,"feed"));
        Package("Sample.Library","2.0.0","Sample.Common");
        Package("Sample.Common","1.1.0");
        Package("Sample.Common","2.0.0");
        Package("Unrelated","1.0.0");
        var solution=Path.Combine(root,"Sample.slnx");
        File.WriteAllText(solution,"""<Solution><Project Path="Sample.csproj"/></Solution>""");
        File.WriteAllText(Path.Combine(root,"Sample.csproj"),"""<Project><ItemGroup><PackageReference Include="Sample.Library" Version="2.0.0"/></ItemGroup></Project>""");
        File.WriteAllText(Path.Combine(root,"NuGet.Config"),"""<configuration><packageSources><add key="local" value="feed"/></packageSources></configuration>""");
        var graph=new SolutionGraph(solution);
        var result=new LocalPackages(graph);
        Assert.Equal(2,result.Selected.Count);
        Assert.Equal("1.1.0",result.Selected.Single(x=>x.Id=="Sample.Common").Version.ToString());
        Assert.DoesNotContain(graph.Read(),f=>f.Path.StartsWith("feed/"));
        File.Delete(Path.Combine(root,"feed","Sample.Common.1.1.0.nupkg"));
        Assert.Throws<InvalidDataException>(()=>new LocalPackages(graph));
    }

    SolutionGraph Restored(string source)
    {
        var feed=Directory.CreateDirectory(Path.Combine(root,"feed")).FullName;
        var cache=Directory.CreateDirectory(Path.Combine(root,"obj","cache")).FullName;
        var folder=Directory.CreateDirectory(Path.Combine(cache,"vendor.library","2.0.0")).FullName;
        var obj=Directory.CreateDirectory(Path.Combine(root,"obj")).FullName;
        Package("Vendor.Library","2.0.0");
        File.Move(Path.Combine(feed,"Vendor.Library.2.0.0.nupkg"),Path.Combine(folder,"vendor.library.2.0.0.nupkg"));
        File.WriteAllText(Path.Combine(folder,".nupkg.metadata"),System.Text.Json.JsonSerializer.Serialize(new { source }));
        var assets=new {
            packageFolders=new Dictionary<string,object>{{cache,new {}}},
            libraries=new Dictionary<string,object>{{"Vendor.Library/2.0.0",new { type="package" }}}
        };
        File.WriteAllText(Path.Combine(obj,"project.assets.json"),System.Text.Json.JsonSerializer.Serialize(assets));
        var solution=Path.Combine(root,"Sample.slnx");
        File.WriteAllText(solution,"""<Solution><Project Path="Sample.csproj"/></Solution>""");
        File.WriteAllText(Path.Combine(root,"Sample.csproj"),"""<Project><ItemGroup><PackageReference Include="Vendor.Library" Version="2.0.0"/></ItemGroup></Project>""");
        File.WriteAllText(Path.Combine(root,"NuGet.Config"),"""<configuration><packageSources><add key="nuget.org" value="feed"/></packageSources></configuration>""");
        return new SolutionGraph(solution);
    }

    [Theory]
    [InlineData("https://API.NUGET.ORG/v3/index.json",true)]
    [InlineData("https://www.nuget.org/api/v2/",true)]
    [InlineData("https://nuget.org/api/v2",true)]
    [InlineData("https://api.nuget.org.example.test/v3/index.json",false)]
    [InlineData("https://example.test/nuget.org/index.json",false)]
    [InlineData("https://api.nuget.org@example.test/v3/index.json",false)]
    public void RestoredSourceWinsOverFeedNameAndLocalMirror(string source,bool fromNuget)
    {
        var graph=Restored(source);
        File.WriteAllText(Path.Combine(root,"feed","Vendor.Library.2.0.0.nupkg"),"invalid duplicate");
        var result=new LocalPackages(graph);
        Assert.Equal(fromNuget,result.PublicIds.Contains("Vendor.Library"));
        Assert.Equal(fromNuget ? 0 : 1,result.Selected.Count);
    }

    [Fact]
    public void TransitivePublicDependencyIsNotRepacked()
    {
        Restored("https://api.nuget.org/v3/index.json");
        Package("Sample.Tools","1.0.0","Vendor.Library","[2.0,3.0)");
        File.WriteAllText(Path.Combine(root,"Sample.csproj"),"""<Project><ItemGroup><PackageReference Include="Sample.Tools" Version="1.0.0"/></ItemGroup></Project>""");
        var result=new LocalPackages(new SolutionGraph(Path.Combine(root,"Sample.slnx")));
        Assert.Equal("Sample.Tools",Assert.Single(result.Selected).Id);
        Assert.Contains("Vendor.Library",result.PublicIds);
    }

    [Fact]
    public void MissingRestoreMetadataCannotFallBackToDuplicate()
    {
        var graph=Restored("https://api.nuget.org/v3/index.json");
        File.Delete(Path.Combine(root,"obj","cache","vendor.library","2.0.0",".nupkg.metadata"));
        Package("Vendor.Library","2.0.0");
        Assert.Throws<InvalidDataException>(()=>new LocalPackages(graph));
    }

    [LocalFeedFact]
    public void ExportPreservesPublicReferenceAndDoesNotCopyArchive()
    {
        Restored("https://api.nuget.org/v3/index.json");
        Package("Vendor.Library","2.0.0");
        var output=root+"-output";
        try
        {
            Assert.Equal(0,SolutionExport.Run([Path.Combine(root,"Sample.slnx"),"-o",output]));
            Assert.Empty(Directory.GetFiles(output,"*.nupkg",SearchOption.AllDirectories));
            var project=XDocument.Load(Directory.GetFiles(output,"*.csproj").Single());
            var reference=project.Descendants("PackageReference").Single();
            Assert.Equal("Vendor.Library",reference.Attribute("Include")!.Value);
            Assert.Equal("2.0.0",reference.Attribute("Version")!.Value);
            Assert.Contains("https://api.nuget.org/v3/index.json",File.ReadAllText(Path.Combine(output,"NuGet.Config")));
        }
        finally { if (Directory.Exists(output)) Directory.Delete(output,true); }
    }

    [Fact]
    public void EveryProjectMustProveTheOriginOfItsRestoredVersion()
    {
        Restored("https://api.nuget.org/v3/index.json");
        var second=Directory.CreateDirectory(Path.Combine(root,"Second")).FullName;
        var obj=Directory.CreateDirectory(Path.Combine(second,"obj")).FullName;
        File.Copy(Path.Combine(root,"Sample.csproj"),Path.Combine(second,"Other.csproj"));
        File.WriteAllText(Path.Combine(obj,"project.assets.json"),
            """{"packageFolders":{},"libraries":{"Vendor.Library/2.0.0":{"type":"package"}}}""");
        var solution=Path.Combine(root,"Sample.slnx");
        File.WriteAllText(solution,
            """<Solution><Project Path="Sample.csproj"/><Project Path="Second/Other.csproj"/></Solution>""");
        Assert.Throws<InvalidDataException>(()=>new LocalPackages(new SolutionGraph(solution)));
    }
}
