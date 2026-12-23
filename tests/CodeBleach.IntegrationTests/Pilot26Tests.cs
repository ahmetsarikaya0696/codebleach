using CodeBleach.Pilot;
using System.Text;

public partial class PilotTests
{
    static Item Project26(string folder,string refs="") =>
        new(folder+"/Test.csproj","text","<Project><ItemGroup>"+refs+"</ItemGroup></Project>");

    [Fact]
    public void Pilot26GraphResolvesOnlyExplicitInventoryReferences()
    {
        var lib=new Item("Lib/Types.cs","text","namespace CbAlias000001.App; public class Widget {}");
        var host=new Item("Host/Service.cs","text","class Service { CbAlias000001.App.Widget x; }");
        bool Block(string refs)=>Scanner.Scan(host,1,[],new SolutionSymbols([Project26("Lib"),Project26("Host",refs),lib,host]))
            .Any(f=>f.Rule=="endpoint");
        Assert.False(Block("""<ProjectReference Include="..\Lib\Test.csproj"/>"""));
        Assert.True(Block(""));
        Assert.True(Block("""<ProjectReference Condition="false" Include="../Lib/Test.csproj"/>"""));
        Assert.True(Block("""<ProjectReference Include="$(Root)/Lib/Test.csproj"/>"""));
    }

    [Fact]
    public void Pilot26ThirteenProjectFlowMasksReturnAndIsolatesCall()
    {
        var items=new List<Item>();
        for (int i=0;i<13;i++)
        {
            items.Add(Project26("P"+i,i==0 ? "" : $"<ProjectReference Include=\"../P{i-1}/Test.csproj\"/>"));
            string value=i==0 ? "\"SyntheticCanary\"" : $"L{i-1}.Read()";
            items.Add(new($"P{i}/Lib.cs","text",$"public static class L{i} {{ public static string Read() => {value}; }}"));
        }
        var host=new Item("P12/Host.cs","text","class Host { string password = L12.Read(); int Limit = 20; }");
        items.Add(host);
        var symbols=new SolutionSymbols(items);
        var slots=new Dictionary<string,ExpressionSlot[]>();
        var clean=items.Select(i=>i with {Text=SourceRedaction.Apply(i,default,true,symbols,slots)}).ToList();
        Assert.All(clean,i=>Assert.DoesNotContain("SyntheticCanary",i.Text));
        var safe=clean.Last();
        Assert.Contains("/*CB26_",safe.Text);
        Assert.DoesNotContain(Scanner.Scan(safe,1,[],new SolutionSymbols(clean)),f=>f.Severity=="block");
        var changed=safe with {Text=safe.Text.Replace("20","40")};
        Assert.Equal(host.Text.Replace("20","40"),Encoding.UTF8.GetString(
            ExpressionIsolation.Restore(host.Bytes,safe.Bytes,changed.Bytes,slots[host.Path],host.Path)));
    }

    [Fact]
    public void Pilot26RazorUsesMatchingPartialClass()
    {
        var code=new Item("UI/View.razor.cs","text","namespace Pages; public partial class View { class Options { public int App {get;} } }");
        var view=new Item("UI/View.razor","text","@code { int Read(Options settings) => settings.App; }");
        var symbols=new SolutionSymbols([Project26("UI"),code,view]);
        Assert.DoesNotContain(Scanner.Scan(view,1,[],symbols),f=>f.Rule=="endpoint");
        Assert.Contains(Scanner.Scan(view with {Text=view.Text+"<p>settings.App</p>"},1,[],symbols),f=>f.Rule=="endpoint");
        Assert.Contains(Scanner.Scan(view,1,[],new SolutionSymbols([Project26("UI"),view])),f=>f.Rule=="endpoint");
    }

    [Fact]
    public void Pilot26DiagnosticsReportMultipleBlocksWithoutSource()
    {
        var file=new Item("Ui.cs","text","// a.test b.test\n// c.test");
        var sites=new List<Finding>();
        Mask.Prepare(Source,"snapshot",Policy,[file],stubBlocked:(_,_)=>{},omissionDetail:(_,f,_)=>sites.Add(f));
        Assert.Equal(3,sites.Count);
        Assert.All(sites,f=>Assert.DoesNotContain(".test",f.Shape));
    }

    [Theory]
    [InlineData("192.0.2.4","[::]")]
    [InlineData("private.test","redacted.invalid")]
    [InlineData(":8080",":0")]
    [InlineData("/home/demo/data","./REDACTED_PATH")]
    public void Pilot26TypedStandIns(string address,string expected)
    {
        var file=new Item("Host.cs","text","class C { string path = \""+address+"\"; }");
        var text=SourceRedaction.Apply(file,default,true);
        Assert.Contains(expected,text);
        Assert.DoesNotContain(address,text);
        Assert.DoesNotContain(Scanner.Scan(file with {Text=text},1,[]),f=>f.Severity=="block");
    }

