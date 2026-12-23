using CodeBleach.Pilot;

public partial class PilotTests
{
    [Theory]
    [InlineData("a.cs","class Worker {\r\n string token = store[\"PrivateExample\"]; }","indexer")]
    [InlineData("a.cs","var password = \"PrivateExample\" + other;","binary")]
    [InlineData("a.cs","// token=PrivateExample","comment-or-trivia")]
    [InlineData("a.cshtml","const token = $('#PrivateExample').val();","jquery")]
    [InlineData("a.js","const obj = {password: {PrivateExample: true}};","object")]
    [InlineData("a.razor","var token = await PrivateExample();","await")]
    [InlineData("a.js","var token = 'PrivateExample';","quoted")]
    [InlineData("a.ps1","$server = $PrivateExample","variable-or-template")]
    public void ReportsFixedMatchShapeAndStillBlocks(string path,string code,string expected)
    {
        var shapes=new List<string>();
        Assert.Throws<InvalidDataException>(()=>Mask.Prepare(Source,"local",new Rules(["Acme"],new()),
            [new Item(path,"text",code)],report:(_,_,_)=>{},shape:shapes.Add));
        Assert.Equal(expected,Assert.Single(shapes));
    }
}
