using CodeBleach.Pilot;
using CodeBleach.Solutions;
using static CodeBleach.Pilot.ProcessRunner;
using System.Text.Json;
using System.Text;

public partial class PilotTests
{
    Ledger SnapshotFixture(bool large=false,bool git=false)
    {
        if (git)
        {
            Git(Source,"init","-q");
            Git(Source,"config","core.autocrlf","false");
            File.WriteAllText(Path.Combine(Source,".gitignore"),"Ignored.cs\n");
            CommitPilot();
        }
        File.WriteAllText(Path.Combine(Source,"Ignored.cs"),"class Ignored {}\n");
        File.WriteAllText(Path.Combine(Source,"OrnekKent.cs"),"""
            class OrnekKent {
                string password = "PrivateExample";
                public int Value => 1;
                public int Local => 2;
            }
            """+"\n");
        File.WriteAllText(Path.Combine(Source,"Locked.cs"),"var token = \"one\" + \"two\";");
        File.WriteAllText(Path.Combine(Source,"Asset.xyz"),"local asset");
        if (large)
        {
            var references=new List<string>();
            for (int i=0;i<13;i++)
            {
                var project=Directory.CreateDirectory(Path.Combine(Source,"Project"+i));
                File.WriteAllText(Path.Combine(project.FullName,"Project"+i+".csproj"),"<Project/>");
                references.Add($"<Project Path=\"Project{i}/Project{i}.csproj\"/>");
                for(int j=0;j<111;j++)
                    File.WriteAllText(Path.Combine(project.FullName,"File"+j+".cs"),i*111+j<163 ?
                        "var token = \"one\" + \"two\";" : "class Worker"+j+" {}\n");
                for(int j=0;j<115;j++) File.WriteAllText(Path.Combine(project.FullName,"Asset"+j+".xyz"),"excluded");
            }
            File.WriteAllText(Path.Combine(Source,"Large.slnx"),"<Solution>"+string.Concat(references)+"</Solution>");
            // Exercise the real graph and automatic exclusion path before capture.
            int excluded=0;
            var graph=new SolutionGraph(Path.Combine(Source,"Large.slnx"),Source,true);
            Assert.Equal(13,graph.Projects.Count);
            var inventory=graph.Read(skipped:(_,_)=>excluded++);
            Assert.Equal(1495,excluded);
            Assert.True(inventory.Count>=1450);
        }
        if(git) CommitPilot();
        var files=Inventory.Read(Source).Where(f=>f.Decision=="text").ToList();
        var originals=new Dictionary<string,string>();
        for(int i=0;i<files.Count;i++)
        {
            var file=files[i];
            var sanitized=SourceRedaction.Apply(file,default,true);
            if(sanitized==file.Text) continue;
            originals.Add(file.Path,Ledger.Hash(file.Bytes));
            files[i]=file with { Text=sanitized };
        }
        var (book,masked)=Mask.Prepare(Source,git ? CleanHead(Source) : "snapshot",Policy,files,stubBlocked:(_,_)=>{});
        Inventory.Stage(Source,State,Output,masked,_=>{},default);
        File.WriteAllText(Path.Combine(Output,"NuGet.Config"),"generated");
        var generated=new Dictionary<string,string>{{"NuGet.Config",Ledger.Hash(File.ReadAllBytes(Path.Combine(Output,"NuGet.Config")))}};
        if(git)
        {
            var error=Assert.Throws<InvalidDataException>(()=>SolutionProof.Capture(book,Policy,Output,State,originals,generated,default));
            Assert.Equal("PROTECTED_SOURCE_NOT_TRACKED",error.Data["InventoryReason"]);
            Assert.Equal("Ignored.cs",error.Data["InventoryPath"]);
        }
        SolutionProof.WriteSessionMarker(Output,generated);
        var snapshot=SolutionProof.Capture(book,Policy,Output,State,originals,generated,default,true);
        return JsonSerializer.Deserialize<Ledger>(JsonSerializer.SerializeToUtf8Bytes(snapshot))!;
    }

    [Fact]
    public void SnapshotAcceptsIgnoredFilesThatPreventProtectedGitExport()
    {
        var book=SnapshotFixture(git:true);
        Assert.Contains("Ignored.cs",book.Snapshot!.Originals.Keys);
    }

