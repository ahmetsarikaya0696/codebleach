using CodeBleach.Pilot;

public partial class PilotTests
{
    [Fact]
    public void CrossFileAliasesAreCodeButIdenticalTextInLiteralsStillBlocks()
    {
        var declarations=new Item("Library/Types.cs","text","namespace CbAlias000001.App; public class Worker {}");
        var use=new Item("Host/Registrations.cs","text","class Registry { CbAlias000001.App.Worker field; }");
        var model=new SolutionSymbols([declarations,use]);
        Assert.DoesNotContain(Scanner.Scan(declarations,1,[],model),f=>f.Severity=="block");
        Assert.DoesNotContain(Scanner.Scan(use,1,[],model),f=>f.Severity=="block");
        var withText=use with { Text="class Registry { CbAlias000001.App.Worker field; string text = \"CbAlias000001.App\"; }" };
        Assert.Contains(Scanner.Scan(withText,1,[],new SolutionSymbols([declarations,withText])),f=>f.Rule=="endpoint");
        Assert.Contains(Scanner.Scan(use,1,[],new SolutionSymbols([use])),f=>f.Rule=="endpoint");
    }

    [Fact]
    public void CrossFileSecretConstantsDoNotBecomeRuntimeReadExemptions()
    {
        var val=new Item("Library/Constants.cs","text","public static class Values { public const string Code = \"SyntheticCanary\"; }");
        var use=new Item("Host/Service.cs","text","class Worker { string token = Values.Code; }");
        Assert.Contains(Scanner.Scan(use,1,[],new SolutionSymbols([val,use])),f=>f.Rule=="personal-or-secret");
    }

    [Theory]
    [InlineData("config[\"Jwt:SigningKey\"]!")]
    [InlineData("(config[\"Jwt:Secret\"])")]
    [InlineData("config.GetSection(\"Password\").Value")]
    public void TrustedConfigurationReadsWithWrappersKeepTheirCode(string expression)
    {
        var file=new Item("Registration.cs","text","using Microsoft.Extensions.Configuration; class Registry { void Setup(IConfiguration config) { var password = "+expression+"; } }");
        Assert.DoesNotContain(Scanner.Scan(file,1,[]),f=>f.Severity=="block");
    }

    [Theory]
    [InlineData("config[\"Jwt:Secret\"] ?? \"SyntheticCanary\"")]
    [InlineData("config.GetSection(\"SyntheticCanary\").Value")]
    [InlineData("config[\"SyntheticCanary\"]!")]
    public void UnknownConfigurationKeysAndLiteralFallbacksRemainBlocked(string expression)
    {
        var file=new Item("Registration.cs","text","using Microsoft.Extensions.Configuration; class Registry { void Setup(IConfiguration config) { var password = "+expression+"; } }");
        Assert.Contains(Scanner.Scan(file,1,[]),f=>f.Rule=="personal-or-secret");
    }

    [Fact]
    public void SolutionConstantDeclarationIsMaskedAndReferenceRemainsEditable()
    {
        var val=new Item("Library/Constants.cs","text","public static class Values { public const string Code = \"SyntheticCanary\"; }");
        var use=new Item("Host/Service.cs","text","class Worker { string token = Values.Code; }");
        var context=new SolutionSymbols([val,use]);
        Assert.Contains(Scanner.Scan(val,1,[],context),f=>f.Shape=="sensitive-constant-declaration");
        var clean=val with {Text=SourceRedaction.Apply(val,default,true,context)};
        Assert.DoesNotContain("SyntheticCanary",clean.Text);
        var sanitized=new SolutionSymbols([clean,use]);
        Assert.DoesNotContain(Scanner.Scan(clean,1,[],sanitized),f=>f.Severity=="block");
        Assert.DoesNotContain(Scanner.Scan(use,1,[],sanitized),f=>f.Severity=="block");
    }

    [Fact]
    public void RazorInjectionUsesCrossFileTypeProofWithoutExemptingMarkup()
    {
        var types=new Item("Library/Types.cs","text","namespace CbAlias000001.App; public class Service {}");
        var page=new Item("Page.razor","text","@inject CbAlias000001.App.Service Service\n<p>Label</p>");
        Assert.DoesNotContain(Scanner.Scan(page,1,[],new SolutionSymbols([types,page])),f=>f.Severity=="block");
        var mixed=page with {Text=page.Text+"\n<p>CbAlias000001.App</p>"};
        Assert.Contains(Scanner.Scan(mixed,1,[],new SolutionSymbols([types,mixed])),f=>f.Rule=="endpoint");
    }

    [Fact]
    public void RazorPropertyInitializerCanBeMaskedWithoutLosingTheComponent()
    {
        var page=new Item("Page.razor","text","@code { public string ApiKey {get; private set;} = \"SyntheticCanary\"; }");
        Assert.Contains(Scanner.Scan(page,1,[]),f=>f.Rule=="personal-or-secret");
        var clean=SourceRedaction.Apply(page,default,true);
        Assert.Contains("ApiKey",clean);
        Assert.DoesNotContain("SyntheticCanary",clean);
        Assert.DoesNotContain(Scanner.Scan(page with {Text=clean},1,[]),f=>f.Severity=="block");
    }

