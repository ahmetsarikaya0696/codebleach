using CodeBleach.Pilot;

public partial class PilotTests
{
    [Theory]
    [InlineData("Card.razor","<Widget Title=\"label\" Endpoint=\"api.test:8042/a?token=Canary&amp;part=2\" />")]
    [InlineData("Index.cshtml","<a title='label' href='host.local/Canary'>Link</a>")]
    [InlineData("Card.razor","<img alt='label' src='https&#58;//api.test/Canary' />")]
    [InlineData("Card.razor","@code { string Link => \"host.test/Canary\"; string Name => \"label\"; }")]
    [InlineData("Index.cshtml","@{ var address = \"host.local/Canary\"; var label = 42; }")]
    [InlineData("Card.razor","<Widget Label=\"label\" Link=\"@(new Uri(\"host.test/Canary\"))\" />")]
    public void SnapshotMasksOnlyCompleteRazorEndpoints(string path,string source)
    {
        var file=new Item(path,"text",source);
        var masked=SourceRedaction.Apply(file,default,true);
        Assert.DoesNotContain("Canary",masked);
        Assert.Contains("https://redacted.invalid/",masked);
        Assert.Contains("label",masked);
        Assert.DoesNotContain(Scanner.Scan(file with {Text=masked},1,[]),f=>f.Severity=="block");
    }

    [Fact]
    public void RazorCodeLiteralsUseRoslynValueTextAndKeepTheUI()
    {
        var file=new Item("Widget.razor","text","""
            <button @onclick="Click">Save</button>
            @code {
                string Password = "Canary";
                string Host = "host\u002etest";
                void Click() {}
            }
            """);
        var clean=RazorRedaction.Apply(file,default);
        Assert.Contains("<button @onclick=\"Click\">Save</button>",clean);
        Assert.Contains("Password = \"REDACTED\";",clean);
        Assert.Contains("Host = \"https://redacted.invalid/\";",clean);
        Assert.DoesNotContain("Canary",clean);
        Assert.DoesNotContain(Scanner.Scan(file with {Text=clean},1,[]),f=>f.Severity=="block");
    }

    [Theory]
    [InlineData("<a href=\"https://host.test/@Name\">dynamic</a>")]
    [InlineData("@code { string Link => \"https://host.test/\" + suffix; }")]
    [InlineData("@code { string Link => $\"https://host.test/{suffix}\"; }")]
    [InlineData("@code { string Link => \"host.test\";")]
    public void AmbiguousRazorDoesNotPartiallyMaskAnEndpoint(string source)
    {
        var file=new Item("View.razor","text",source);
        Assert.Equal(source,RazorRedaction.Apply(file,default));
        var masked=SourceRedaction.Apply(file,default,true);
        Assert.Contains(Scanner.Scan(file with {Text=masked},1,[]),f=>f.Severity=="block");
    }

    [Fact]
    public void RazorFrameworkOffsetsCannotExemptOtherMatches()
    {
        const string code="@inject System.Net.Http.HttpClient Client\n@code { System.IO.Stream Data; }";
        var file=new Item("Card.razor","text",code);
        Assert.Equal(new[]{code.IndexOf("System.Net",StringComparison.Ordinal),
            code.IndexOf("System.IO",StringComparison.Ordinal)},RazorRedaction.FrameworkOffsets(file).Order());
        Assert.DoesNotContain(Scanner.Scan(file,1,[]),f=>f.Severity=="block");
        foreach (var other in new[]{"<p>System.Net</p>","@* System.IO *@",
            "@code { string Link => \"System.Net\"; }","@code { System.IO.Stream Data; /* System.Net */ }"})
        {
            var mixed=file with { Text=code+"\n"+other };
            Assert.Contains(Scanner.Scan(mixed,1,[]),f=>f.Severity=="block" && f.Line==3);
        }
    }

    [Fact]
    public void RazorTraversalObservesCancellation()
    {
        Assert.Throws<OperationCanceledException>(()=>RazorRedaction.Apply(
            new Item("Card.razor","text","<div/>"),new CancellationToken(true)));
    }
}
