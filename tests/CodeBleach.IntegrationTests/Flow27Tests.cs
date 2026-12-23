using CodeBleach.Pilot;

public partial class PilotTests
{
    static string ScrubFlow27(string body)
    {
        var file=new Item("Host.cs","text","class Host { void Setup(bool branch) { "+body+" } }");
        var symbols=new SolutionSymbols([file]);
        Assert.Contains(Scanner.Scan(file,0,[],symbols),f=>f.Shape=="sensitive-constant-declaration");
        return SourceRedaction.Apply(file,default,true,symbols);
    }

    [Fact]
    public void Flow27MasksOnlyReachingReassignmentsInOrdinaryBlocks()
    {
        var clean=ScrubFlow27("""
            string value;
            value = "PreviousLabel";
            if (branch) value = "CanaryLeft";
            else value = "CanaryRight";
            var password = value;
            value = "LaterLabel";
            """);
        Assert.DoesNotContain("Canary",clean);
        Assert.Contains("PreviousLabel",clean);
        Assert.Contains("LaterLabel",clean);
    }

    [Fact]
    public void Flow27LoopBackEdgeAndSameNamedLocalsAreDistinguished()
    {
        var clean=ScrubFlow27("""
            { string value; value = "SeparateLabel"; }
            {
                string value;
                value = "CanaryFirst";
                while (branch)
                {
                    var password = value;
                    value = "CanaryNext";
                }
            }
            """);
        Assert.DoesNotContain("Canary",clean);
        Assert.Contains("SeparateLabel",clean);
    }

    [Theory]
    [InlineData("string x; try { x = \"CanaryLeft\"; } catch { x = \"CanaryRight\"; } var password = x;")]
    [InlineData("string x; x = \"CanaryA\"; System.Func<string> f = () => { var password = x; return password; }; x = \"CanaryB\";")]
    [InlineData("string x; x = \"CanaryInput\"; var token = new System.IdentityModel.Tokens.Jwt.JwtSecurityToken(issuer:x);")]
    [InlineData("string x; x = \"CanaryInput\"; var token = new UnknownConstructor(x);")]
    [InlineData("string x; x = \"CanaryInput\"; var password = x.Trim();")]
    [InlineData("string x; x = \"CanaryInput\"; var password = x + \"CanarySuffix\";")]
    public void Flow27RetainsConservativeCoverage(string source)
    {
        Assert.DoesNotContain("Canary",ScrubFlow27(source));
    }

    [Fact]
    public void Flow27BindsDirectCallsByOverloadAndParameterName()
    {
        var library=new Item("Service.cs","text","""
            class Service
            {
                private string password;
                public Service(string input,string label) { password = input; }
                public Service(string display) {}
                public void Save(string value) { var token = value; }
                public void Save(string label,int size) {}
            }
            """);
        var host=new Item("Host.cs","text","""
            class Host
            {
                void Run()
                {
                    var service = new Service(label:"SafeTitle", input:"CanaryCtor");
                    var other = new Service("SafeDisplay");
                    service.Save("CanaryMethod");
                    service.Save("SafeMethod", 3);
                }
            }
            """);
        var symbols=new SolutionSymbols([host,library]);
        var clean=SourceRedaction.Apply(host,default,true,symbols);
        Assert.DoesNotContain("Canary",clean);
        foreach (string expected in new[]{"SafeTitle","SafeDisplay","SafeMethod"}) Assert.Contains(expected,clean);
    }

    [Theory]
    [InlineData("k")]
    [InlineData("\"Pass\" + \"word\"")]
    [InlineData("Keys.Credential")]
    public void Flow27ConstantConfigurationKeysProtectWritesAndReturnedEdits(string index)
    {
        var project=new Item("Host/Host.csproj","text","""
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup><ImplicitUsings>enable</ImplicitUsings></PropertyGroup>
            </Project>
            """);
        var keys=new Item("Host/Keys.cs","text","class Keys { public const string Credential = \"Mail:Password\"; }");
        var source=new Item("Host/Setup.cs","text",$$"""
            class Setup {
                void Run(IConfiguration cfg) {
                    const string k = "Password";
                    cfg[{{index}}] = "CanaryWrite";
                    string password = cfg["Password"];
                }
            }
            """);
        SolutionSymbols Symbols(Item file)=>new([project,keys,file]);
        var symbols=Symbols(source);
        Assert.Contains(Scanner.Scan(source,0,[],symbols),f=>f.Shape=="sensitive-indexer-write");
        var masked=source with { Text=SourceRedaction.Apply(source,default,true,symbols) };
        Assert.DoesNotContain("CanaryWrite",masked.Text);
        Assert.DoesNotContain(Scanner.Scan(masked,0,[],Symbols(masked)),f=>f.Severity=="block");
        var returned=masked with { Text=masked.Text.Replace("= \"\";","= \"CanaryReturned\";") };
        Assert.Contains(Scanner.Scan(returned,0,[],Symbols(returned)),f=>f.Shape=="sensitive-indexer-write");
    }

    [Fact]
    public void Flow27ConstantIndexerKeysTraceInputsAndDenyUnverifiedWrites()
    {
        var file=new Item("Setup.cs","text","""
            class Setup {
                void Run(string unknown) {
                    const string key = "Password", display = "Title";
                    string value;
                    value = "CanarySource";
                    var map = new System.Collections.Generic.Dictionary<string,string> {
                        [key] = value, [display] = "SafeTitle"
                    };
                    map[key] = unknown;
                }
            }
            """);
        var masked=file with {Text=SourceRedaction.Apply(file,default,true,new SolutionSymbols([file]))};
        Assert.DoesNotContain("CanarySource",masked.Text);
        Assert.Contains("SafeTitle",masked.Text);
        Assert.Contains(Scanner.Scan(masked,0,[]),f=>f.Shape=="sensitive-indexer-write" && f.Line==9);
    }

    [Fact]
    public void Flow27ImportRechecksUnmodifiedConsumersOfEditedKeys()
    {
        File.WriteAllText(Path.Combine(Source,"Keys.cs"),"""class Keys { public const string Field = "Title"; }""");
        File.WriteAllText(Path.Combine(Source,"Consumer.cs"),"""class Consumer { void Set(dynamic cfg){ cfg[Keys.Field]="Example"; } }""");
        var book=SnapshotFixture();
        Assert.Empty(Import.Plan(book,Policy,Output,State,default));
        File.WriteAllText(Path.Combine(Output,"Keys.cs"),"""class Keys { public const string Field = "Password"; }""");
        var failure=Assert.Throws<InvalidDataException>(()=>Import.Plan(book,Policy,Output,State,default));
        Assert.Equal("IMPORT_DEPENDENT_CONTENT",failure.Data["InventoryReason"]);
    }
}