    [Fact]
    public void TrustedJwtConstructorPreservesRuntimeTokenCreation()
    {
        var file=new Item("Service.cs","text","using System.IdentityModel.Tokens.Jwt; class Service { void Run(string issuer,string audience) { var token = new JwtSecurityToken(issuer,audience); } }");
        Assert.DoesNotContain(Scanner.Scan(file,1,[]),f=>f.Severity=="block");
        var literal=file with {Text=file.Text.Replace("issuer,audience","\"SyntheticCanary\",audience")};
        Assert.Contains(Scanner.Scan(literal,1,[]),f=>f.Rule=="personal-or-secret");
        var shadow=file with {Text=file.Text.Replace("using System.IdentityModel.Tokens.Jwt;","class JwtSecurityToken { public JwtSecurityToken(string a,string b){} }")};
        Assert.Contains(Scanner.Scan(shadow,1,[]),f=>f.Rule=="personal-or-secret");
    }

    [Fact]
    public void BoundUriConstructorWithKindMasksTheWholeAddress()
    {
        var file=new Item("Service.cs","text","class Worker { System.Uri Address = new System.Uri(\"https://host.test/Canary\",System.UriKind.Absolute); }");
        var clean=SourceRedaction.Apply(file,default,true);
        Assert.DoesNotContain("Canary",clean);
        Assert.Contains("System.UriKind.Absolute",clean);
        Assert.DoesNotContain(Scanner.Scan(file with {Text=clean},1,[]),f=>f.Severity=="block");
        var unknown=file with {Text=file.Text.Replace("new System.Uri(","new Composer(")};
        var result=SourceRedaction.Apply(unknown,default,true);
        Assert.Contains(Scanner.Scan(unknown with {Text=result},1,[]),f=>f.Rule=="endpoint");
    }

    [Fact]
    public void SemanticInventoryRebindsAfterStubbedTypeDeclarations()
    {
        var definitions=new Item("Types.cs","text","namespace OrnekKent.App; public class Worker { string token = \"one\" + \"two\"; }");
        var use=new Item("Registration.cs","text","class Registry { OrnekKent.App.Worker field; }");
        var notes=new List<(string,string)>();
        var (book,copy)=Mask.Prepare(Source,"snapshot",new Rules(["OrnekKent"],new()),[definitions,use],
            stubBlocked:(reason,path)=>notes.Add((path,reason)));
        Assert.Equal(2,book.Files.Count(f=>f.Synthetic));
        Assert.Equal(2,notes.Count);
        Assert.All(copy,f=>Assert.Contains("CodeBleach omitted",f.Text));
    }

    [Fact]
    public void SolutionSemanticExportAndImportKeepCrossFileConstantsPrivate()
    {
        const string types="namespace OrnekKent.App; public class Worker {}";
        const string secret="public static class Values { public const string Code = \"SyntheticCanary\";\n public const int Limit = 20; }";
        const string registration="class Registry { OrnekKent.App.Worker field;\n string token = Values.Code; }";
        File.WriteAllText(Path.Combine(Source,"Types.cs"),types);
        File.WriteAllText(Path.Combine(Source,"Values.cs"),secret);
        File.WriteAllText(Path.Combine(Source,"Registration.cs"),registration);
        var inputs=Inventory.Read(Source);
        var context=new SolutionSymbols(inputs);
        var originals=inputs.ToDictionary(f=>f.Path,f=>Ledger.Hash(f.Bytes));
        var clean=inputs.Select(f=>f with {Text=SourceRedaction.Apply(f,default,true,context)}).ToList();
        var (book,masked)=Mask.Prepare(Source,"snapshot",Policy,clean,stubBlocked:(_,_)=>throw new InvalidDataException());
        Assert.DoesNotContain(book.Files,f=>f.Synthetic);
        Inventory.Stage(Source,State,Output,masked,_=>{},default);
        Transfer.Check(Output,book,Policy,default);
        Assert.All(masked,f=>Assert.DoesNotContain("SyntheticCanary",f.Text));
        File.WriteAllText(Path.Combine(Output,"NuGet.Config"),"generated");
        var generated=new Dictionary<string,string> {["NuGet.Config"]=Ledger.Hash("generated"u8.ToArray())};
        SolutionProof.WriteSessionMarker(Output,generated);
        var proof=SolutionProof.Capture(book,Policy,Output,State,originals,generated,default,true);
        string path=Path.Combine(Output,"Values.cs");
        File.WriteAllText(path,File.ReadAllText(path).Replace("Limit = 20","Limit = 30"));
        var change=Assert.Single(Import.Plan(proof,Policy,Output,State,default));
        Assert.Equal(secret.Replace("Limit = 20","Limit = 30"),System.Text.Encoding.UTF8.GetString(change.Content!));
        Assert.Equal(secret,File.ReadAllText(Path.Combine(Source,"Values.cs")));
        File.WriteAllText(path,File.ReadAllText(path).Replace("Code = \"\"","Code = \"ReturnedCanary\""));
        Assert.Throws<InvalidDataException>(()=>Import.Plan(proof,Policy,Output,State,default));
    }
}
