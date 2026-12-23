using CodeBleach.Pilot;

public partial class PilotTests
{
    [Theory]
    [InlineData("\"https://[::1]:7443/PrivateExample?x=1#fragment\"")]
    [InlineData("$\"https://{host}/PrivateExample/{id}\"")]
    [InlineData("\"https:\\u002f\\u002fhost.test/PrivateExample\"")]
    [InlineData("\"https://host.test/\" + \"PrivateExample\"")]
    [InlineData("\"PrivateExample.internal:443\"")]
    public void EndpointMaskConsumesWholeValueInsideRegistration(string endpoint)
    {
        string source="services.AddHttpClient<Client>(c => c.BaseAddress = new Uri("+endpoint+"));";
        var file=new Item("Registration.cs","text",source);
        var result=SourceRedaction.Apply(file,default,true);
        Assert.Equal(source.Replace(endpoint,"\"https://redacted.invalid/\""),result);
        Assert.DoesNotContain(Scanner.Scan(file with {Text=result},1,[]),f=>f.Severity=="block");
    }

    [Fact]
    public void DynamicConcatenationDoesNotExposeATailBehindAPartialPlaceholder()
    {
        var file=new Item("Registration.cs","text","var url = \"https://host.test/\" + value;");
        var result=SourceRedaction.Apply(file,default,true);
        Assert.Contains(Scanner.Scan(file with {Text=result},1,[]),f=>f.Severity=="block");
    }

    [Theory]
    [InlineData("C.cs","var url = string.Concat(\"https:\" + \"//host.test/\", \"Canary\");")]
    [InlineData("C.cs","var url = string.Format(\"https://host.test/{0}\", \"Canary\");")]
    [InlineData("C.cs","var url = string.Concat(new[] {\"https://host.test/\", \"Canary\"});")]
    [InlineData("C.razor","@code { string Url => string.Concat(\"host\\u002etest/\", \"Canary\"); }")]
    [InlineData("View.cshtml","@{ var url = string.Format(\"host\\u002e\" + \"test/{0}\", \"Canary\"); }")]
    public void ComposedArgumentsNeverLoseTheFindingBehindAnEndpointMask(string path,string source)
    {
        var file=new Item(path,"text",source);
        var result=SourceRedaction.Apply(file,default,true);
        Assert.Contains(Scanner.Scan(file with { Text=result },1,[]),f=>f.Severity=="block" && f.Rule=="endpoint");
    }

    [Fact]
    public void RazorScansAndReplacesEscapedConstantEndpointSums()
    {
        var file=new Item("Widget.razor","text","@code { string Link => \"host\\u002e\" + \"test/Canary\"; }");
        Assert.Contains(Scanner.Scan(file,1,[]),f=>f.Rule=="endpoint");
        var result=SourceRedaction.Apply(file,default,true);
        Assert.Equal("@code { string Link => \"https://redacted.invalid/\"; }",result);
        Assert.DoesNotContain(Scanner.Scan(file with { Text=result },1,[]),f=>f.Severity=="block");
    }
}
