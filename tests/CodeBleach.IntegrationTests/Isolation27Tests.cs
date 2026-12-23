using CodeBleach.Pilot;
using System.Text;

public partial class PilotTests
{
    [Theory]
    [InlineData("cfg[\"CanaryKey\"]!")]
    [InlineData("cfg.GetValue<string>(\"CanaryKey\")!")]
    [InlineData("(cfg[\"CanaryKey\"] ?? throw new System.Exception())!")]
    [InlineData("cfg.GetSection(\"CanaryKey\").Value!")]
    public void Pilot27BindsWebDefaultsAndPreservesNullableRegions(string rhs)
    {
        var proj=new Item("Demo.csproj","text","""
            <Project Sdk="Microsoft.NET.Sdk.Web"><PropertyGroup><ImplicitUsings>enable</ImplicitUsings></PropertyGroup></Project>
            """);
        var file=new Item("Startup.cs","text","#nullable enable\n#region Options\nclass Options { public string Password {get;set;} void Set(IConfiguration cfg) { var x=new Options { Password = "+rhs+" }; int count=20; } }\n#endregion\n",true);
        var slots=new Dictionary<string,ExpressionSlot[]>();
        var masked=file with {Text=SourceRedaction.Apply(file,default,true,new SolutionSymbols([proj,file]),slots)};
        Assert.DoesNotContain("CanaryKey",masked.Text);
        Assert.DoesNotContain(Scanner.Scan(masked,1,[]),f=>f.Severity=="block");
        var incoming=masked with {Text=masked.Text.Replace("count=20","count=23")};
        byte[] Restore(Item edit,bool modern=true)=>ExpressionIsolation.Restore(file.Bytes,masked.Bytes,edit.Bytes,slots[file.Path],file.Path,modern);
        Assert.Equal((file with {Text=file.Text.Replace("count=20","count=23")}).Bytes,Restore(incoming));
        Assert.Throws<InvalidDataException>(()=>Restore(incoming,false));
        Assert.Throws<InvalidDataException>(()=>Restore(incoming with {Text=incoming.Text.Replace("#region Options","#region Changed")}));
        Assert.Throws<InvalidDataException>(()=>Restore(incoming with {Text=incoming.Text.Replace("enable","disable")}));
        Assert.Throws<InvalidDataException>(()=>Restore(incoming with {Text=incoming.Text.Replace("Password =","Account =")}));
    }

    [Fact]
    public void Pilot27BoundJwtWithTriviaIsSealedAsOneExpression()
    {
        var file=new Item("Service.cs","text","using System.IdentityModel.Tokens.Jwt; class Service { void Run(string n) { var token = new JwtSecurityToken(\n issuer: n.Trim(), // metadata\n audience: \"Canary\");\n int id=1; } }");
        var slots=new Dictionary<string,ExpressionSlot[]>();
        var masked=file with {Text=SourceRedaction.Apply(file,default,true,new SolutionSymbols([file]),slots)};
        Assert.DoesNotContain("Canary",masked.Text);
        Assert.DoesNotContain("metadata",masked.Text);
        var incoming=masked with {Text=masked.Text.Replace("id=1","id=2")};
        Assert.Equal(file.Text.Replace("id=1","id=2"),Encoding.UTF8.GetString(
            ExpressionIsolation.Restore(file.Bytes,masked.Bytes,incoming.Bytes,slots[file.Path],file.Path)));
    }

    [Theory]
    [InlineData("#if true\nclass A { void Work(Microsoft.Extensions.Configuration.IConfiguration c) { var password=c[\"Canary\"]!; } }\n#endif","unsupported-directive")]
    [InlineData("class JwtSecurityToken {} class M { void Work() { var token = new JwtSecurityToken(); } }","unverified-constructor")]
    [InlineData("class M { void Work(dynamic cfg) { var password=cfg[\"Canary\"]!; } }","unverified-indexer")]
    public void Pilot27UnsafeInputsCannotProduceSlots(string text,string reason)
    {
        var file=new Item("Test.cs","text",text);
        var model=new SolutionSymbols([file]).Bind(file)!;
        var decisions=new Dictionary<string,int>();
        Assert.Empty(ExpressionIsolation.Collect(model,model.SyntaxTree.GetRoot(),default,decisions));
        Assert.Equal(1,decisions[reason]);
        Assert.Contains(Scanner.Scan(file,1,[],new SolutionSymbols([file])),f=>f.Severity=="block");
    }
}
