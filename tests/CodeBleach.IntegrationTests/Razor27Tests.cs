using CodeBleach.Pilot;

public partial class PilotTests
{
    [Fact]
    public void Razor27MappedMembersBindAcrossSeparateCodeIslands()
    {
        const string content="@{ var x = new Options(); }<b>@x.App</b>\n@code { class Options { public int App {get;} } }";
        var file=new Item("View.razor","text",content);
        var view=RazorRedaction.Inspect(file,null);
        int position=content.IndexOf("x.App",StringComparison.Ordinal);
        Assert.Contains((position,5),view.Members);
        Assert.Equal("razor-generated-member",view.ContextAt(position));
        Assert.DoesNotContain(Scanner.Scan(file,1,[]),f=>f.Rule=="endpoint");
        Assert.Contains(Scanner.Scan(file with {Text=content.Replace("int App","int Name")},1,[]),f=>f.Rule=="endpoint");
        var mixed=file with {Text=content+"\n<p>x.App</p>"};
        Assert.Contains(Scanner.Scan(mixed,1,[]),f=>f.Rule=="endpoint" && f.Line==3);
    }

    [Fact]
    public void Razor27DiagnosticLabelsAreFixedAndMappedLiteralsStillBlock()
    {
        const string content="<p>private.test</p>\n@code { string Value => \"private.test\"; }";
        var file=new Item("Card.razor","text",content);
        var view=RazorRedaction.Inspect(file,null);
        Assert.Equal("razor-static-content",view.ContextAt(content.IndexOf("private.test",StringComparison.Ordinal)));
        Assert.Equal("razor-generated-literal",view.ContextAt(content.LastIndexOf("private.test",StringComparison.Ordinal)));
        Assert.Contains(Scanner.Scan(file,1,[]),f=>f.Line==2 && f.Rule=="endpoint");
    }

    [Theory]
    [InlineData("<span>Node (host.test), ok.</span>","<span>Node (REDACTED_ENDPOINT), ok.</span>")]
    [InlineData("<p>Use (host.test:8443/Canary?x=1).</p>","<p>Use (REDACTED_ENDPOINT).</p>")]
    [InlineData("<p>[host&#46;test:8443/Canary];</p>","<p>[REDACTED_ENDPOINT];</p>")]
    public void Razor27MasksCompleteStaticProseWithPunctuation(string source,string expected)
    {
        var file=new Item("View.razor","text",source);
        var clean=file with {Text=RazorRedaction.Apply(file,default)};
        Assert.Equal(expected,clean.Text);
        Assert.Equal(expected,RazorRedaction.Apply(clean,default));
        Assert.DoesNotContain(Scanner.Scan(clean,1,[]),f=>f.Severity=="block");
    }

    [Theory]
    [InlineData("<script>let url = \"host.test\" + \"/Canary\";</script>")]
    [InlineData("<span>(host.test/@Suffix)</span>")]
    [InlineData("<span>(host.test)/Canary</span>")]
    [InlineData("<Widget Link=\"host.test/@Suffix\" />")]
    public void Razor27DynamicOrIncompleteTextKeepsItsFinding(string content)
    {
        var file=new Item("View.razor","text",content);
        Assert.Equal(content,RazorRedaction.Apply(file,default));
        Assert.Contains(Scanner.Scan(file,1,[]),f=>f.Rule=="endpoint");
    }
}