    [Fact]
    public void Pilot26ExactSchemaOnly()
    {
        var file=new Item("Page.razor","text","<svg xmlns=\"http://www.w3.org/2000/svg\"></svg>");
        Assert.DoesNotContain(Scanner.Scan(file,1,[]),f=>f.Rule=="endpoint");
        Assert.Contains(Scanner.Scan(file with {Text=file.Text.Replace("svg\"","svg/tail\"")},1,[]),f=>f.Rule=="endpoint");
        Assert.Contains(Scanner.Scan(file with {Text=file.Text+"<b>host.test</b>"},1,[]),f=>f.Rule=="endpoint");
    }

    [Fact]
    public void Pilot26RejectsMovingWholeMarkerLineAcrossMethods()
    {
        var input=new Item("Flow.cs","text","using Microsoft.Extensions.Configuration; class C { void A(IConfiguration cfg) {\n var password=cfg[\"ExampleKey\"];\n } }",true);
        var slots=new Dictionary<string,ExpressionSlot[]>();
        var clean=input with {Text=SourceRedaction.Apply(input,default,true,new SolutionSymbols([input]),slots)};
        var moved=clean with {Text=clean.Text.Replace("void A","void B")};
        Assert.Throws<InvalidDataException>(()=>ExpressionIsolation.Restore(input.Bytes,clean.Bytes,moved.Bytes,slots[input.Path],input.Path));
        Assert.Equal(input.Bytes,ExpressionIsolation.Restore(input.Bytes,clean.Bytes,clean.Bytes,slots[input.Path],input.Path));
    }

    [Fact]
    public void Pilot26JwtConstructorIsolationRetainsIndependentCode()
    {
        var input=new Item("Jwt.cs","text","using System.IdentityModel.Tokens.Jwt; class C { void Run(string arg) { var token = new JwtSecurityToken(issuer:arg.Trim(),audience:\"Canary\"); int count = 3; } }");
        var slots=new Dictionary<string,ExpressionSlot[]>();
        var clean=input with {Text=SourceRedaction.Apply(input,default,true,new SolutionSymbols([input]),slots)};
        Assert.DoesNotContain("Canary",clean.Text);
        Assert.Contains("default(global::",clean.Text);
        Assert.DoesNotContain(Scanner.Scan(clean,1,[]),f=>f.Severity=="block");
        var edit=clean with {Text=clean.Text.Replace("count = 3","count = 4")};
        Assert.Equal(input.Text.Replace("count = 3","count = 4"),Encoding.UTF8.GetString(
            ExpressionIsolation.Restore(input.Bytes,clean.Bytes,edit.Bytes,slots[input.Path],input.Path)));
    }

    [Fact]
    public void Pilot26ProtectedExpressionRoundTripAndTampering()
    {
        const string text="using Microsoft.Extensions.Configuration; class C { void Run(IConfiguration cfg) { var password = cfg[\"CanaryKey\"]; int limit = 20;\n int local = 1;\n} }";
        File.WriteAllText(Path.Combine(Source,"Worker.cs"),text);
        var input=Assert.Single(Inventory.Read(Source));
        var slots=new Dictionary<string,ExpressionSlot[]>();
        var clean=input with {Text=SourceRedaction.Apply(input,default,true,new SolutionSymbols([input]),slots)};
        Assert.DoesNotContain("CanaryKey",clean.Text);
        var (book,copy)=Mask.Prepare(Source,"snapshot",Policy,[clean]);
        Inventory.Stage(Source,State,Output,copy,_=>{},default);
        File.WriteAllText(Path.Combine(Output,"NuGet.Config"),"generated");
        var generated=new Dictionary<string,string> {["NuGet.Config"]=Ledger.Hash("generated"u8.ToArray())};
        SolutionProof.WriteSessionMarker(Output,generated);
        var proof=SolutionProof.Capture(book,Policy,Output,State,new Dictionary<string,string>{{input.Path,Ledger.Hash(input.Bytes)}},generated,default,true);
        proof.Snapshot!.Expressions.Add(input.Path,slots[input.Path]);
        var path=Path.Combine(Output,input.Path);
        File.WriteAllText(Path.Combine(Source,input.Path),text.Replace("local = 1","local = 2"));
        File.WriteAllText(path,clean.Text.Replace("20","30"));
        var edit=Assert.Single(Import.Plan(proof,Policy,Output,State,default));
        Assert.Equal(text.Replace("20","30").Replace("local = 1","local = 2"),Encoding.UTF8.GetString(edit.Content!));
        foreach (var bad in new[]{clean.Text.Replace("CB26","xx"),clean.Text.Replace("password","moved"),
            clean.Text+"\n// "+slots[input.Path][0].Marker,clean.Text.Replace("default(string)","null")})
        {
            File.WriteAllText(path,bad);
            Assert.Throws<InvalidDataException>(()=>Import.Plan(proof,Policy,Output,State,default));
        }
    }
}
