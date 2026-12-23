using System.Diagnostics;
using CodeBleach.Pilot;
using static CodeBleach.Pilot.ProcessRunner;

public sealed class WindowsPilotFactAttribute : FactAttribute
{
    public WindowsPilotFactAttribute()
    {
        if (!OperatingSystem.IsWindows() || !File.Exists(Environment.GetEnvironmentVariable("CODEBLEACH_GITLEAKS"))
            || !File.Exists(Environment.GetEnvironmentVariable("CODEBLEACH_TOOL")))
            Skip = "Requires Windows, CODEBLEACH_TOOL and CODEBLEACH_GITLEAKS.";
    }
}

public partial class PilotTests
{
    [WindowsPilotFact]
    public async Task InstalledToolCompletesLocalWindowsPilot()
    {
        async Task<string> Cli(int expected, params string[] args)
        {
            var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("CODEBLEACH_TOOL")!)
            {
                UseShellExecute=false, WorkingDirectory=root, RedirectStandardOutput=true
            };
            foreach (var arg in args) start.ArgumentList.Add(arg);
            using var process=Process.Start(start)!;
            var output=process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync();
            Assert.Equal(expected,process.ExitCode);
            return await output;
        }

        var tests=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../.."));
        foreach (var relative in File.ReadAllLines(Path.Combine(tests,"pilot-files.txt")))
        {
            var path=Path.Combine(Source,relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.Copy(Path.Combine(tests,"pilot",relative),path);
        }
        Git(Source,"init","-q");
        Git(Source,"config","core.autocrlf","false");
        CommitPilot();
        var head=CleanHead(Source);
        var rules=Path.Combine(root,"rules.json");
        File.WriteAllText(rules,"""{"Names":["OrnekKent","ÖrnekKent","OK"],"Targets":{"ornekkent.test":"node.invalid"}}""");
        await Cli(2,"import");
        await Cli(1,"scan",Source,rules);
        await Cli(0,"export",Source,rules,State,Output,"--reviewed");
        await Cli(0,"audit",Source,rules,State,Output);
        await Cli(0,"roundtrip",Source,rules,State,Output);
        var record=Ledger.FileName(State,Output);
        var backup=File.ReadAllBytes(record);
        File.WriteAllBytes(record,[1,2,3]);
        await Cli(1,"audit",Source,rules,State,Output);
        await Cli(1,"import",Source,rules,State,Output,"--dry-run");
        File.WriteAllBytes(record,backup);
        await Cli(0,"audit",Source,rules,State,Output);
        var second=Path.Combine(root,"second");
        await Cli(0,"export",Source,rules,State,second,"--reviewed");
        Assert.Equal(Inventory.Read(Output).ToArray(),Inventory.Read(second).ToArray());

        File.WriteAllText(Path.Combine(Output,"Added.cs"),"public class Added {}");
        File.WriteAllText(Path.Combine(Output,"Added.razor"),"<p>Added</p>");
        var smoke=Path.Combine(Output,"Checks","Smoke.cs");
        File.WriteAllText(smoke,File.ReadAllText(smoke).Replace("Total(2)","Total(1 + 1)"));
        await Cli(1,"audit",Source,rules,State,Output);
        var preview=await Cli(0,"import",Source,rules,State,Output,"--dry-run");
        var digest=preview.Trim().Split('\n').Last().Trim();
        var review=Path.Combine(root,"review");
        await Cli(1,"import",Source,rules,State,Output,"--approve","stale",review);
        Assert.False(Directory.Exists(review));
        await Cli(0,"import",Source,rules,State,Output,"--approve",digest,review);
        Assert.True(File.Exists(Path.Combine(review,"Added.cs")));
        Assert.True(File.Exists(Path.Combine(review,"Added.razor")));
        Assert.Contains("OrnekKent.Summary.Total(1 + 1)",File.ReadAllText(Path.Combine(review,"Checks","Smoke.cs")));
        Assert.Equal(head,CleanHead(Source));
        Assert.False(File.Exists(Path.Combine(Source,"Added.cs")));

        // Exercise the installed SLNX path with the real Windows user vault.
        var src=Directory.CreateDirectory(Path.Combine(root,"solution")).FullName;
        Git(src,"init","-q");
        Git(src,"config","core.autocrlf","false");
        var slnx=Path.Combine(src,"OrnekKent.slnx");
        File.WriteAllText(slnx,"""<Solution><Project Path="Web.csproj"/></Solution>""");
        File.WriteAllText(Path.Combine(src,"Web.csproj"),"<Project/>");
        File.WriteAllText(Path.Combine(src,"OrnekKent.cs"),"class OrnekKent {}");
        Git(src,"add",".");
        Git(src,"-c","user.name=Pilot","-c","user.email=test@example.test","-c","commit.gpgsign=false","commit","-qm","base");
        var target=Path.Combine(root,"solution-copy");
        await Cli(0,slnx,"--state",State,"-o",target);
        var edited=Directory.GetFiles(target,"*.cs").Single();
        File.AppendAllText(edited," // update");
        var preview2=await Cli(0,"solution-import",src,State,target,"--dry-run");
        var branchPath=Path.Combine(root,"solution-review");
        await Cli(0,"solution-import",src,State,target,"--approve",preview2.Trim().Split('\n').Last().Trim(),branchPath);
        Assert.Equal("class OrnekKent {} // update",File.ReadAllText(Path.Combine(branchPath,"OrnekKent.cs")));
        Assert.Equal("class OrnekKent {}",File.ReadAllText(Path.Combine(src,"OrnekKent.cs")));

        File.WriteAllText(Path.Combine(src,"Filtered.cs"),"class A { string password = \"PrivateExample\"; }");
        File.WriteAllText(Path.Combine(src,"Blocked.cs"),"var token = \"one\" + \"two\";");
        File.WriteAllText(Path.Combine(src,"Asset.xyz"),"original");
        Git(src,"add",".");
        Git(src,"-c","user.name=Pilot","-c","user.email=test@example.test","commit","-qm","partial");
        var partialTarget=Path.Combine(root,"partial-copy");
        await Cli(0,"solution",slnx,"--state",State,"--skip-local-nuget","--auto-exclude",
            "--redact-source","--stub-blocked","-o",partialTarget);
        var locks=await Cli(0,"solution-import",src,State,partialTarget,"--list-locked");
        Assert.Contains("Filtered.cs",locks);
        Assert.Contains("Blocked.cs",locks);
        Assert.False(File.Exists(Path.Combine(partialTarget,"Asset.xyz")));
        File.AppendAllText(Directory.GetFiles(partialTarget,"CbAlias*.cs").Single()," // edit");
        var dry=await Cli(0,"solution-import",src,State,partialTarget,"--dry-run");
        var restored=Path.Combine(root,"partial-review");
        await Cli(0,"solution-import",src,State,partialTarget,"--approve",dry.Trim().Split('\n').Last().Trim(),restored);
        foreach (var name in new[]{"Filtered.cs","Blocked.cs","Asset.xyz"})
            Assert.Equal(File.ReadAllBytes(Path.Combine(src,name)),File.ReadAllBytes(Path.Combine(restored,name)));
        Assert.Equal("class OrnekKent {} // edit",File.ReadAllText(Path.Combine(restored,"OrnekKent.cs")));
        File.Delete(Path.Combine(partialTarget,"Blocked.cs"));
        await Cli(1,"solution-import",src,State,partialTarget,"--dry-run");

        var snapshotSrc=Directory.CreateDirectory(Path.Combine(root,"snapshot-src")).FullName;
        var snapshotSln=Path.Combine(snapshotSrc,"Acme.slnx");
        File.WriteAllText(snapshotSln,"""<Solution><Project Path="Web.csproj"/></Solution>""");
        File.WriteAllText(Path.Combine(snapshotSrc,"Web.csproj"),"<Project/>");
        var snapshotOriginal=Path.Combine(snapshotSrc,"Worker.cs");
        File.WriteAllText(snapshotOriginal,"class Worker {\n string password = \"PrivateExample\";\n int Value => 1;\n}");
        var snapshotCopy=Path.Combine(root,"snapshot-copy");
        var snapshotReview=Path.Combine(root,"snapshot-review");
        await Cli(0,"solution",snapshotSln,"--snapshot","--state",State,"--skip-local-nuget","--auto-exclude",
            "--redact-source","--stub-blocked","-o",snapshotCopy);
        var snapshotFile=Path.Combine(snapshotCopy,"Worker.cs");
        File.WriteAllText(snapshotFile,File.ReadAllText(snapshotFile).Replace("Value => 1","Value => 9"));
        var snapshotDry=await Cli(0,"solution-import",snapshotSrc,State,snapshotCopy,"--dry-run");
        await Cli(0,"solution-import",snapshotSrc,State,snapshotCopy,"--approve",snapshotDry.Trim().Split('\n').Last().Trim(),snapshotReview);
        Assert.Contains("PrivateExample",File.ReadAllText(Path.Combine(snapshotReview,"Worker.cs")));
        Assert.Contains("Value => 9",File.ReadAllText(Path.Combine(snapshotReview,"Worker.cs")));
        Assert.Contains("Value => 1",File.ReadAllText(snapshotOriginal));
    }
}
