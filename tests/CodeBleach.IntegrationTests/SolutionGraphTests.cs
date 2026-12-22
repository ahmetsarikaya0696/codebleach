using CodeBleach.Solutions;

public sealed class SolutionGraphTests : IDisposable
{
    readonly string root=Directory.CreateTempSubdirectory().FullName;
    public void Dispose()=>Directory.Delete(root,true);
    string Write(string path,string content)
    {
        var file=Path.Combine(root,path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file,content);
        return file;
    }

    [Fact]
    public void FollowsProjectsImportsLinkedFilesAndCentralVersions()
    {
        var solution=Write("Example.slnx","""<Solution><Folder Name="/src/"><Project Path="App\App.csproj"/></Folder></Solution>""");
        Write("App/App.csproj","""<Project><Import Project="../Shared.props"/><ItemGroup><ProjectReference Include="../Lib/Lib.csproj"/><Compile Include="../Link/File.cs"/></ItemGroup></Project>""");
        Write("Shared.props","<Project/>");
        Write("Directory.Packages.props","""<Project><ItemGroup><PackageVersion Include="Example.Common" Version="1.2.3"/></ItemGroup></Project>""");
        Write("Lib/Lib.csproj","""<Project><ItemGroup><PackageReference Include="Example.Common"/></ItemGroup></Project>""");
        Write("Lib/Widget.razor","example");
        Write("Link/File.cs","example");
        Write("Other/Other.csproj","<Project/>");
        Write("Other/secret.cs","private");
        var graph=new SolutionGraph(solution);
        var selected=graph.Read().Select(f=>f.Path).ToList();
        Assert.Equal(7,selected.Count);
        Assert.Contains("Link/File.cs",selected);
        Assert.Contains("Lib/Widget.razor",selected);
        Assert.DoesNotContain("Other/secret.cs",selected);
        Assert.Equal(("Example.Common","1.2.3"),Assert.Single(graph.References));
    }

    [Fact]
    public void RejectsExternalReferencesUnlessTheRootIncludesThem()
    {
        var solution=Write("sub/Demo.slnx","""<Solution><Project Path="../Lib/Lib.csproj"/></Solution>""");
        Write("Lib/Lib.csproj","<Project/>");
        Assert.Throws<InvalidDataException>(()=>new SolutionGraph(solution));
        Assert.Single(new SolutionGraph(solution,root).Projects);
    }
}
