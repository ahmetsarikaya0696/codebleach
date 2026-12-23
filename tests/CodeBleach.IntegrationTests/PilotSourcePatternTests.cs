using CodeBleach.Pilot;
using CodeBleach.Solutions;

public partial class PilotTests
{
    [Theory]
    [InlineData("view.cshtml","const token = $('input[name=\"__RequestVerificationToken\"]').val();")]
    [InlineData("view.cshtml","const token = document.querySelector('input[name=\"__RequestVerificationToken\"]')?.value;")]
    [InlineData("view.razor","var cancellationToken = _cts.Token;")]
    [InlineData("view.razor","Run(cancellationToken: ct);")]
    [InlineData("form.js","password:{validators:{notEmpty:{message:'required'}}}")]
    [InlineData("form.js","const token = getCsrfToken();")]
    [InlineData("Worker.cs","var token = new CancellationTokenSource();")]
    public void RuntimeFormsPass(string path,string code) =>
        Assert.DoesNotContain(Scanner.Scan(new(path,"text",code),0,[]),f=>f.Rule=="personal-or-secret");

    [Theory]
    [InlineData("form.js","password:{validators:{password:'example'}}")]
    [InlineData("form.js","const token = getCsrfToken() + 'example';")]
    [InlineData("view.cshtml","const token = getCsrfToken(); const password = 'example';")]
    [InlineData("view.razor","var token = _cts.Token + \"example\";")]
    [InlineData("worker.cs","var token = new CancellationTokenSource(); // Password=example")]
    [InlineData("settings.txt","token=getCsrfToken();")]
    public void RuntimeLookalikesBlock(string path,string code) =>
        Assert.Contains(Scanner.Scan(new(path,"text",code),0,[]),f=>f.Rule=="personal-or-secret");

    [LocalFeedFact]
    public void CommentAndShellRedactionIsOptIn()
    {
        string slnx=Path.Combine(Source,"Acme.slnx");
        File.WriteAllText(slnx,"""<Solution><Project Path="Web.csproj"/></Solution>""");
        File.WriteAllText(Path.Combine(Source,"Web.csproj"),"<Project/>");
        File.WriteAllText(Path.Combine(Source,"Tool.ps1"),"$server = 'example.test'\r\nWrite-Host 1");
        File.WriteAllText(Path.Combine(Source,"Worker.cs"),"/// example@example.test\nclass Worker {} // 12345678901");
        string[] args=[slnx,"--skip-local-nuget","-o",Output];
        Assert.Equal(1,SolutionExport.Run(args));
        Assert.Equal(0,SolutionExport.Run([..args,"--redact-source"]));
        Assert.Equal("/// REDACTED_EMAIL\nclass Worker {} // 0",File.ReadAllText(Path.Combine(Output,"Worker.cs")));
        Assert.DoesNotContain("example.test",File.ReadAllText(Path.Combine(Output,"Tool.ps1")));
        Assert.Contains("example.test",File.ReadAllText(Path.Combine(Source,"Tool.ps1")));
    }
}
