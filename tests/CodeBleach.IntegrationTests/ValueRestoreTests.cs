using System.Text;
using CodeBleach.Pilot;

public partial class PilotTests
{
    [Theory]
    [InlineData("string password = \"ExampleOnly\"; int Timeout = 20;")]
    [InlineData("var o = new Settings { Password = \"ExampleOnly\", Timeout = 20 };")]
    [InlineData("string password = \"ExampleOnly\"; string uri = \"https://sample.test/x\"; int Timeout = 20;")]
    public void PreservesOnlyProtectedValuesWhileEditingSiblingOnSameLine(string text)
    {
        byte[] Bytes(string s)=>Encoding.UTF8.GetBytes("\uFEFF"+s+"\r\n");
        var masked=text.Replace("ExampleOnly","").Replace("https://sample.test/x","https://redacted.invalid/");
        var result=SnapshotMerge.Merge(Bytes(text),Bytes(masked),Bytes(masked.Replace("20","35")),"A.cs",true);
        Assert.Equal(Bytes(text.Replace("20","35")),result);
    }

    [Theory]
    [InlineData("string password = \"changed\"; int Timeout = 30;")]
    [InlineData("string moved = \"\"; int Timeout = 30;")]
    [InlineData("string password = \"\"; string other = \"\"; int Timeout = 30;")]
    [InlineData("int Timeout = 30; string password = \"\";")]
    [InlineData("string password = \"\"; int Timeout = 30; // changed")]
    [InlineData("string password = \"ExampleOnly\"; int Timeout = 30;")]
    public void CannotMoveCopyOrRewriteProtectedValueDuringSameLineEdit(string edit)
    {
        const string original="string password = \"ExampleOnly\"; int Timeout = 20;";
        Assert.Throws<InvalidDataException>(()=>MergeFixture(original,original.Replace("ExampleOnly",""),edit));
    }

    [Theory]
    [InlineData("Send(\"ExampleOnly\", \"dest\");")]
    [InlineData("Send(password = \"ExampleOnly\", destination = \"dest\");")]
    public void CannotRedirectSecretThroughSiblingCallArgument(string original)
    {
        var masked=original.Replace("ExampleOnly","");
        Assert.Throws<InvalidDataException>(()=>MergeFixture(original,masked,masked.Replace("dest","elsewhere")));
    }

    [Fact]
    public void ValueRestoreThroughActualSnapshotPlanKeepsUnrelatedLocalEdits()
    {
        var source=Path.Combine(Source,"Inline.cs");
        const string original="class C { string Password = \"ExampleOnly\"; int Timeout = 20;\n int Other = 1; }";
        File.WriteAllText(source,original);
        var book=SnapshotFixture();
        var returned=Path.Combine(Output,"Inline.cs");
        string masked=File.ReadAllText(returned);
        Assert.DoesNotContain("ExampleOnly",masked);
        File.WriteAllText(returned,masked.Replace("20","35"));
        File.WriteAllText(source,original.Replace("Other = 1","Other = 7"));
        var change=Assert.Single(Import.Plan(book,Policy,Output,State,default));
        Assert.Equal(original.Replace("20","35").Replace("Other = 1","Other = 7"),Encoding.UTF8.GetString(change.Content!));
    }

    [Fact]
    public void ExistingEmptyStringsDoNotPreventOrdinalValueRestoration()
    {
        const string original="""class Settings { string password = "ExampleOnly"; int Timeout = 20; string Label = ""; }""";
        var masked=original.Replace("ExampleOnly","");
        var a=Encoding.UTF8.GetBytes(original);
        var b=Encoding.UTF8.GetBytes(masked);
        var c=Encoding.UTF8.GetBytes(masked.Replace("20","35"));
        Assert.False(ProtectedValues.TryMerge(a,b,c,out _,false));
        Assert.True(ProtectedValues.TryMerge(a,b,c,out var restored));
        Assert.Equal(original.Replace("20","35"),Encoding.UTF8.GetString(restored));
        var changed=Encoding.UTF8.GetBytes(masked.Replace("Label = \"\"","Label = \"Other\"").Replace("20","35"));
        Assert.Throws<InvalidDataException>(()=>SnapshotMerge.Merge(a,b,changed,"A.cs",true));
    }
}
