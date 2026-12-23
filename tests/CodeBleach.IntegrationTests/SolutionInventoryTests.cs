using CodeBleach.Solutions;

public partial class PilotTests
{
    [Fact]
    public void InventoryExplainsControlCharactersAndProtectsRequiredFiles()
    {
        var slnx=Path.Combine(Source,"OrnekKent.slnx");
        File.WriteAllText(slnx,"""<Solution><Project Path="Web.csproj"/></Solution>""");
        File.WriteAllText(Path.Combine(Source,"Web.csproj"),"<Project/>");
        Directory.CreateDirectory(Path.Combine(Source,"vendor"));
        File.WriteAllText(Path.Combine(Source,"vendor","demo.js"),"secret\0value");
        var graph=new SolutionGraph(slnx,skipLocalNuget:true);
        var ex=Assert.Throws<InvalidDataException>(()=>graph.Read());
        Assert.Equal("CONTROL_CHARACTER",ex.Data["InventoryReason"]);
        Assert.Equal("vendor/demo.js",ex.Data["InventoryPath"]);
        Assert.DoesNotContain("secret",ex.ToString());
        Assert.Throws<InvalidDataException>(()=>graph.Read(exclude:["Web.csproj"]));
        Assert.Throws<InvalidDataException>(()=>graph.Read(exclude:["../other"]));
        Assert.Equal(2,graph.Read(exclude:["vendor"]).Count);
        Assert.Equal(2,graph.Read(exclude:[@"vendor\demo.js"]).Count);
        Assert.Equal(2,SolutionExport.Run([slnx,"--exclude","vendor"]));
    }

    [Fact]
    public void InventoryReportsIndependentProblemsWithoutReturningAPartialTree()
    {
        var slnx=Path.Combine(Source,"Demo.slnx");
        File.WriteAllText(slnx,"""<Solution><Project Path="Web.csproj"/></Solution>""");
        File.WriteAllText(Path.Combine(Source,"Web.csproj"),"<Project/>");
        File.WriteAllText(Path.Combine(Source,"bad.js"),"private\0text");
        File.WriteAllBytes(Path.Combine(Source,"broken.ps1"),[0xff]);
        File.WriteAllText(Path.Combine(Source,"font.ttf"),"font");
        var errors=new List<string>();
        var graph=new SolutionGraph(slnx,skipLocalNuget:true);
        Assert.Throws<InvalidDataException>(()=>graph.Read(report:(code,path)=>errors.Add(code)));
        Assert.Equal(new[]{"CONTROL_CHARACTER","INVALID_UTF8","UNSUPPORTED_TYPE"},errors);
    }
}
