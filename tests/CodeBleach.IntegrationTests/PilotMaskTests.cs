using CodeBleach.Pilot;

public partial class PilotTests
{
    static readonly Rules Policy = new(["OrnekKent","OK"], new() { ["ornekkent.test"]="node.invalid" });

    [Fact]
    public void ReversibleAndDeterministic()
    {
        var original = new Item("OrnekKent/OKView.razor","text","OrnekKent OK Bookkeeping https://ornekkent.test/{id}\r\n",true);
        var (record,files) = Mask.Prepare(Source,"commit",Policy,[original]);
        var mask = new Mask(record.Map);
        Assert.Equal(original.Text, mask.Decode(files[0].Text));
        Assert.Equal(original.Path, mask.Decode(files[0].Path));
        Assert.Contains("Bookkeeping https://node.invalid/{id}",files[0].Text);
        Assert.Equal(files, Mask.Prepare(Source,"commit",Policy,[original]).Files);
        Assert.Throws<InvalidDataException>(() => mask.Encode("CbAlias000001"));
        Assert.Throws<InvalidDataException>(() => mask.Decode("CbAlias999999"));
        Assert.Throws<InvalidDataException>(() => Mask.Prepare(Source,"commit",Policy,[original with {Text="Password=test"}]));
    }

    [Fact]
    public void VaultNeverFallsBackToPlaintext()
    {
        Directory.CreateDirectory(State);
        var ledger = Mask.Prepare(Source,"commit",Policy,[new("A.cs","text","OrnekKent")]).Record;
        if (!OperatingSystem.IsWindows())
        {
            Assert.Throws<PlatformNotSupportedException>(() => ledger.Save(State,Output));
            Assert.Empty(Directory.GetFiles(State));
            return;
        }
        ledger.Save(State,Output);
        Assert.Equal("commit",Ledger.Load(State,Output,Source,Policy).Commit);
        var other = Path.Combine(root,"other");
        File.Copy(Ledger.FileName(State,Output),Ledger.FileName(State,other));
        Assert.ThrowsAny<System.Security.Cryptography.CryptographicException>(()=>Ledger.Load(State,other,Source,Policy));
        Assert.ThrowsAny<System.Security.Cryptography.CryptographicException>(()=>Ledger.Load(State,Output,other,Policy));
        Assert.Throws<InvalidDataException>(()=>Ledger.Load(State,Output,Source,Policy with { Names=["changed"] }));
        File.WriteAllBytes(Ledger.FileName(State,Output),[1,2,3]);
        Assert.ThrowsAny<Exception>(() => Ledger.Load(State,Output,Source,Policy));
    }
}
