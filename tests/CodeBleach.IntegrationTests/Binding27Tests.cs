using CodeBleach.Pilot;
using System.Text;

public partial class PilotTests
{
    [Fact]
    public void Pilot27ExactNestedPropertyAndUsingNeedBindings()
    {
        const string decl="namespace Example.App { public class Settings { public Settings Inner {get;} public int Info {get;} } }";
        var types=new Item("Options.cs","text",decl);
        var item=new Item("Client.cs","text","using Example.App; class Work { int Get(Settings a) => a.Inner.Info; }");
        bool Block(Item host,params Item[] others) => Scanner.Scan(host,1,[],new SolutionSymbols([host,..others])).Any(f=>f.Rule=="endpoint");
        Assert.False(Block(item,types));
        Assert.True(Block(item));
        Assert.True(Block(item with {Text=item.Text.Replace("a.Inner.Info","a.NoMember.Info")},types));
        Assert.True(Block(item with {Text=item.Text+" // a.Inner.Info"},types));
        Assert.True(Block(item with {Text=item.Text.Replace("a.Inner.Info","\"a.Inner.Info\".Length")},types));
    }

    [Theory]
    [InlineData("/// <summary>Port (:8137)</summary>")]
    [InlineData("// [192.0.2.3:8844/path?x=Canary]")]
    [InlineData("/* :9088, Canary\r\nrest */")]
    public void Pilot27WholeCommentPayloadIsReversible(string comment)
    {
        var original=new Item("Dto.cs","text",comment+"\r\nclass Example { int limit=20; }");
        var masked=original with {Text=SourceRedaction.Apply(original,default,true)};
        Assert.Contains("REDACTED_ENDPOINT",masked.Text);
        Assert.DoesNotContain("Canary",masked.Text);
        Assert.DoesNotContain(Scanner.Scan(masked,1,[]),f=>f.Severity=="block");
        var edit=masked with {Text=masked.Text.Replace("limit=20","limit=40")};
        var restored=SnapshotMerge.Merge(original.Bytes,masked.Bytes,edit.Bytes,original.Path,true);
        Assert.Equal(original.Text.Replace("limit=20","limit=40"),Encoding.UTF8.GetString(restored));
    }
}
