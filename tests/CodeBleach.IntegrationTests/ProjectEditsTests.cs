using CodeBleach.Pilot;
using System.Text;
using System.Xml.Linq;

public partial class PilotTests
{
    const string ProjectFixture="""
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <TargetFramework>net10.0</TargetFramework>
            <Company>Synthetic &amp; Co.</Company>
            <ServiceUrl>https://service.invalid</ServiceUrl>
          </PropertyGroup>
          <ItemGroup>
            <PackageReference Include="Example.Client" Version="1.0.0" />
          </ItemGroup>
        </Project>
        """;

    static byte[] XmlBytes(string text)=>Encoding.UTF8.GetBytes(text);

    static string ProjectCopy(string text)
    {
        var document=XDocument.Parse(text,LoadOptions.PreserveWhitespace);
        document.Descendants().Where(ProjectEdits.IsPrivateMetadata).Remove();
        return document.ToString(SaveOptions.DisableFormatting);
    }

    [Fact]
    public void RestoredProjectRetainsPrivateMetadataWithOriginalBomQuotesAndEntities()
    {
        var source="<?xml version='1.0' encoding='UTF-8'?>\r\n"+ProjectFixture.ReplaceLineEndings("\r\n")
            .Replace("Version=\"1.0.0\"","Version = '1.0.0'");
        var copy=ProjectCopy(source);
        Assert.DoesNotContain("Synthetic",copy);
        Assert.DoesNotContain("service.invalid",copy);
        var changed=copy.Replace("1.0.0","2.0.0-beta.1");
        Assert.True(ProjectEdits.CanRestore(XmlBytes("\uFEFF"+source),XmlBytes(copy)));
        var restored=ProjectEdits.Restore(XmlBytes("\uFEFF"+source),XmlBytes(copy),XmlBytes(changed),"Sample.csproj");
        Assert.Equal(XmlBytes("\uFEFF"+source.Replace("1.0.0","2.0.0-beta.1")),restored);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RestoredProjectAllowsNewLiteralPackageOnlyInUnconditionalGroup(bool newGroup)
    {
        var copy=ProjectCopy(ProjectFixture);
        const string added="""<PackageReference Include="Example.Web" Version="1.2.3" />""";
        var changed=newGroup ? copy.Replace("</Project>","<ItemGroup>"+added+"</ItemGroup></Project>") :
            copy.Replace("</ItemGroup>",added+"</ItemGroup>");
        var restored=ProjectEdits.Restore(XmlBytes(ProjectFixture),XmlBytes(copy),XmlBytes(changed),"Sample.csproj");
        var text=Encoding.UTF8.GetString(restored);
        Assert.Contains("Synthetic &amp; Co.",text);
        Assert.Contains("https://service.invalid",text);
        Assert.Contains(added,text);
        Assert.Equal(2,XDocument.Parse(text).Descendants("PackageReference").Count());
    }

    [Theory]
    [InlineData("1.0.0","$(Version)")]
    [InlineData("1.0.0","*")]
    [InlineData("1.0.0","&#x32;.0.0")]
    [InlineData("Example.Client","Example.Other")]
    [InlineData("net10.0","net11.0")]
    [InlineData("Sdk=","Other=")]
    [InlineData("<ItemGroup>","<ItemGroup Condition='true'>")]
    [InlineData("</ItemGroup>","<PackageReference Include='EXAMPLE.CLIENT' Version='1.0.0'/></ItemGroup>")]
    [InlineData("</ItemGroup>","<PackageReference Include='Other' Version='1.0.0' Condition='true'/></ItemGroup>")]
    [InlineData("</ItemGroup>","<PackageReference Include='A;B' Version='2.0.0'/></ItemGroup>")]
    [InlineData("</PropertyGroup>","<Company>Other</Company></PropertyGroup>")]
    [InlineData("</Project>","<Import Project='Build.props'/></Project>")]
    [InlineData("</Project>","<Target Name='Extra'/></Project>")]
    [InlineData("<Project ","<!DOCTYPE Project><Project ")]
    [InlineData("</Project>","")]
    public void ProjectRestorationRejectsChangesOutsideLiteralPackageEdits(string from,string to)
    {
        var copy=ProjectCopy(ProjectFixture);
        var changed=copy.Replace(from,to);
        Assert.NotEqual(copy,changed);
        var error=Assert.Throws<InvalidDataException>(()=>ProjectEdits.Restore(
            XmlBytes(ProjectFixture),XmlBytes(copy),XmlBytes(changed),"Sample.csproj"));
        Assert.Equal("UNSAFE_PROJECT_EDIT",error.Data["InventoryReason"]);
        Assert.DoesNotContain("Synthetic",error.Message);
        Assert.DoesNotContain("service.invalid",error.Message);
    }

    [Fact]
    public void ProjectWithOnlyEndpointMetadataCanAppendItsFirstPackageGroup()
    {
        const string source="<Project><PropertyGroup><ApiBaseURL>https://api.invalid</ApiBaseURL></PropertyGroup></Project>";
        var copy=ProjectCopy(source);
        Assert.DoesNotContain("api.invalid",copy);
        var returned=copy.Replace("</Project>","<ItemGroup><PackageReference Include='Widget' Version='1.0.0'/></ItemGroup></Project>");
        var restored=ProjectEdits.Restore(XmlBytes(source),XmlBytes(copy),XmlBytes(returned),"Sample.csproj");
        Assert.Contains("<ApiBaseURL>https://api.invalid</ApiBaseURL>",Encoding.UTF8.GetString(restored));
        Assert.Contains("Widget",Encoding.UTF8.GetString(restored));
    }

    [Fact]
    public void ConditionalPackageGroupsCannotReceiveVersionEdits()
    {
        var source=ProjectFixture.Replace("<ItemGroup>","<ItemGroup Condition='true'>");
        var copy=ProjectCopy(source);
        var changed=copy.Replace("1.0.0","1.1.0");
        Assert.Throws<InvalidDataException>(()=>ProjectEdits.Restore(
            XmlBytes(source),XmlBytes(copy),XmlBytes(changed),"Sample.csproj"));
    }

    [Fact]
    public void ScrubbedProjectEligibilityRequiresExactMetadataProjection()
    {
        var copy=ProjectCopy(ProjectFixture);
        Assert.False(ProjectEdits.CanRestore(XmlBytes(ProjectFixture),XmlBytes(copy.Replace("1.0.0","1.1.0"))));
        Assert.False(ProjectEdits.CanRestore(XmlBytes(ProjectFixture),XmlBytes("<Project/>")));
        Assert.False(ProjectEdits.CanRestore(XmlBytes(ProjectFixture),XmlBytes("<!DOCTYPE Project>"+copy)));
        Assert.False(ProjectEdits.CanRestore(XmlBytes(ProjectFixture),XmlBytes(ProjectFixture)));
    }
}