    [Fact]
    public void LargeSnapshotRoundTripPreservesSourceAndConcurrentEdits()
    {
        var book=SnapshotFixture(large:true);
        Assert.False(Directory.Exists(Path.Combine(Source,".git")));
        Assert.True(book.Files.Length>=1450);
        Assert.Equal(164,book.Files.Count(f=>f.Synthetic));
        Assert.Single(book.Snapshot!.Redacted);
        var path=Path.Combine(Output,book.Map["OrnekKent"]+".cs");
        var exported=File.ReadAllText(path);
        Assert.DoesNotContain("PrivateExample",exported);
        // Simulate USB round trip through an entirely separate directory.
        var usb=Path.Combine(root,"usb");
        Directory.Move(Output,usb);
        var usbFile=Path.Combine(usb,Path.GetFileName(path));
        File.WriteAllText(usbFile,exported.Replace("Value => 1","Value => 9"));
        File.WriteAllText(Path.Combine(usb,"New.cs"),"class New {}");
        Directory.Move(usb,Output);
        var current=Path.Combine(Source,"OrnekKent.cs");
        File.WriteAllText(current,File.ReadAllText(current).Replace("Local => 2","Local => 7"));
        var plan=Import.Plan(book,Policy,Output,State,default);
        Assert.Equal(2,plan.Count);
        var review=Path.Combine(root,"review");
        LocalSnapshot.Apply(Source,review,plan,default);
        var restored=File.ReadAllText(Path.Combine(review,"OrnekKent.cs"));
        Assert.Contains("PrivateExample",restored);
        Assert.Contains("Value => 9",restored);
        Assert.Contains("Local => 7",restored);
        Assert.Contains("Value => 1",File.ReadAllText(current));
        Assert.Equal("local asset",File.ReadAllText(Path.Combine(review,"Asset.xyz")));
        Assert.Equal(File.ReadAllBytes(Path.Combine(Source,"Locked.cs")),File.ReadAllBytes(Path.Combine(review,"Locked.cs")));
        Assert.True(File.Exists(Path.Combine(review,"New.cs")));
        File.WriteAllText(path,exported.Replace("password = \"\"","password = null"));
        Assert.Throws<InvalidDataException>(()=>Import.Plan(book,Policy,Output,State,default));
    }

    [Fact]
    public void SnapshotConflictsOnSameLineAndRejectsStaleApply()
    {
        var book=SnapshotFixture();
        var remote=Path.Combine(Output,book.Map["OrnekKent"]+".cs");
        File.WriteAllText(remote,File.ReadAllText(remote).Replace("Value => 1","Value => 9"));
        var plan=Import.Plan(book,Policy,Output,State,default);
        var source=Path.Combine(Source,"OrnekKent.cs");
        File.WriteAllText(source,File.ReadAllText(source).Replace("Value => 1","Value => 8"));
        Assert.Throws<InvalidDataException>(()=>Import.Plan(book,Policy,Output,State,default));
        var review=Path.Combine(root,"review");
        Assert.Throws<InvalidDataException>(()=>LocalSnapshot.Apply(Source,review,plan,default));
        Assert.False(Directory.Exists(review));
    }

    [Fact]
    public void SnapshotRoslynRedactsLiteralEndpointsButRetainsRuntimeCode()
    {
        var file=new Item("Worker.cs","text","""
            class Worker {
                string endpoint = "secret.test";
                System.Threading.CancellationToken token = default;
                string Method() => "safe";
            }
            """);
        var sanitized=SourceRedaction.Apply(file,default,true);
        Assert.DoesNotContain("secret.test",sanitized);
        Assert.Contains("CancellationToken token = default",sanitized);
        Assert.Contains("Method() => \"safe\"",sanitized);
        Assert.DoesNotContain(Scanner.Scan(new("A.cs","text","class A { System.IO.Stream? value; }"),0,[]),
            f=>f.Rule=="endpoint");
        Assert.Contains(Scanner.Scan(new("A.cs","text","class A { string value = \"System.IO\"; }"),0,[]),
            f=>f.Rule=="endpoint");
    }

    [Fact]
    public void SnapshotPreservesMappedHostsOnOtherLines()
    {
        File.WriteAllText(Path.Combine(Source,"Worker.cs"),"class Worker {\n string uri = \"https://ornekkent.test/api\";\n int Value => 1;\n}");
        var (book,files)=Mask.Prepare(Source,"snapshot",Policy,Inventory.Read(Source));
        Inventory.Stage(Source,State,Output,files,_=>{},default);
        File.WriteAllText(Path.Combine(Output,"NuGet.Config"),"generated");
        var generated=new Dictionary<string,string> { ["NuGet.Config"]=Ledger.Hash(File.ReadAllBytes(Path.Combine(Output,"NuGet.Config"))) };
        SolutionProof.WriteSessionMarker(Output,generated);
        var snapshot=SolutionProof.Capture(book,Policy,Output,State,new Dictionary<string,string>(),generated,default,true);
        var path=Path.Combine(Output,"Worker.cs");
        File.WriteAllText(path,File.ReadAllText(path).Replace("Value => 1","Value => 9"));
        var change=Assert.Single(Import.Plan(snapshot,Policy,Output,State,default));
        Assert.Contains("https://ornekkent.test/api",Encoding.UTF8.GetString(change.Content!));
    }

    [Fact]
    public void SnapshotMergePreservesLineEndingsAndRejectsOverlappingEdits()
    {
        byte[] B(string text)=>Encoding.UTF8.GetBytes(text);
        Assert.Equal(B("A\r\nb\r\nC\r\n"),SnapshotMerge.Merge(B("A\r\nb\r\nc\r\n"),B("a\r\nb\r\nc\r\n"),B("a\r\nb\r\nC\r\n"),"test"));
        Assert.Throws<InvalidDataException>(()=>SnapshotMerge.Merge(B("x\n"),B("a\n"),B("y\n"),"test"));
    }
}
