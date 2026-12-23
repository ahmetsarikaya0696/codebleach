using System.Text;
using CodeBleach.Pilot;

public partial class PilotTests
{
    static string MergeFixture(string local,string baseline,string returned,bool protect=true)
    {
        static byte[] Bytes(string value)=>Encoding.UTF8.GetBytes(value);
        return Encoding.UTF8.GetString(SnapshotMerge.Merge(
            Bytes(local),Bytes(baseline),Bytes(returned),"Worker.cs",protect));
    }

    [Theory]
    [InlineData("masked\n")]
    [InlineData("masked\r\n")]
    [InlineData("masked")]
    [InlineData("\uFEFFmasked\n")]
    public void SnapshotRejectsCopiedPlaceholderInReturnedSource(string copy)
    {
        const string sanitized="header\nmasked\nfooter\n";
        var error=Assert.Throws<InvalidDataException>(()=>
            MergeFixture("header\nprivate\nfooter\n",sanitized,sanitized+copy));
        Assert.Equal("AMBIGUOUS_REDACTED_LINES",error.Data["InventoryReason"]);
    }

    [Fact]
    public void SnapshotRejectsDuplicatePlaceholdersWithDifferentEndings()
    {
        var error=Assert.Throws<InvalidDataException>(()=>MergeFixture(
            "private1\r\nspacer\nprivate2\nold","masked\r\nspacer\nmasked\nold",
            "masked\r\nspacer\nmasked\nnew"));
        Assert.Equal("AMBIGUOUS_REDACTED_LINES",error.Data["InventoryReason"]);
    }

    [Theory]
    [InlineData("private\nspacer\nold")]
    [InlineData("private\nspacer\nnew")]
    [InlineData("changed\nspacer\nnew")]
    [InlineData("spacer\nnew")]
    public void SnapshotRejectsEditsToProtectedLinesEvenWhenTheyMatchTheOriginal(string returned)
    {
        Assert.Throws<InvalidDataException>(()=>
            MergeFixture("private\nspacer\nold","masked\nspacer\nold",returned));
    }

    [Fact]
    public void SnapshotRestoresProtectedValuesAcrossLargeUnchangedRegions()
    {
        var rows=Enumerable.Range(0,1800).Select(i=>$"line {i}\r\n").ToArray();
        string original="\uFEFFprivate1\r\n"+string.Concat(rows)+"private2";
        string sanitized=original.Replace("private","masked");
        string returned=sanitized.Replace("line 927\r\n","changed\r\n");
        Assert.Equal(original.Replace("line 927\r\n","changed\r\n"),
            MergeFixture(original,sanitized,returned));
    }

    [Fact]
    public void SnapshotRestoresMultilineRedactionsAndPreservesIndependentEdits()
    {
        Assert.Equal("before\nprivate\ncontinuation\nafter\nnew",
            MergeFixture("before\nprivate\ncontinuation\nafter\nold",
                "before\nmasked\nafter\nold","before\nmasked\nafter\nnew"));
    }

    [Fact]
    public void SnapshotPlainMergeDeduplicatesSameEditAndPreservesSeparateChanges()
    {
        Assert.Equal("shared\nA\nlocal\nB\nremote",
            MergeFixture("shared\nA\nlocal\nB\nold","original\nA\nold\nB\nold",
                "shared\nA\nold\nB\nremote",false));
    }

    [Theory]
    [InlineData("a\nnew\nb\nc\n")]
    [InlineData("a\nb\nnew\nc\n")]
    public void SnapshotRejectsInsertionsOnBothBoundariesOfAProtectedLine(string incoming)
    {
        Assert.Throws<InvalidDataException>(()=>MergeFixture("a\nprivate\nc\n","a\nb\nc\n",incoming));
    }
}
