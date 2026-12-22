using System.IO.Compression;
using System.Text.Json;
using System.Xml.Linq;
using CodeBleach.Solutions;

public sealed class SolutionPackageOriginRegressionTests : IDisposable
{
    readonly string root=Directory.CreateTempSubdirectory().FullName;
    public void Dispose()=>Directory.Delete(root,true);

    string CreateSolution(string secondVersion)
    {
        var src=Directory.CreateDirectory(Path.Combine(root,"src")).FullName;
        var cache=Directory.CreateDirectory(Path.Combine(root,"cache")).FullName;
        void Package(string id,string version,string? child=null,string childVersion="1.0.0")
        {
            var name=id.ToLowerInvariant();
            var dir=Directory.CreateDirectory(Path.Combine(cache,name,version)).FullName;
            var source=child==null ? "https://api.nuget.org/v3/index.json" : "https://packages.example.test/v3/index.json";
            File.WriteAllText(Path.Combine(dir,".nupkg.metadata"),JsonSerializer.Serialize(new { source }));
            if (child==null) return; // The public dependency must never need a local archive.
            using var zip=ZipFile.Open(Path.Combine(dir,$"{name}.{version}.nupkg"),ZipArchiveMode.Create);
            using var stream=zip.CreateEntry(id+".nuspec").Open();
            new XElement("package",new XElement("metadata",new XElement("id",id),new XElement("version",version),
                new XElement("dependencies",new XElement("dependency",new XAttribute("id",child),
                    new XAttribute("version",$"[{childVersion}]"))))).Save(stream);
        }
        Package("Public.Leaf","1.0.0");
        Package("OrnekKent.Common","1.0.0","Public.Leaf");
        if (secondVersion!="1.0.0") Package("OrnekKent.Common",secondVersion,"Public.Leaf");
        foreach (var (name,version) in new[]{("Left","1.0.0"),("Right",secondVersion)})
        {
            Package("OrnekKent."+name,"1.0.0","OrnekKent.Common",version);
            var obj=Directory.CreateDirectory(Path.Combine(src,name,"obj")).FullName;
            var assets=new {
                packageFolders=new Dictionary<string,object>{{cache,new {}}},
                libraries=new Dictionary<string,object> {
                    {"OrnekKent."+name+"/1.0.0",new {type="package"}},
                    {"OrnekKent.Common/"+version,new {type="package"}},
                    {"Public.Leaf/1.0.0",new {type="package"}}
                }
            };
            File.WriteAllText(Path.Combine(obj,"project.assets.json"),JsonSerializer.Serialize(assets));
            File.WriteAllText(Path.Combine(src,name,name+".csproj"),
                $"""<Project><ItemGroup><PackageReference Include="OrnekKent.{name}" Version="1.0.0"/></ItemGroup></Project>""");
        }
        var solution=Path.Combine(src,"OrnekKent.slnx");
        File.WriteAllText(solution,"""<Solution><Project Path="Left/Left.csproj"/><Project Path="Right/Right.csproj"/></Solution>""");
        return solution;
    }

    [Theory]
    [InlineData("1.0.0",3)]
    [InlineData("2.0.0",4)]
    public void RestoredDependenciesAreVisitedOncePerPackageVersion(string secondVersion,int expected)
    {
        var packages=new LocalPackages(new SolutionGraph(CreateSolution(secondVersion)));
        Assert.Equal(expected,packages.Selected.Count);
        Assert.Equal("Public.Leaf",Assert.Single(packages.PublicIds));
    }

    [LocalFeedFact]
    public void DiamondExportsOneSharedArchiveAndKeepsItsNuGetOrgDependency()
    {
        var output=Path.Combine(root,"out");
        Assert.Equal(0,SolutionExport.Run([CreateSolution("1.0.0"),"-o",output]));
        var archives=Directory.GetFiles(Path.Combine(output,"_local"),"*.nupkg");
        Assert.Equal(3,archives.Length);
        var common=LocalPackage.Open(Assert.Single(archives,a=>a.EndsWith(".Common.1.0.0.nupkg")));
        Assert.Equal("Public.Leaf",Assert.Single(common.Children()).Id);
    }
}
