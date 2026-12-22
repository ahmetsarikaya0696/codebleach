using System.IO.Compression;
using CodeBleach.Pilot;
using CodeBleach.Solutions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

public sealed class PackageMetadataTests : IDisposable
{
    readonly string root=Directory.CreateTempSubdirectory().FullName;
    public void Dispose()=>Directory.Delete(root,true);

    string Repack(string declaration)
    {
        const string definitions="""
            using System;
            [AttributeUsage(AttributeTargets.All)]
            public sealed class NoteAttribute(string message) : Attribute
            {
                public string Message => message;
                public string[] Labels { get; set; }
            }

            """;
        var compilation=CSharpCompilation.Create("OrnekKent.Library",
            [CSharpSyntaxTree.ParseText(definitions+declaration)],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var dll=new MemoryStream();
        var emit=compilation.Emit(dll);
        Assert.True(emit.Success,string.Join(Environment.NewLine,emit.Diagnostics));
        var path=Path.Combine(root,"package.nupkg");
        using (var archive=ZipFile.Open(path,ZipArchiveMode.Create))
        {
            using var entry=archive.CreateEntry("lib/net10.0/OrnekKent.Library.dll").Open();
            entry.Write(dll.ToArray());
        }
        var package=new LocalPackage("OrnekKent.Library",new NuGet.Versioning.NuGetVersion(1,0,0),path,null);
        var rules=new Rules(["OrnekKent"],new());
        var mask=new Mask(new() { ["OrnekKent"]="CbAlias000001" });
        return ManagedPackage.Write(package,root,mask,rules,default);
    }

    [Theory]
    [InlineData("""[Note("hr@example.test")] public class Record {}""")]
    [InlineData("""[Note("ok", Labels=new[] {"plain","https://internal.test"})] public class Record {}""")]
    [InlineData("""public interface IClient { void Send([Note("Password=example")] string name); }""")]
    [InlineData("""public interface IClient { void Send(string address="https://internal.test"); }""")]
    public void RejectsSensitiveValuesOutsideMethodBodies(string declaration)
    {
        Assert.Throws<InvalidDataException>(()=>Repack(declaration));
    }

    [Fact]
    public void KeepsSafeAttributesAndRewritesOptionalStringDefaults()
    {
        var path=Repack("""[Note("ok", Labels=new[] {"a","b"})] public interface IClient { void Send(string name="OrnekKent"); }""");
        using var archive=ZipFile.OpenRead(path);
        using var entry=archive.Entries.Single(e=>e.FullName.EndsWith(".dll")).Open();
        using var dll=new MemoryStream();
        entry.CopyTo(dll);
        dll.Position=0;
        using var module=Mono.Cecil.ModuleDefinition.ReadModule(dll);
        var client=module.GetType("IClient");
        Assert.Contains(client.CustomAttributes,a=>a.AttributeType.Name=="NoteAttribute");
        Assert.Equal("CbAlias000001",client.Methods.Single().Parameters.Single().Constant);
    }
}
