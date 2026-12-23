using CodeBleach.Pilot;
using System.Text;

public partial class PilotTests
{
    [Fact]
    public void SnapshotAllowsOnlyProvenPackageChangesInScrubbedProjects()
    {
        const string original="""<Project><PropertyGroup><Company>PrivateExample</Company><TargetFramework>net10.0</TargetFramework></PropertyGroup><ItemGroup><PackageReference Include="Widgets" Version="1.0.0" /></ItemGroup></Project>""";
        var source=Path.Combine(Source,"OrnekKent.csproj");
        File.WriteAllText(source,original);
        var item=Assert.Single(Inventory.Read(Source));
        var clean=original.Replace("<Company>PrivateExample</Company>","");
        var (book,files)=Mask.Prepare(Source,"snapshot",Policy,[item with { Text=clean }]);
        Inventory.Stage(Source,State,Output,files,_=>{},default);
        var config=Path.Combine(Output,"NuGet.Config");
        File.WriteAllText(config,"generated");
        var generated=new Dictionary<string,string> { ["NuGet.Config"]=Ledger.Hash(File.ReadAllBytes(config)) };
        SolutionProof.WriteSessionMarker(Output,generated);
        var proof=SolutionProof.Capture(book,Policy,Output,State,
            new Dictionary<string,string> { [item.Path]=Ledger.Hash(item.Bytes) },
            generated,default,true);
        var project=Assert.Single(proof.Files);
        Assert.False(project.Synthetic);
        var returned=Path.Combine(Output,project.Mask);
        Assert.DoesNotContain("PrivateExample",File.ReadAllText(returned));
        Assert.Empty(Import.Plan(proof,Policy,Output,State,default));
        File.WriteAllText(returned,clean.Replace("1.0.0","2.0.0"));
        var change=Assert.Single(Import.Plan(proof,Policy,Output,State,default));
        Assert.Equal(original.Replace("1.0.0","2.0.0"),Encoding.UTF8.GetString(change.Content!));
        Assert.Equal(original,File.ReadAllText(source));
        File.WriteAllText(source,original.Replace("PrivateExample","LocalUpdate"));
        Assert.Throws<InvalidDataException>(()=>Import.Plan(proof,Policy,Output,State,default));
        File.WriteAllText(source,original);
        File.WriteAllText(returned,clean.Replace("</Project>","<Target Name=\"Custom\" /></Project>"));
        Assert.Throws<InvalidDataException>(()=>Import.Plan(proof,Policy,Output,State,default));
        File.Delete(returned);
        Assert.Throws<InvalidDataException>(()=>Import.Plan(proof,Policy,Output,State,default));
    }
}
