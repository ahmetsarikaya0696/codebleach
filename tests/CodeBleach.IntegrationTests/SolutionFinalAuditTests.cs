using CodeBleach.Pilot;
using CodeBleach.Solutions;

public partial class PilotTests
{
    [Fact]
    public void NestedLedgerPathsResolveToTheNativeEnumeratedFile()
    {
        const string relative="Web/Pages/İçerik/Index.cshtml";
        Inventory.Stage(Source,State,Output,[new Item(relative,"text","<p>Test</p>")],stage=>
        {
            var file=Assert.Single(Directory.GetFiles(stage,"*",SearchOption.AllDirectories));
            Assert.Equal(file,Inventory.Resolve(stage,relative));
            Assert.Equal(relative,Path.GetRelativePath(stage,file).Replace(Path.DirectorySeparatorChar,'/'));
            Assert.Throws<InvalidDataException>(()=>Inventory.Resolve(stage,"Web/../File.cs"));
            Assert.Throws<InvalidDataException>(()=>Inventory.Resolve(stage,@"Web\Pages\File.cs"));
        },default);
    }

    [LocalFeedFact]
    public void NestedReviewWithMixedSolutionSeparatorsSurvivesTheFinalAudit()
    {
        string entry=Path.Combine(Source,"Acme.slnx");
        File.WriteAllText(entry,"""<Solution><Project Path="apps\Acme.Web/Acme.Web.csproj"/></Solution>""");
        var web=Directory.CreateDirectory(Path.Combine(Source,"apps","Acme.Web")).FullName;
        File.WriteAllText(Path.Combine(web,"Acme.Web.csproj"),"<Project/>");
        var pages=Directory.CreateDirectory(Path.Combine(web,"Pages","İçerik")).FullName;
        File.WriteAllText(Path.Combine(pages,"Index.cshtml"),"<p>Test</p>");
        File.WriteAllText(Path.Combine(pages,"Private.cshtml"),"<p>internal.test</p>");
        File.WriteAllBytes(Path.Combine(pages,"image.png"),[0,1,2]);
        Assert.Equal(0,SolutionExport.Run([entry,"--skip-local-nuget","--auto-exclude","--redact-source",
            "--stub-blocked","-o",Output]));
        string Read(string name)=>File.ReadAllText(Assert.Single(Directory.GetFiles(Output,name,SearchOption.AllDirectories)));
        Assert.Equal("<p>Test</p>",Read("Index.cshtml"));
        Assert.Contains("CodeBleach omitted",Read("Private.cshtml"));
        Assert.Empty(Directory.GetFiles(Output,"*.png",SearchOption.AllDirectories));
        Assert.Single(new SolutionGraph(Assert.Single(Directory.GetFiles(Output,"*.slnx")),Output,true).Projects);
        Assert.Empty(Directory.GetDirectories(root,".cb-*"));
    }
}
