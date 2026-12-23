using System.Text.Json;
using CodeBleach.Pilot;

public partial class PilotTests
{
    [Fact]
    public void Pilot27CountsAffectedFilesSeparatelyFromRawAndDecodedHits()
    {
        var book=SnapshotFixture();
        var detail=new LockDetail("after-name-mapping","literal-ipv4-like",12)
        {
            Truncated=true,
            Findings=[new("endpoint","literal-ipv4-like",12,"StringLiteralExpression"),
                new("endpoint","literal-ipv4-like",12,"StringLiteralExpression"),new("endpoint","decoded-ipv4-like",12,null)]
        };
        var notes=new ExportNotes(true,0,0,new(){["Locked.cs"]="endpoint"})
        {
            Details=new(){["Locked.cs"]=detail},
            Isolation=new(){["Locked.cs"]=new(){["isolated"]=2,["unverified-indexer"]=1}}
        };
        book=book with {Solution=book.Solution! with {Notes=notes}};
        book=JsonSerializer.Deserialize<Ledger>(JsonSerializer.Serialize(book))!;
        var basic=DevelopmentReport.Create(book,Output,false,default);
        Assert.DoesNotContain("diagnosticSummary",basic);
        Assert.DoesNotContain("unverified-indexer",basic);
        using var doc=JsonDocument.Parse(DevelopmentReport.Create(book,Output,true,default));
        var row=doc.RootElement.GetProperty("diagnosticSummary");
        Assert.Equal(1,row.GetProperty("filesWithFindings").GetInt32());
        Assert.Equal(1,row.GetProperty("truncatedFiles").GetInt32());
        Assert.Equal(1,row.GetProperty("isolatedThenLocked").GetInt32());
        Assert.Equal(2,row.GetProperty("decisions").GetProperty("isolated").GetInt32());
        Assert.DoesNotContain("Locked.cs",row.GetRawText());
        Assert.Equal(2,row.GetProperty("findings").GetArrayLength());
        var first=row.GetProperty("findings")[0];
        Assert.Equal(2,first.GetProperty("hits").GetInt32());
        Assert.Equal(1,first.GetProperty("files").GetInt32());
        Assert.Equal(1,first.GetProperty("knownLines").GetInt32());
    }
}
