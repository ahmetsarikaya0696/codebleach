using System.Text.RegularExpressions;

namespace CodeBleach.Pilot;

internal static class SourcePatterns
{
    // Match the value at this exact operator, never the rest of the line.
    static Regex Pattern(string expression)=>new(@"\G[ \t]*"+expression,
        RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));

    static readonly Regex RequestToken=Pattern("""
        (?:\$\((?:'input\[name="?__RequestVerificationToken"?\]'|"input\[name='?__RequestVerificationToken'?\]")\)\.val\(\)|document\.querySelector\((?:'input\[name="?__RequestVerificationToken"?\]'|"input\[name='?__RequestVerificationToken'?\]")\)\??\.value|(?:get(?:AntiForgery|Antiforgery|RequestVerification|Csrf)Token|(?:\w+\.)?GetToken)\(\)|@?\w+\.RequestToken|(?:csrfToken|antiForgeryToken|requestVerificationToken|token))[ \t]*(?=[;,}])
        """);
    static readonly Regex Cancellation=Pattern("""
        (?:new\s+CancellationTokenSource\(\)|(?:_?[a-zA-Z_]\w*\??\.)+(?:Token|RequestAborted)|CancellationToken\.None|cancellationToken|ct)[ \t]*(?=[;,)}])
        """);
    static readonly Regex TokenRead=Pattern("""
        (?:(?:await\s+)?(?:[a-zA-Z_]\w*\??\.)*(?:(?:[Gg]et)?(?:[Vv]erification|[Aa]nti[Ff]orgery|[Rr]equestVerification|[Aa]ccess|[Rr]efresh|[Cc]srf|[Cc]ancellation|[Jj]wt)?[Tt]oken(?:Async)?)(?:\((?:[a-zA-Z_]\w*(?:\.\w+)*)?\))?|\$\(["']#__RequestVerificationToken["']\)\.val\(\))[ \t]*(?=[;,})])
        """);
    static readonly Regex PasswordRead=Pattern("""
        (?:(?:[a-zA-Z_]\w*\.)*(?:[Gg]etPassword|[Gg]eneratePassword|[Gg]etPasswordAsync)\(\)|\$\(["']#[a-zA-Z_]*[Pp]assword["']\)\.val\(\))[ \t]*(?=[;,})])
        """);

    static readonly Regex Validation=Pattern("""
        \{\s*(?:validators|notEmpty|required)\s*:\s*\{
        """);

    public static bool Runtime(string line,int op,string key,string extension)
    {
        if (extension is not (".cshtml" or ".razor" or ".js" or ".ts")) return false;
        if (key.EndsWith("token",StringComparison.OrdinalIgnoreCase))
        {
            if (RequestToken.IsMatch(line,op+1) || TokenRead.IsMatch(line,op+1)) return true;
            if ((extension is ".cshtml" or ".razor") && Cancellation.IsMatch(line,op+1)) return true;
        }
        return key.EndsWith("password",StringComparison.OrdinalIgnoreCase) &&
            (PasswordRead.IsMatch(line,op+1) || line[op]==':' && Validation.IsMatch(line,op+1));
    }
}
