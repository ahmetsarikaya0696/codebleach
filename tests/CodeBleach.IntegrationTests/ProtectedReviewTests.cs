using CodeBleach.Pilot;
using CodeBleach.Solutions;
using static CodeBleach.Pilot.ProcessRunner;

public partial class PilotTests
{
    [Fact]
    public void PartialReviewLocksBothAuditsAndRedactionsButRestoresGitEdits()
    {
        Git(Source,"init","-q");
        Git(Source,"config","core.autocrlf","false");
        var originals=new Dictionary<string,string>
        {
            ["OrnekKent.cs"]="class OrnekKent {}",
            ["Empty.cs"]="var token = \"Canary\" + \"suffix\";",
            ["Filtered.cs"]="class A { string password = \"PrivateExample\"; }",
            ["Final.cs"]="class B {}",
            ["Excluded.txt"]="kept in original"
        };
        foreach (var (path,text) in originals) File.WriteAllText(Path.Combine(Source,path),text);
        CommitPilot();
        var head=CleanHead(Source);
        var input=Inventory.Read(Source).Where(x=>x.Decision=="text" && x.Path!="Excluded.txt").ToList();
        var filtered=input.Single(x=>x.Path=="Filtered.cs");
        input[input.IndexOf(filtered)]=filtered with { Text=SourceRedaction.Apply(filtered,default) };
        var (book,files)=Mask.Prepare(Source,head,Policy,input,stubBlocked:(_,_)=>{});
        Inventory.Stage(Source,State,Output,files,_=>{},default);
        var hashes=book.Files.ToDictionary(x=>x.Mask,x=>x.ExportHash);
        SolutionAudit.ReviewFindings(Output,new() { ["Final.cs"]=1 },book,Policy,hashes,
            (_,_)=>{},(_,_,_)=>throw new InvalidDataException(),default);
        File.WriteAllText(Path.Combine(Output,"NuGet.Config"),"generated");
        var proof=SolutionProof.Capture(book,Policy,Output,State,
            new Dictionary<string,string> { [filtered.Path]=Ledger.Hash(filtered.Bytes) },
            new() { ["NuGet.Config"]=Ledger.Hash(File.ReadAllBytes(Path.Combine(Output,"NuGet.Config"))) },default);
        Assert.Equal(3,proof.Files.Count(f=>f.Synthetic));
        Git(Output,"init","-q");
        Git(Output,"config","core.autocrlf","false");
        Git(Output,"add","-f",".");
        Git(Output,"-c","user.name=Pilot","-c","user.email=test@example.test","commit","-qm","masked");
        foreach (var locked in proof.Files.Where(f=>f.Synthetic))
        {
            var path=Path.Combine(Output,locked.Mask);
            var bytes=File.ReadAllBytes(path);
            File.AppendAllText(path," // modification");
            Assert.Throws<InvalidDataException>(()=>Import.Plan(proof,Policy,Output,State,default));
            File.Delete(path);
            Assert.Throws<InvalidDataException>(()=>Import.Plan(proof,Policy,Output,State,default));
            File.WriteAllBytes(path,bytes);
        }
        File.AppendAllText(Path.Combine(Output,proof.Map["OrnekKent"]+".cs")," // edited");
        var changes=Import.Plan(proof,Policy,Output,State,default);
        Assert.Equal("OrnekKent.cs",Assert.Single(changes).Path);
        var review=Path.Combine(root,"review");
        Import.Apply(Source,head,review,changes,default);
        foreach (var (path,text) in originals)
        {
            Assert.Equal(text,File.ReadAllText(Path.Combine(Source,path)));
            Assert.Equal(path=="OrnekKent.cs" ? text+" // edited" : text,File.ReadAllText(Path.Combine(review,path)));
        }
    }
}
