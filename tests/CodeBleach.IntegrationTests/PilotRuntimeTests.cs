using CodeBleach.Pilot;

public partial class PilotTests
{
    [Theory]
    [InlineData("IWorker.cs","interface I { Task Run(CancellationToken cancellationToken = default); }")]
    [InlineData("View.razor","@code { Task Run(CancellationToken token = default) => Task.CompletedTask; }")]
    [InlineData("View.cshtml","void Run(CancellationToken cancellationToken = default) {}")]
    [InlineData("Worker.cs","class C { async Task Run() {\r\n var token = await service.GetAsync(); } }")]
    [InlineData("Worker.cs","var accessToken = context.Token;")]
    [InlineData("Worker.cs","var dto = new Dto { Password = model.Password };")]
    [InlineData("Worker.cs","Run(cancellationToken: cancellationToken);")]
    public void RuntimeValuesAreNotEmbeddedSecrets(string path,string code)
    {
        Assert.DoesNotContain(Scanner.Scan(new(path,"text",code),0,[]),f=>f.Rule=="personal-or-secret");
    }

    [Theory]
    [InlineData("A.cs","var token = \"example\";")]
    [InlineData("A.cs","var token = Get(\"example\");")]
    [InlineData("A.cs","var token = service.Get(); var password = \"example\";")]
    [InlineData("A.cs","var token = service.Get(); // Token=example")]
    [InlineData("A.cs","var text = \"CancellationToken token = default)\";")]
    [InlineData("A.cs","var password = \"a\" + \"b\";")]
    [InlineData("A.cs","var token = null; // person@example.test")]
    [InlineData("A.cs","var token = service.Get(); // Server=example")]
    [InlineData("A.razor","void Run(CancellationToken token = default) { Password=\"example\"; }")]
    [InlineData("A.json","{\"Token\":\"default\"}")]
    [InlineData("A.config","Password=service.Get()")]
    public void EmbeddedSecretsStillBlock(string path,string code)
    {
        Assert.Contains(Scanner.Scan(new(path,"text",code),0,[]),f=>f.Rule=="personal-or-secret");
    }
}
