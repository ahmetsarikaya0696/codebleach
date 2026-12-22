using CodeBleach.Pilot;
using static CodeBleach.Pilot.ProcessRunner;

public partial class PilotTests
{
    [Fact]
    public void ChangedIgnoredDirectoryFailsVerificationEvenWithCleanGitStatus()
    {
        var ignored = Directory.CreateDirectory(Path.Combine(Source,"obj","inner")).FullName;
        var path = Path.Combine(ignored,"cache.txt");
        File.WriteAllText(Path.Combine(Source,".gitignore"),"obj/\n");
        File.WriteAllText(path,"original");
        var book = StartPilot("OrnekKent");
        RoundTrip.Verify(book,Output,Policy,default);
        File.WriteAllText(path,"changed");
        Assert.Equal(book.Commit,CleanHead(Source));
        Assert.Throws<InvalidDataException>(()=>RoundTrip.Verify(book,Output,Policy,default));
        File.WriteAllText(path,"original");
        RoundTrip.Verify(book,Output,Policy,default);
        Directory.CreateDirectory(Path.Combine(ignored,"added"));
        Assert.Throws<InvalidDataException>(()=>RoundTrip.Verify(book,Output,Policy,default));
    }

    [Fact]
    public void ProtectedConfigurationCannotBeReplacedOrRemovedByTheReturnedTree()
    {
        var book = StartPilot("https://ornekkent.test/items");
        var path = Path.Combine(Output,book.Files[0].Mask);
        File.WriteAllText(path,"different");
        Assert.Throws<InvalidDataException>(()=>Import.Plan(book,Policy,Output,State,default));
        File.Delete(path);
        Assert.Throws<InvalidDataException>(()=>Import.Plan(book,Policy,Output,State,default));
    }
}
