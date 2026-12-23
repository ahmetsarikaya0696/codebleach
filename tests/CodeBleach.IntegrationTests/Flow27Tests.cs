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
}
