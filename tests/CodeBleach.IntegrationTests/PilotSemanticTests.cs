using CodeBleach.Pilot;

public partial class PilotTests
{
    [Theory]
    [InlineData("using CT = System.Threading.CancellationToken; class Worker { void Run(CT request) { var token = request; } }")]
    [InlineData("class Worker { System.Threading.CancellationToken token = new(false); }")]
    [InlineData("class Worker { void Run() { var cancellationToken = new System.Threading.CancellationTokenSource(); } }")]
    [InlineData("string apiKey = System.Environment.GetEnvironmentVariable(\"API_KEY\");")]
    [InlineData("using Microsoft.Extensions.Configuration; class Worker { void Run(IConfiguration cfg) { var secret = cfg[\"Jwt:Secret\"]; } }")]
    public void TrustedRuntimeSymbolsRetainTheirSource(string code)
    {
        var file=new Item("Worker.cs","text",code);
        Assert.Equal(code,SourceRedaction.Apply(file,default,true));
        Assert.DoesNotContain(Scanner.Scan(file,1,[]),f=>f.Severity=="block");
    }

    [Fact]
    public void RegistrationPreservesConfigurationLookupsAndMaskedTypeReferences()
    {
        const string source="""
            using Microsoft.Extensions.Configuration;
            using Microsoft.Extensions.DependencyInjection;
            class Registrations {
                public void Register(IServiceCollection services) {
                    services.AddSingleton<OrnekKent.App.Client>();
                    services.AddScoped<object>(provider => {
                        var token = provider.GetRequiredService<IConfiguration>()["AccessToken"];
                        return token!;
                    });
                }
            }
            """;
        var file=new Item("Registrations.cs","text",source);
        var (book,masked)=Mask.Prepare(Source,"snapshot",new Rules(["OrnekKent"],new()),[file],
            stubBlocked:(_,_)=>throw new InvalidDataException());
        var exported=Assert.Single(masked);
        Assert.DoesNotContain("OrnekKent",exported.Text);
        Assert.Contains("AddSingleton<CbAlias",exported.Text);
        Assert.Equal(source,new Mask(book.Map).Decode(exported.Text));
        Assert.DoesNotContain(Scanner.Scan(exported,1,[]),f=>f.Severity=="block");
    }

    [Theory]
    [InlineData("class CancellationTokenSource {} class Worker { CancellationTokenSource token = new CancellationTokenSource(); }")]
    [InlineData("class Worker { const string Payload=\"SyntheticCanary\"; string token = Worker.Payload; }")]
    [InlineData("class Worker { const string Payload=\"SyntheticCanary\"; string Password { get; } = Payload; }")]
    [InlineData("class IConfiguration { public string this[string key] => key; void Run(IConfiguration cfg) { var token = cfg[\"AccessToken\"]; } }")]
    [InlineData("using Microsoft.Extensions.Configuration; class Worker { void Run(IConfiguration cfg) { var token = cfg[\"SyntheticCanary\"]; } }")]
    [InlineData("using Microsoft.Extensions.Configuration; class Worker { IConfiguration Read(string s)=>null; void Run() { var token = Read(\"SyntheticCanary\")[\"AccessToken\"]; } }")]
    [InlineData("string apiKey = System.Environment.GetEnvironmentVariable(\"SyntheticCanary\");")]
    [InlineData("class Environment { public static string GetEnvironmentVariable(string key)=>key; string token = Environment.GetEnvironmentVariable(\"ACCESS_TOKEN\"); }")]
    [InlineData("string apiKey = System.Environment.GetEnvironmentVariable(\"API_KEY\"); // Password=SyntheticCanary")]
    [InlineData("string apiKey = System.Environment.GetEnvironmentVariable(\"API_KEY\") + \"SyntheticCanary\";")]
    [InlineData("var token = new System.Threading.CancellationToken(\"SyntheticCanary\" == value);")]
    public void CustomTypesUnknownArgumentsAndSecretAliasesCannotPassAsRuntimeReads(string code)
    {
        Assert.Contains(Scanner.Scan(new("Worker.cs","text",code),1,[]),f=>f.Rule=="personal-or-secret");
    }

    [Theory]
    [InlineData("var text = \"CbAlias000001.App\";")]
    [InlineData("// CbAlias000001.App")]
    [InlineData("services.AddSingleton<CbAlias000001.App.Client>();")]
    [InlineData("using Microsoft.Extensions.DependencyInjection; class Worker { void Register(IServiceCollection services) { services.AddScoped<CbAlias000001.App.Client>(); /* private.test */ } }")]
    [InlineData("using Microsoft.Extensions.DependencyInjection; class Worker { void Register(IServiceCollection services) { services.AddScoped<CbAlias000001.App.Client>(); var x = \"host.internal\"; } }")]
    public void RegistrationNeverExemptsPathsCommentsOrRuntimeText(string code)
    {
        Assert.Contains(Scanner.Scan(new("Registrations.cs","text",code),1,[]),f=>f.Rule=="endpoint");
    }
}
