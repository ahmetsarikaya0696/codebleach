using CodeBleach.Pilot;
using Microsoft.CodeAnalysis.CSharp.Syntax;

public partial class PilotTests
{
    [Theory]
    [InlineData("string[] hosts = [\"192.0.2.1\", \"edge.test\"];")]
    [InlineData("string[] hosts; hosts = [\"192.0.2.1\", \"edge.test\"];")]
    [InlineData("List<string> hosts = [\"192.0.2.1\", \"edge.test\"];")]
    [InlineData("HashSet<string> hosts = [\"192.0.2.1\", \"edge.test\"];")]
    [InlineData("IReadOnlyList<string> hosts = [\"192.0.2.1\", \"edge.test\"];")]
    [InlineData("System.Action<C> setup = options => options.Hosts = [\"192.0.2.1\", \"edge.test\"];")]
    [InlineData("string[] hosts; hosts = new[] { \"192.0.2.1\", \"edge.test\" };")]
    [InlineData("var hosts = new List<string> { \"192.0.2.1\", \"edge.test\" };")]
    [InlineData("HashSet<string> hosts = new() { \"192.0.2.1\", \"edge.test\" };")]
    [InlineData("var hosts = new List<string>(); hosts.AddRange([\"192.0.2.1\", \"edge.test\"]);")]
    [InlineData("var hosts = new List<string>(); hosts.InsertRange(0, [\"192.0.2.1\", \"edge.test\"]);")]
    [InlineData("var hosts = new HashSet<string>(); hosts.UnionWith([\"192.0.2.1\", \"edge.test\"]);")]
    public void Pilot27ReplacesAllStaticEndpointsInIndependentCollections(string body)
    {
        var file=new Item("Host.cs","text","using System.Collections.Generic; class C { string[] Hosts {get;set;} void Run() { "+body+" } }");
        var masked=file with { Text=SourceRedaction.Apply(file,default,true) };
        Assert.Equal(file.Text.Replace("192.0.2.1","[::]").Replace("edge.test","redacted.invalid"),masked.Text);
        Assert.DoesNotContain(Scanner.Scan(masked,1,[]),f=>f.Severity=="block");
        Assert.Equal(masked.Text,SourceRedaction.Apply(masked,default,true));
    }

    [Theory]
    [InlineData("System.Net.IPAddress.TryParse(\"192.0.2.1\", out var value);")]
    [InlineData("System.Uri.TryCreate(\"https://edge.test/Canary?data=1\",System.UriKind.Absolute,out var value);")]
    [InlineData("string.CompareOrdinal(input, \"edge.test\");")]
    [InlineData("input.Contains(\"edge.test\",System.StringComparison.Ordinal);")]
    [InlineData("var hosts = new System.Collections.Generic.List<string>(); hosts.Insert(0, \"192.0.2.1\");")]
    public void Pilot27RecognizesBoundNonComposingCalls(string body)
    {
        var file=new Item("Service.cs","text","class C { void Run(string input) { "+body+" } }");
        var masked=file with {Text=SourceRedaction.Apply(file,default,true)};
        Assert.NotEqual(file.Text,masked.Text);
        Assert.DoesNotContain("Canary",masked.Text);
        Assert.DoesNotContain(Scanner.Scan(masked,1,[]),f=>f.Severity=="block");
    }

