using System.Text.Json;
using CodeBleach.Pilot;
using CodeBleach.Solutions;

public partial class PilotTests
{
    [Fact]
    public void FinalAuditRequiresConsistentScannerExitAndKnownCanonicalFiles()
    {
        var hashes=new Dictionary<string,string> { ["Web/Worker.cs"]="hash" };
        var path=Path.Combine(Source,"Web","Worker.cs");
        byte[] Report(string file,int line=4)=>JsonSerializer.SerializeToUtf8Bytes(
            new[]{ new { File=file,StartLine=line,RuleID="example" } });
        Dictionary<string,int> Read(int code,byte[] json)=>SolutionAudit.ReadReport(code,json,Source,hashes);
        var empty="[]"u8.ToArray();
        Assert.Empty(Read(0,empty));
        Assert.Equal(4,Read(73,Report(path))["Web/Worker.cs"]);
        Assert.Throws<InvalidDataException>(()=>Read(1,empty));
        Assert.Throws<InvalidDataException>(()=>Read(73,empty));
        Assert.Throws<InvalidDataException>(()=>Read(0,Report(path)));
        Assert.Throws<JsonException>(()=>Read(0,[]));
        Assert.Throws<InvalidDataException>(()=>Read(73,Report(path,0)));
        Assert.Throws<InvalidDataException>(()=>Read(73,Report(Path.Combine(Source,"Web","Unknown.cs"))));
        Assert.Throws<InvalidDataException>(()=>Read(73,Report(Path.Combine(Source,"Web","..","Web","Worker.cs"))));
        Assert.Throws<InvalidDataException>(()=>Read(73,Report(Path.Combine(root,"Web","Worker.cs"))));
        Assert.Throws<InvalidDataException>(()=>Read(73,Report("Web/Worker.cs")));
    }

    [Fact]
    public void FinalAuditRejectsTamperingEvenWhenFileCountIsUnchanged()
    {
        var dir=Directory.CreateDirectory(Path.Combine(Source,"Web","Pages")).FullName;
        var path=Path.Combine(dir,"Index.cshtml");
        var hashes=new Dictionary<string,string> { ["Web/Pages/Index.cshtml"]=Ledger.Hash("safe"u8.ToArray()) };
        void Check()=>SolutionAudit.VerifyFiles(Source,hashes,default);
        File.WriteAllText(path,"safe");
        Check();
        File.WriteAllText(path,"changed");
        Assert.Equal("STAGED_CONTENT_CHANGED",Assert.Throws<InvalidDataException>(Check).Data["InventoryReason"]);
        File.Move(path,Path.Combine(dir,"Unexpected.cshtml"));
        Assert.Equal("STAGED_UNEXPECTED_FILE",Assert.Throws<InvalidDataException>(Check).Data["InventoryReason"]);
        File.Delete(Path.Combine(dir,"Unexpected.cshtml"));
        Assert.Equal("STAGED_MISSING_FILE",Assert.Throws<InvalidDataException>(Check).Data["InventoryReason"]);
    }
}
