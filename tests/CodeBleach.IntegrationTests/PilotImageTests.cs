using CodeBleach.Pilot;
using static CodeBleach.Pilot.ProcessRunner;

public partial class PilotTests
{
    [Theory]
    [InlineData(".png")]
    [InlineData(".jpg")]
    [InlineData(".jpeg")]
    [InlineData(".webp")]
    [InlineData(".gif")]
    [InlineData(".ico")]
    [InlineData(".svg")]
    public void OnlyGeneratedImagesMayLeaveAndTheyCannotReturnEdited(string ext)
    {
        var name = "OrnekKent" + ext;
        var rules = Policy with { Images = [name] };
        Git(Source,"init","-q");
        File.WriteAllText(Path.Combine(Source,name),"private pixels");
        File.WriteAllText(Path.Combine(Source,"ignored.jpg"),"private pixels");
        CommitPilot();
        var (book,items)=Mask.Prepare(Source,CleanHead(Source),rules,Inventory.Read(Source));
        var image=Assert.Single(items);
        Assert.DoesNotContain("OrnekKent",image.Path);
        Inventory.Stage(Source,State,Output,items,p=>Transfer.Check(p,book,rules,default),default);
        RoundTrip.Verify(book,Output,rules,default);
        Assert.Empty(Import.Plan(book,rules,Output,State,default));
        var path=Path.Combine(Output,image.Path);
        File.WriteAllText(path,"changed");
        Assert.Throws<InvalidDataException>(()=>Import.Plan(book,rules,Output,State,default));
        File.Delete(path);
        Assert.Throws<InvalidDataException>(()=>Import.Plan(book,rules,Output,State,default));
        Assert.Equal("private pixels",File.ReadAllText(Path.Combine(Source,name)));
    }
}
