using CodeBleach.Pilot;
using CodeBleach.Solutions;

public partial class PilotTests
{
    [LocalFeedFact]
    public void ReturnedSecretsRejectBothPreviewAndApprovalWithoutExposingValues()
    {
        var book=SnapshotFixture();
        var addition=Path.Combine(Output,"New.cs");
        var review=Path.Combine(root,"review");
        File.WriteAllText(addition,"class New {}");
        Assert.Equal(0,Import.Review(book,Policy,State,Output,["--dry-run"],default));
        var digest=Import.ApprovalDigest(book,book.Commit,Import.Plan(book,Policy,Output,State,default));
        File.WriteAllText(addition,$"var injected = \"{LeakCanary}\"; // gitleaks:allow");
        foreach (var options in new string[][] { ["--dry-run"],["--approve",digest,review] })
        {
            var error=Assert.Throws<InvalidDataException>(()=>Import.Review(book,Policy,State,Output,options,default));
            Assert.Equal("IMPORT_GITLEAKS",error.Data["InventoryReason"]);
            Assert.Equal("New.cs",error.Data["InventoryPath"]);
            Assert.DoesNotContain(LeakCanary,error.Message);
            Assert.Empty(Directory.GetDirectories(State,".cb-audit-*"));
            Assert.False(Directory.Exists(review));
            Assert.False(File.Exists(Path.Combine(Source,"New.cs")));
        }
        File.WriteAllText(addition,"class New {}");
        Assert.Equal(0,Import.Review(book,Policy,State,Output,["--approve",digest,review],default));
        Assert.Equal("class New {}",File.ReadAllText(Path.Combine(review,"New.cs")));
    }

    [Fact]
    public void UntrustedTreeCannotSupplyAnExecutableForTheAudit()
    {
        Directory.CreateDirectory(Output);
        var path=Path.Combine(Output,"gitleaks.exe");
        File.WriteAllText(path,"fixture");
        Assert.Null(SolutionAudit.ResolveScanner(path,Source,Output));
        Assert.Null(SolutionAudit.ResolveScanner(Path.Combine(Source,"..",Path.GetFileName(Output),"gitleaks.exe"),Source,Output));
    }
}
