using CodeBleach.Pilot;
public partial class PilotTests
{
    [Theory]
    [InlineData("İŞIKKart", "dictionary")]
    [InlineData("OKClient", "dictionary")]
    [InlineData("https%3A%2F%2Fnode.test", "endpoint")]
    [InlineData("string url = \"ht\" + \"tps://node\";", "endpoint")]
    [InlineData("Password=fake", "personal-or-secret")]
    [InlineData("person&#64;example.test", "personal-or-secret")]
    [InlineData("fetch(dynamicTarget)", "context")]
    public void FindsWithoutEchoing(string input, string rule)
    {
        var hits = Scanner.Scan(new("A.cs","text",input), 1, ["ışık","OK"]).ToList();
        Assert.Contains(hits, f => f.Rule == rule);
        Assert.DoesNotContain(input, string.Join(" ",hits));
    }

    [Fact]
    public void ScanLeavesSourceIntact()
    {
        var file = Path.Combine(Source,"OKClient.razor");
        File.WriteAllText(file,"Bookkeeping");
        var rules = Path.Combine(root,"rules.json");
        File.WriteAllText(rules,"""{"Names":["OK"],"Targets":{}}""");
        Assert.Equal(1, PilotCli.Run(["scan", Source, rules]));
        Assert.Equal("Bookkeeping", File.ReadAllText(file));
        Assert.Empty(Scanner.Scan(new("A.txt","text","Bookkeeping"),1,["OK"]));
    }
}
