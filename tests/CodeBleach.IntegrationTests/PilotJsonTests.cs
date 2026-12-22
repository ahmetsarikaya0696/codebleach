using CodeBleach.Pilot;

public partial class PilotTests
{
    [Theory]
    [InlineData("""{"Contact":"alice\u0040example\u002etest"}""","personal-or-secret")]
    [InlineData("""{"Client\u0053ecret":"not-for-export"}""","personal-or-secret")]
    [InlineData("""{"refresh_token":"not-for-export"}""","personal-or-secret")]
    [InlineData("""{"Uri":"https:\/\/node\u002etest"}""","endpoint")]
    [InlineData("""{"Name":"Ornek\u004bent"}""","dictionary")]
    [InlineData("""{"Name":"\u12"}""","invalid-json")]
    public void ScansEscapedSettingsWithoutReportingTheValue(string json,string rule)
    {
        var results=Scanner.Scan(new("custom.json","text","// Türkçe\n"+json),12,Policy.Names).ToList();
        Assert.Contains(results,f=>f.File==12 && f.Rule==rule && f.Severity=="block" &&
            f.Line==(rule=="invalid-json"?0:2));
        Assert.DoesNotContain("alice",string.Join(" ",results));
    }

    [Fact]
    public void OrdinaryEscapesAreAllowedAndEncodedContactsCannotBeStaged()
    {
        var file=new Item("custom.json","text","""{"label":"\u0130stanbul\n1",}""");
        Assert.DoesNotContain(Scanner.Scan(file,1,[]),f=>f.Severity=="block");
        Assert.Throws<InvalidDataException>(()=>Mask.Prepare(Source,"base",Policy,
            [file with { Text="""{"Contact":"alice\u0040example\u002etest"}""" }]));
    }
}
