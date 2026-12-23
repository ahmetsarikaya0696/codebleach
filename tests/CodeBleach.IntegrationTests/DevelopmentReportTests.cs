using System.Text.Json;
using CodeBleach.Pilot;

public partial class PilotTests
{
    [Fact]
    public void ReadinessCountsGeneratedAndLockedFilesWithoutExposingSource()
    {
        var book=SnapshotFixture();
        var info=new ExportNotes(true,1499,2,new(){["Locked.cs"]="token-assignment"}) {Details=new(){["Locked.cs"]=new("before-name-mapping","binary",1)}};
        book=book with {Solution=book.Solution! with {Notes=info}};
        book=JsonSerializer.Deserialize<Ledger>(JsonSerializer.Serialize(book))!;
        string summary=DevelopmentReport.Create(book,Output,false,default);
        Assert.DoesNotContain("Locked.cs",summary);
        Assert.DoesNotContain("CbAlias",summary);
        using var data=JsonDocument.Parse(summary);
        var row=data.RootElement;
        Assert.True(row.GetProperty("skippedLocalNuget").GetBoolean());
        Assert.Equal(1499,row.GetProperty("autoExcluded").GetInt32());
        Assert.Equal(1,row.GetProperty("constrained").GetInt32());
        Assert.Equal(1,row.GetProperty("editable").GetInt32());
        Assert.Equal(3,row.GetProperty("locked").GetInt32());
        Assert.Equal(2,row.GetProperty("generated").GetInt32());
        Assert.False(row.GetProperty("buildVerified").GetBoolean());
        File.AppendAllText(Path.Combine(Output,"Ignored.cs")," // edit");
        File.WriteAllText(Path.Combine(Output,"Unexpected.cs"),"class Added {}");
        var detailed=DevelopmentReport.Create(book,Output,true,default);
        Assert.Contains("token-assignment",detailed);
        Assert.Contains("before-name-mapping",detailed);
        Assert.Contains("\"shape\":\"binary\"",detailed);
        Assert.DoesNotContain("before-name-mapping",summary);
        Assert.Contains("protected-values",detailed);
        Assert.Contains("CbAlias",detailed);
        Assert.Contains("\"modified\":1",detailed);
        Assert.Contains("\"untracked\":1",detailed);
        foreach (var value in new[]{Source,"OrnekKent","PrivateExample","Unexpected.cs",book.RulesHash})
            Assert.DoesNotContain(value,detailed);
    }

    [Fact]
    public void ReadinessNeverApprovesTamperedSessionOrLockedBytes()
    {
        var book=SnapshotFixture();
        File.AppendAllText(Path.Combine(Output,"Locked.cs")," // edit");
        Assert.Throws<InvalidDataException>(()=>DevelopmentReport.Create(book,Output,false,default));
        File.Delete(Path.Combine(Output,SolutionProof.SessionFile));
        var failure=Assert.Throws<InvalidDataException>(()=>DevelopmentReport.Create(book,Output,true,default));
        Assert.Equal("SESSION_MARKER_MISSING",failure.Data["InventoryReason"]);
    }

    [Fact]
    public void ReadinessModesMatchTheCombinedUsbRehearsal()
    {
        const string project="<Project><PropertyGroup><Company>FixtureCompany</Company><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>";
        const string worker="class Worker {\n string password = \"PrivateExample\"; int Value => 1;\n int Local => 2;\n}";
        const string page="""<a href="host.test/Probe">Label</a>""";
        File.WriteAllText(Path.Combine(Source,"Web.csproj"),project);
        File.WriteAllText(Path.Combine(Source,"Worker.cs"),worker);
        File.WriteAllText(Path.Combine(Source,"Page.razor"),page);
        var incoming=Inventory.Read(Source).ToList();
        var originals=incoming.ToDictionary(f=>f.Path,f=>Ledger.Hash(f.Bytes));
        var inputs=incoming.Select(f=>f with { Text=f.Path=="Web.csproj" ?
            f.Text.Replace("<Company>FixtureCompany</Company>","") : SourceRedaction.Apply(f,default,true) });
        var (book,files)=Mask.Prepare(Source,"snapshot",Policy,[..inputs]);
        Inventory.Stage(Source,State,Output,files,_=>{},default);
        File.WriteAllText(Path.Combine(Output,"NuGet.Config"),"generated");
        var generated=new Dictionary<string,string> { ["NuGet.Config"]=Ledger.Hash("generated"u8.ToArray()) };
        SolutionProof.WriteSessionMarker(Output,generated);
        var proof=SolutionProof.Capture(book,Policy,Output,State,originals,generated,default,true);
        using var report=JsonDocument.Parse(DevelopmentReport.Create(proof,Output,true,default));
        var modes=report.RootElement.GetProperty("modes");
        foreach (var key in new[]{"protected-values","protected-lines","package-reference-only"})
            Assert.Equal(1,modes.GetProperty(key).GetInt32());
        Assert.DoesNotContain("Probe",File.ReadAllText(Path.Combine(Output,"Page.razor")));
        var cs=Path.Combine(Output,"Worker.cs");
        File.WriteAllText(cs,File.ReadAllText(cs).Replace("Value => 1","Value => 9"));
        var proj=Path.Combine(Output,"Web.csproj");
        File.WriteAllText(proj,File.ReadAllText(proj).Replace("</Project>",
            """<ItemGroup><PackageReference Include="Widgets" Version="1.0.0" /></ItemGroup></Project>"""));
        File.WriteAllText(Path.Combine(Source,"Worker.cs"),worker.Replace("Local => 2","Local => 7"));
        var changes=Import.Plan(proof,Policy,Output,State,default);
        Assert.Equal(2,changes.Count);
        var review=Path.Combine(root,"review");
        LocalSnapshot.Apply(Source,review,changes,default);
        var restored=File.ReadAllText(Path.Combine(review,"Web.csproj"));
        Assert.Contains("FixtureCompany",restored);
        Assert.Contains("Widgets",restored);
        Assert.Equal(project,File.ReadAllText(Path.Combine(Source,"Web.csproj")));
        Assert.Equal(page,File.ReadAllText(Path.Combine(review,"Page.razor")));
        Assert.Equal(worker.Replace("Value => 1","Value => 9").Replace("Local => 2","Local => 7"),
            File.ReadAllText(Path.Combine(review,"Worker.cs")));
    }
}
