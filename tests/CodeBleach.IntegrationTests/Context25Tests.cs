using CodeBleach.Pilot;

public partial class PilotTests
{
    [Theory]
    [InlineData("Host.cs","class C { string[] ips = new[] { \"192.0.2.10\", \"192.0.2.20\" }; }","192.0.2.")]
    [InlineData("Compare.cs","class C { bool Check(string host) => string.Equals(host, \"node.test\", System.StringComparison.Ordinal); }","node.test")]
    [InlineData("Registry.cs","class C { bool Check(string name) => name == \"node.test\"; }","node.test")]
    [InlineData("Label.razor","<p>Use node.test:8080/Canary?x=1 here</p>","Canary")]
    [InlineData("Form.razor","<div><span>node.test</span></div>","node.test")]
    [InlineData("Plain.cs","class C { /*https://node.test/Canary*/ int n; }","Canary")]
    [InlineData("Contract.cs","/// Example :8123 here\nclass C {}","8123")]
    [InlineData("Comment.razor","@code { // Example edge.test:443/Canary\n int Limit = 1; }","Canary")]
    [InlineData("Issuer.cs","using System.IdentityModel.Tokens.Jwt; class C { void Run(string audience) { var token = new JwtSecurityToken(issuer:\"Canary\", audience:audience); } }","Canary")]
    [InlineData("Client.cs","using System.IdentityModel.Tokens.Jwt; class C { void Run() { var token = new JwtSecurityToken(audience:\"Canary\",expires:System.DateTime.UtcNow.AddMinutes(5)); } }","Canary")]
    [InlineData("Shared.cs","using Microsoft.Extensions.Configuration; class C { void Run(IConfiguration config) { var password = config[\"Smtp:Password\"] ?? \"Canary\"; } }","Canary")]
    public void Context25MasksStaticValues(string path,string text,string marker)
    {
        var file=new Item(path,"text",text);
        Assert.Contains(Scanner.Scan(file,1,[]),f=>f.Severity=="block");
        var clean=file with {Text=SourceRedaction.Apply(file,default,true)};
        Assert.DoesNotContain(marker,clean.Text);
        Assert.DoesNotContain(Scanner.Scan(clean,1,[]),f=>f.Severity=="block");
        Assert.Equal(clean.Text,SourceRedaction.Apply(clean,default,true));
    }

    [Theory]
    [InlineData("var password = cfg[\"Mail:Password\"];",false)]
    [InlineData("var value = cfg[\"Mail:Password\"]; var password = value;",false)]
    [InlineData("var value = cfg[\"Mail:Password\"]; value = \"Canary\"; var password = value;",true)]
    [InlineData("var password = cfg[\"Canary\"];",true)]
    [InlineData("var password = cfg[\"Mail:Password\"] ?? \"Canary\";",true)]
    [InlineData("var value = \"Canary\"; var password = value;",true)]
    public void Context25ValidatesRuntimeSource(string body,bool blocked)
    {
        var file=new Item("Registry.cs","text","using Microsoft.Extensions.Configuration; class C { void Run(IConfiguration cfg) { "+body+" } }");
        Assert.Equal(blocked,Scanner.Scan(file,1,[]).Any(f=>f.Severity=="block"));
    }

    [Theory]
    [InlineData("View.razor","<p>host.test/@Name</p>")]
    [InlineData("Worker.cs","class C { string[] x = new[] { \"host.test\", \"tail\" }; }")]
    [InlineData("Worker.cs","class C { bool Check(string x) => Custom.Equals(x, \"host.test\"); }")]
    [InlineData("Worker.cs","class C { void Run() { var token = new JwtSecurityToken(issuer:\"Canary\"); } }")]
    [InlineData("Worker.cs","class C { void Run(Fake cfg) { var password = cfg[\"Mail:Password\"]; } }")]
    public void Context25UnknownOrCompositeInputsStillBlock(string path,string text)
    {
        var file=new Item(path,"text",text);
        var clean=file with {Text=SourceRedaction.Apply(file,default,true)};
        Assert.Contains(Scanner.Scan(clean,1,[]),f=>f.Severity=="block");
    }

    [Theory]
    [InlineData("Service.cs","class C { public int App {get;} int Read(C options) => options.App; }")]
    [InlineData("View.razor","@code { class Options { public int App {get;} } int Read(Options options) => options.App; }")]
    public void Context25RequiresExactPropertyBinding(string path,string text)
    {
        Assert.DoesNotContain(Scanner.Scan(new(path,"text",text),1,[]),f=>f.Rule=="endpoint");
        Assert.Contains(Scanner.Scan(new(path,"text",text+" // options.App"),1,[]),f=>f.Rule=="endpoint");
        Assert.Contains(Scanner.Scan(new(path,"text",text.Replace("int App","int Unknown")),1,[]),f=>f.Rule=="endpoint");
    }

    [Fact]
    public void Context25RestoresCommentWithoutOverwritingOtherEdits()
    {
        const string original="class C {\n // listen :8123 here\n int Limit = 20;\n}";
        File.WriteAllText(Path.Combine(Source,"Worker.cs"),original);
        var input=Assert.Single(Inventory.Read(Source));
        var clean=input with {Text=SourceRedaction.Apply(input,default,true)};
        Assert.DoesNotContain("8123",clean.Text);
        var (book,copy)=Mask.Prepare(Source,"snapshot",Policy,[clean]);
        Inventory.Stage(Source,State,Output,copy,_=>{},default);
        File.WriteAllText(Path.Combine(Output,"NuGet.Config"),"generated");
        var generated=new Dictionary<string,string> {["NuGet.Config"]=Ledger.Hash("generated"u8.ToArray())};
        SolutionProof.WriteSessionMarker(Output,generated);
        var proof=SolutionProof.Capture(book,Policy,Output,State,new Dictionary<string,string>{{input.Path,Ledger.Hash(input.Bytes)}},generated,default,true);
        var path=Path.Combine(Output,input.Path);
        File.WriteAllText(path,clean.Text.Replace("20","30"));
        var edit=Assert.Single(Import.Plan(proof,Policy,Output,State,default));
        Assert.Equal(original.Replace("20","30"),System.Text.Encoding.UTF8.GetString(edit.Content!));
        File.WriteAllText(path,clean.Text.Replace("REDACTED_ENDPOINT","changed"));
        Assert.Throws<InvalidDataException>(()=>Import.Plan(proof,Policy,Output,State,default));
    }
}
