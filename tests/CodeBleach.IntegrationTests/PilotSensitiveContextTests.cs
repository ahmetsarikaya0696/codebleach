using CodeBleach.Pilot;

public partial class PilotTests
{
    [Theory]
    [InlineData("class C { string Password { get; init; } = \"SyntheticCanary\"; }")]
    [InlineData("class C { string ClientSecret => \"SyntheticCanary\"; }")]
    [InlineData("class C { string Password /* test */ = \"SyntheticCanary\"; }")]
    [InlineData("class C { string Password\r\n = \"SyntheticCanary\"; }")]
    [InlineData("class C { string Passw\\u006frd = \"SyntheticCanary\"; }")]
    [InlineData("class C { string ApiKey { get; } = $\"SyntheticCanary{42}\"; }")]
    [InlineData("values[\"Secret\"] = \"SyntheticCanary\";")]
    [InlineData("var settings = new Dictionary<string,string> { [\"Password\"] = \"SyntheticCanary\" };")]
    public void SensitiveCSharpTargetsDoNotDependOnAdjacentSourceText(string code)
    {
        var file=new Item("Worker.cs","text",code);
        var findings=Scanner.Scan(file,1,[]).ToList();
        Assert.Contains(findings,f=>f.Rule=="personal-or-secret" && f.Severity=="block");
        Assert.DoesNotContain("SyntheticCanary",string.Join(" ",findings));
        var clean=SourceRedaction.Apply(file,default,true);
        Assert.DoesNotContain("SyntheticCanary",clean);
        Assert.Contains("\"\"",clean);
        Assert.DoesNotContain(Scanner.Scan(file with { Text=clean },1,[]),f=>f.Severity=="block");
    }

    [Theory]
    [InlineData("Widget.razor","@code { public string ApiKey {get; private set;} = \"SyntheticCanary\"; }")]
    [InlineData("Index.cshtml","@{ config[\"Password\"] = \"SyntheticCanary\"; }")]
    [InlineData("Settings.json","{\"ClientSecret\"\r\n : \"SyntheticCanary\"}")]
    [InlineData("form.js","settings['Secret'] = 'SyntheticCanary';")]
    [InlineData("form.ts","let apiKey\n = 'SyntheticCanary';")]
    [InlineData("Worker.cs","class C { string Password { get; init; } = \"Synthetic\" + \"Canary\"; }")]
    public void UnsupportedSensitiveExpressionCannotPassTheFinalCheck(string path,string code)
    {
        var file=new Item(path,"text",code);
        var clean=SourceRedaction.Apply(file,default,true);
        Assert.Contains(Scanner.Scan(file with { Text=clean },1,[]),
            f=>f.Rule=="personal-or-secret" && f.Severity=="block");
    }

    [Fact]
    public void OrdinaryLookupKeysAndAdjacentLiteralsRemainIntact()
    {
        const string code="""
            class C {
                string Password { get; } = settings["Password"];
                string Label { get; init; } = "public label";
                string FullName { get; } = model.Name;
                void Run(CancellationToken token = default) {}
            }
            """;
        var file=new Item("Worker.cs","text",code);
        Assert.Equal(code,SourceRedaction.Apply(file,default,true));
        Assert.DoesNotContain(Scanner.Scan(file,1,[]),f=>f.Severity=="block");
    }
}
