using System.Text.Json;
using CodeBleach.Pilot;

public partial class PilotTests
{
    [Fact]
    public void EveryPositiveAndNegativeFixtureIsChecked()
    {
        var path=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../pilot-cases.json"));
        using var data=JsonDocument.Parse(File.ReadAllText(path));
        var cases=data.RootElement;
        var names=cases.GetProperty("names").Deserialize<string[]>()!;
        foreach (var category in new[] { "names","targets","negative","blocked" })
        foreach (var value in cases.GetProperty(category).EnumerateArray())
        {
            var findings=Scanner.Scan(new Item("case.txt","text",value.GetString()!),1,names);
            Assert.Equal(category!="negative",findings.Any(f=>f.Severity=="block"));
        }
        Assert.Contains(Scanner.Scan(new Item("case.txt","text","https%253A%252F%252Fhidden"),1,names),
            f=>f.Rule=="endpoint");
    }

    [Fact]
    public void EvenEmptyUnexpectedDirectoriesInvalidateAudit()
    {
        var ledger=StartPilot("sample");
        Directory.CreateDirectory(Path.Combine(Output,"OrnekKent"));
        Assert.Throws<InvalidDataException>(()=>Transfer.Check(Output,ledger,Policy,default));
        Assert.Throws<InvalidDataException>(()=>Import.Plan(ledger,Policy,Output,State,default));
    }

    [Fact]
    public void CancellationAfterVerificationDoesNotPublish()
    {
        using var stop=new CancellationTokenSource();
        Assert.Throws<OperationCanceledException>(()=>Inventory.Stage(Source,State,Output,
            [new Item("A.cs","text","ok")],_=>stop.Cancel(),stop.Token));
        Assert.Empty(Directory.GetFileSystemEntries(State));
        Assert.False(Directory.Exists(Output));
    }
}
