using CodeBleach.Pilot;

public partial class PilotTests
{
    [Theory]
    [InlineData("App.cs","using System.Net.Http.Json;")]
    [InlineData("App.cs","global using IO = System.IO;")]
    [InlineData("App.razor","@using System.IO")]
    [InlineData("_ViewImports.cshtml","@using System.Net")]
    [InlineData("Service.csproj","""<FrameworkReference Include="Microsoft.AspNetCore.App" />""")]
    [InlineData("Directory.Packages.props","""<PackageVersion Include="System.IO.Pipelines" Version="10.0.0" />""")]
    public void FrameworkDeclarationsAreNotNetworkAddresses(string path,string source)
    {
        Assert.DoesNotContain(Scanner.Scan(new(path,"text",source),1,[]),f=>f.Rule=="endpoint");
    }

    [Theory]
    [InlineData("App.cs","using System.Net.Http; // example.net")]
    [InlineData("App.cs","string url = \"System.IO\";")]
    [InlineData("App.razor","@using System.Net\n<a href='https://system.net'>Link</a>")]
    [InlineData("App.csproj","""<FrameworkReference Include="Microsoft.AspNetCore.App" Source="server.app"/>""")]
    [InlineData("App.props","""<PackageReference Include="System.IO.Pipelines" /><Host>System.IO</Host>""")]
    public void FrameworkExceptionsCannotHideOtherEndpoints(string path,string source)
    {
        Assert.Contains(Scanner.Scan(new(path,"text",source),1,[]),f=>f.Rule=="endpoint");
    }
}
