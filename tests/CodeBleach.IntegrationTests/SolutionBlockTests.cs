using CodeBleach.Pilot;

public partial class PilotTests
{
    [Fact]
    public void MaskingCollectsFirstBlockPerFileWithoutValues()
    {
        var seen=new List<(string Rule,string? Path,int Line)>();
        Assert.Throws<InvalidDataException>(()=>Mask.Prepare(Source,"local",new Rules(["Acme"],new()),
            [new Item("one.txt","text","ok\nPassword=sample\nToken=sample"),
             new Item("two.txt","text","CbAlias"),
             new Item("three.txt","text","Server=sample")],
            report:(rule,path,line)=>seen.Add((rule,path,line))));
        Assert.Equal(3,seen.Count);
        Assert.Equal(("personal-or-secret","one.txt",2),seen[0]);
        Assert.Equal(("ALIAS_COLLISION","two.txt",0),seen[1]);
        Assert.Equal(("personal-or-secret","three.txt",1),seen[2]);
    }

    [Fact]
    public void InvalidTargetDoesNotEchoRule()
    {
        string? code=null;
        Assert.Throws<InvalidDataException>(()=>Mask.Prepare(Source,"local",
            new Rules(["Acme"],new() { ["example.test"]="https://node.invalid" }),[],
            report:(reason,path,line)=>{ Assert.Null(path); code=reason; }));
        Assert.Equal("INVALID_TARGET",code);
    }

    [Fact]
    public void AuditReportsOriginalPathAndStagedLine()
    {
        var rules=new Rules(["Acme"],new());
        var (ledger,files)=Mask.Prepare(Source,"local",rules,
            [new Item("Acme.txt","text","ok\nhttps://example.test")]);
        Directory.CreateDirectory(Output);
        File.WriteAllBytes(Path.Combine(Output,files.Single().Path),files.Single().Bytes);
        var seen=new List<(string Rule,string? Path,int Line)>();
        Assert.Throws<InvalidDataException>(()=>Transfer.Check(Output,ledger,rules,default,
            (reason,path,line)=>seen.Add((reason,path,line))));
        Assert.Equal(("endpoint","Acme.txt",2),Assert.Single(seen));
    }
}
