using System.Text.RegularExpressions;

namespace CodeBleach.Pilot;

internal static class ReviewEndpoints
{
    // Consume a complete static URI, including its credentials, query and fragment.
    // Skip templated, escaped or concatenated forms for the usual blocking checks.
    static readonly Regex Url=new("""
        (?<![\w+.-])(?:https?|ftp|wss?)://[a-z0-9][a-z0-9._~:/?#@!&%*=+,-]*(?=[\t \r\n<>"']|$)
        """,RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));

    public static string Replace(string text)=>Url.Replace(text,m=>
    {
        int end=m.Index+m.Length;
        if (end<text.Length && text[end] is '"' or '\'')
        {
            var tail=text.AsSpan(end+1).TrimStart();
            if (tail.StartsWith("+")) return m.Value;
        }
        return "https://redacted.invalid/";
    });
}
