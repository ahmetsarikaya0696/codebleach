using CodeBleach.Solutions;

public sealed class SolutionGraphRegressionTests : IDisposable
{
    readonly string root=Directory.CreateTempSubdirectory().FullName;
    public void Dispose()=>Directory.Delete(root,true);

    string Write(string relative,string content)
    {
        var path=Path.Combine(root,relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path,content);
        return path;
    }

    [Fact]
    public void ResolvesDirectoryPropertiesAtTheCorrectImportAndItemLocations()
    {
        var entry=Write("src/Demo.slnx","""<Solution><Project Path="App\App.csproj"/></Solution>""");
        Write("src/App/App.csproj","""
            <Project>
              <Import Project="$(SolutionDir)..\build/Links.props" />
              <ItemGroup>
                <Compile Include="$(LinkedSources)Extra.cs" Link="Extra.cs" />
                <ProjectReference Include="$(solutiondir)Lib\Lib.csproj" />
              </ItemGroup>
            </Project>
            """);
        Write("build/Links.props","""
            <Project>
              <PropertyGroup>
                <LinkedSources>$(MSBuildThisFileDirectory)..\shared/</LinkedSources>
              </PropertyGroup>
              <Import Project="$(MSBuildThisFileDirectory)sub\Nested.props" />
            </Project>
            """);
        Write("build/sub/Nested.props","""
            <Project>
              <Import Project="$(LinkedSources)Extras.props" />
              <ItemGroup>
                <AdditionalFiles Include="$(MSBuildThisFileDirectory)Rules.txt" />
                <Content Include="$(ProjectDir)..\content/Notes.txt" />
                <None Include="$(MSBuildProjectDirectory)/../content/Config.json" />
              </ItemGroup>
            </Project>
            """);
        Write("src/Lib/Lib.csproj","<Project/>");
        Write("shared/Extra.cs","class Extra {}");
        Write("shared/Extras.props","<Project/>");
        Write("shared/Unused.cs","unreferenced");
        Write("build/sub/Rules.txt","rules");
        Write("src/content/Notes.txt","notes");
        Write("src/content/Config.json","{}");

        var graph=new SolutionGraph(entry,root);
        var paths=graph.Read().Select(item=>item.Path).ToHashSet();
        Assert.Contains("src/Lib/Lib.csproj",graph.Projects);
        Assert.Contains("shared/Extra.cs",paths);
        Assert.Contains("shared/Extras.props",paths);
        Assert.Contains("build/sub/Rules.txt",paths);
        Assert.Contains("src/content/Notes.txt",paths);
        Assert.Contains("src/content/Config.json",paths);
        Assert.DoesNotContain("shared/Unused.cs",paths);
    }

    [Fact]
    public void SolutionDirectoryDoesNotPermitTraversalOutsideTheSelectedRoot()
    {
        var entry=Write("src/Demo.slnx","""<Solution><Project Path="App/App.csproj"/></Solution>""");
        Write("src/App/App.csproj","""
            <Project><ItemGroup><Compile Include="$(SolutionDir)..\linked.cs"/></ItemGroup></Project>
            """);
        Write("linked.cs","class Linked {}");

        Assert.Throws<InvalidDataException>(()=>new SolutionGraph(entry));
        Assert.Contains("linked.cs",new SolutionGraph(entry,root).Read().Select(item=>item.Path));
    }
}
