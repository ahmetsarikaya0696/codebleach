using CodeBleach.Solutions;

public partial class PilotTests
{
    [LocalFeedFact]
    public void AutomaticExclusionsPreserveApplicationCodeAndTemplates()
    {
        var slnx=Path.Combine(Source,"OrnekKent.slnx");
        File.WriteAllText(slnx,"""<Solution><Project Path="Web.csproj"/></Solution>""");
        File.WriteAllText(Path.Combine(Source,"Web.csproj"),"<Project/>");
        var samples=new Dictionary<string,string>
        {
            ["wwwroot/fonts/OpenSans.ttf"]="FONT",
            ["wwwroot/assets/plugins/editor/script.js"]="VENDOR_ASSET",
            ["wwwroot/js/ckeditor.bundle.js"]="COMPILED_ASSET",
            ["wwwroot/css/site.MIN.CSS"]="COMPILED_ASSET",
            ["testSertifika/setupCert.ps1"]="CERTIFICATE",
            ["secure.PFX"]="CERTIFICATE",
            ["requests.http"]="HTTP_REQUEST",
            ["Logs/2026/trace.TXT"]="APPLICATION_LOG",
            ["log/trace.json"]="APPLICATION_LOG",
            ["worker_Log.txt"]="APPLICATION_LOG",
            ["output.log"]="APPLICATION_LOG",
            ["unknown.xyz"]="OTHER_NON_SOURCE"
        };
        foreach (var path in samples.Keys)
        {
            var file=Path.Combine(Source,path);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllBytes(file,[0xff,0]);
        }
        File.WriteAllText(Path.Combine(Source,"Logs/LogService.cs"),"class LogService {}");
        File.WriteAllText(Path.Combine(Source,"Report.hbs"),"OrnekKent {{name}}");
        File.WriteAllText(Path.Combine(Source,"wwwroot/js/site.js"),"const title='OrnekKent';");
        File.WriteAllText(Path.Combine(Source,"NLog.config"),"<nlog connectionString='Server=example'/>");
        File.WriteAllText(Path.Combine(Source,"efpt.config.json"),"""{"ConnectionString":"Server=example"}""");
        var actual=new Dictionary<string,string>();
        var graph=new SolutionGraph(slnx,skipLocalNuget:true);
        graph.Read(skipped:(reason,path)=>actual.Add(path,reason));
        Assert.Equal(samples.Count,actual.Count);
        foreach (var pair in samples) Assert.Equal(pair.Value,actual[pair.Key]);
        Assert.Equal(2,SolutionExport.Run([slnx,"--auto-exclude"]));
        Assert.Equal(1,SolutionExport.Run([slnx,"--auto-exclude","--skip-local-nuget","--state",State]));
        Assert.Equal(0,SolutionExport.Run([slnx,"--auto-exclude","--skip-local-nuget","-o",Output]));
        Assert.Equal("<nlog />",File.ReadAllText(Path.Combine(Output,"NLog.config")));
        Assert.Equal("{}",File.ReadAllText(Path.Combine(Output,"efpt.config.json")));
        Assert.All(samples.Keys,path=>Assert.False(File.Exists(Path.Combine(Output,path))));
        Assert.Equal("class LogService {}",File.ReadAllText(Path.Combine(Output,"Logs/LogService.cs")));
        Assert.Contains("{{name}}",File.ReadAllText(Path.Combine(Output,"Report.hbs")));
        Assert.Contains("CbAlias",File.ReadAllText(Path.Combine(Output,"wwwroot/js/site.js")));
        File.WriteAllText(Path.Combine(Source,"wwwroot/js/site.js"),"Password=example");
        Assert.Equal(1,SolutionExport.Run([slnx,"--skip-local-nuget","--auto-exclude","-o",Path.Combine(root,"bad")]));
    }
}