    [Theory]
    [InlineData("string[] hosts = [\"edge.test\", \"Canary\"];")]
    [InlineData("string[] hosts = [\"edge.test\", ..more];")]
    [InlineData("string[] hosts = [\"edge.test\", root + \"Canary\"];")]
    [InlineData("var hosts = new System.Collections.Generic.List<string> { \"edge.test\", \"Canary\" };")]
    [InlineData("var hosts = new Builder { \"edge.test\" };")]
    [InlineData("Unknown hosts = [\"edge.test\"];")]
    [InlineData("object[] hosts = [\"edge.test\"];")]
    [InlineData("string[] hosts; System.Func<string[]> deferred = () => hosts = [\"edge.test\"];")]
    [InlineData("var url = Compose([\"edge.test\"], \"Canary\");")]
    [InlineData("var url = string.Concat([\"edge.test\", \"other.test\"]);")]
    [InlineData("var url = string.Join(\"Canary\", new[] { \"edge.test\", \"other.test\" });")]
    [InlineData("var url = new System.UriBuilder(\"https\", \"edge.test\", 443, \"Canary\");")]
    [InlineData("System.Uri.TryCreate(root, \"edge.test\", out var value);")]
    [InlineData("System.Uri.TryCreate(\"edge.test\", C.Absolute, out var value);")]
    [InlineData("Helpers.TryParse(\"edge.test\", out var value);")]
    [InlineData("Helpers.AddRange([\"edge.test\"]);")]
    public void Pilot27RejectsUnknownComposersMixedValuesAndSpreadElements(string statement)
    {
        var file=new Item("Worker.cs","text","class C { static System.UriKind Absolute; void Run(System.Uri root, string[] more) { "+statement+" } }");
        var masked=file with {Text=SourceRedaction.Apply(file,default,true)};
        Assert.Contains(Scanner.Scan(masked,1,[]),f=>f.Rule=="endpoint" && f.Severity=="block");
    }

    [Fact]
    public void Pilot27CollectionExpressionRejectsCustomBuilderHidingAdd()
    {
        var file=new Item("Worker.cs","text","""
            using System.Collections.Generic;
            class Builder : List<string>
            {
                public new void Add(string host) => base.Add(host + "/Canary");
            }
            class C { Builder hosts = ["edge.test"]; }
            """);
        var masked=file with {Text=SourceRedaction.Apply(file,default,true)};
        Assert.Contains("edge.test",masked.Text);
        Assert.Contains(Scanner.Scan(masked,1,[]),f=>f.Rule=="endpoint" && f.Severity=="block");
    }

    [Fact]
    public void Pilot27CollectionProofDoesNotCrossModelBoundaries()
    {
        var file=new Item("Host/Settings.cs","text","class C { List<string> hosts = new List<string> { \"edge.test\" }; }");
        var project=new Item("Host/Host.csproj","text","""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
              </PropertyGroup>
            </Project>
            """);
        var symbols=new SolutionSymbols([project,file]);
        var model=symbols.Bind(file)!;
        var literal=Assert.Single(model.SyntaxTree.GetRoot().DescendantNodes().OfType<LiteralExpressionSyntax>());
        Assert.False(EndpointExpressions.CanReplace(literal));
        Assert.True(EndpointExpressions.CanReplace(literal,model));
        Assert.False(EndpointExpressions.CanReplace(literal,CSharpSemantics.Bind(model.SyntaxTree)));
        Assert.False(EndpointExpressions.CanReplace(literal));
        Assert.DoesNotContain("edge.test",SourceRedaction.Apply(file,default,true,symbols));
    }

    [Fact]
    public void Pilot27CollectionRoundTripKeepsDistinctAddressesAndRejectsRewrittenMask()
    {
        string items=string.Join(", ",Enumerable.Range(1,180).Select(i=>$"\"192.0.2.{i}\""));
        var file=new Item("Hosts.cs","text","class C { string[] hosts = ["+items+"]; int limit = 20; }",true);
        var masked=file with {Text=SourceRedaction.Apply(file,default,true)};
        Assert.DoesNotContain("192.0.2.",masked.Text);
        var returned=masked with {Text=masked.Text.Replace("limit = 20","limit = 30")};
        Assert.Equal((file with { Text=file.Text.Replace("limit = 20","limit = 30") }).Bytes,
            SnapshotMerge.Merge(file.Bytes,masked.Bytes,returned.Bytes,file.Path,true));
        var altered=returned with {Text=returned.Text.Replace("[::]","changed")};
        Assert.Throws<InvalidDataException>(()=>SnapshotMerge.Merge(file.Bytes,masked.Bytes,altered.Bytes,file.Path,true));
    }
}
