using CodeBleach.Pilot;

public partial class PilotTests
{
    [Theory]
    [InlineData("View.cshtml","RequestVerificationToken: antiForgeryToken, ",false)]
    [InlineData("View.cshtml","RequestVerificationToken: form.csrfToken, ",false)]
    [InlineData("View.cshtml","RequestVerificationToken: verificationToken, ",false)]
    [InlineData("View.razor","var token = await service.GetAccessTokenAsync(ct);",false)]
    [InlineData("Form.js","var token = $('#__RequestVerificationToken').val();",false)]
    [InlineData("Form.js","var password = generatePassword();",false)]
    [InlineData("Worker.cs","var token = Request.Headers[\"Authorization\"];",false)]
    [InlineData("Worker.cs","var token = Request.Headers[\"privateExample\"];",true)]
    [InlineData("Form.js","var password = generatePassword('privateExample');",true)]
    [InlineData("Form.js","var token = getToken() + 'privateExample';",true)]
    [InlineData("View.cshtml","RequestVerificationToken: 'verificationToken', ",true)]
    [InlineData("View.razor","var token = await service.GetTokenAsync(\"example\");",true)]
    [InlineData("View.razor","var token = await service.GetTokenAsync(); var password = \"example\";",true)]
    public void OnlyRecognizedReadsPass(string path,string text,bool blocked) =>
        Assert.Equal(blocked,Scanner.Scan(new(path,"text",text),0,[]).Any(f=>f.Rule=="personal-or-secret"));
}
