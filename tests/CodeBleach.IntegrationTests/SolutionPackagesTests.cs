using CodeBleach.Solutions;
using System.IO.Compression;
using System.Xml.Linq;

public sealed class SolutionPackagesTests : IDisposable
{
    readonly string root=Directory.CreateTempSubdirectory().FullName;
    public void Dispose()=>Directory.Delete(root,true);

    void Package(string id,string version,string? child=null)
    {
        using var archive=ZipFile.Open(Path.Combine(root,"feed",id+"."+version+".nupkg"),ZipArchiveMode.Create);
        using var stream=archive.CreateEntry(id+".nuspec").Open();
        new XElement("package",new XElement("metadata",new XElement("id",id),new XElement("version",version),
            child==null ? null : new XElement("dependencies",new XElement("dependency",
                new XAttribute("id",child),new XAttribute("version","[1.0,2.0)"))))).Save(stream);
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
}
