using CodeBleach.Pilot;
public partial class PilotTests
{
    [Fact]
    public void AuditReadsActualTreeAndRejectsDrift()
    {
        var (ledger,files) = Mask.Prepare(Source,"base",Policy,[new("A.cs","text","// https://ornekkent.test/v1")]);
        Inventory.Stage(Source, State, Output, files, p => Transfer.Check(p,ledger,Policy,default),default);
        var extra = Path.Combine(Output,".env");
        File.WriteAllText(extra,"x");
        Assert.Throws<InvalidDataException>(() => Transfer.Check(Output,ledger,Policy,default));
        File.Delete(extra);
        File.AppendAllText(Path.Combine(Output,"A.cs")," // change");
        Assert.Throws<InvalidDataException>(() => Transfer.Check(Output,ledger,Policy,default));
    }

    [Fact]
    public void ScansEvenWhenHashMatches()
    {
        var (ledger,files) = Mask.Prepare(Source,"base",Policy,[new("A.cs","text","// https://leak.test")]);
        Assert.Throws<InvalidDataException>(() => Inventory.Stage(Source,State,Output,files,
            p => Transfer.Check(p,ledger,Policy,default),default));
        Assert.False(Directory.Exists(Output));
    }
    [Fact]
    public void CompleteSyntheticTreePassesIndependentAudit()
    {
        var tests = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../.."));
        var source = Path.Combine(tests,"pilot");
        var policy = new Rules(["OrnekKent","ÖrnekKent","OK"], Policy.Targets);
        var inventory = Inventory.Read(source);
        Assert.Equal(File.ReadAllLines(Path.Combine(tests,"pilot-files.txt")).Order(),
            inventory.Where(i => i.Decision=="text").Select(i => "./"+i.Path).Order());
        var (ledger,files) = Mask.Prepare(source,"base",policy,inventory);
        Inventory.Stage(source,State,Output,files,p =>
        {
            Transfer.Check(p,ledger,policy,default);
            if (Environment.GetEnvironmentVariable("CODEBLEACH_GITLEAKS") != null)
                Transfer.Audit(p,ledger,policy,State,default);
        },default);
    }
}
