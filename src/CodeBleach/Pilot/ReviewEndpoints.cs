using System.Text.RegularExpressions;

namespace CodeBleach.Pilot;

internal static class ReviewEndpoints
{
    // Consume a complete static URI, including its credentials, query and fragment.
    // Skip templated, escaped or concatenated forms for the usual blocking checks.
    static readonly Regex Url=new("""
        (?<![\w+.-])(?:https?|ftp|wss?)://[a-z0-9][a-z0-9._~:/?#@!&%*=+,-]*(?=[\t \r\n<>"']|$)
        """,RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));

    // Consume the entire static token, including query strings. Whitespace
    // boundaries deliberately exclude template joins and adjacent credentials.
    static readonly Regex StaticAddress=new("""
        (?<!\S)(?:(?:(?:https?|ftp|wss?)://)?(?:(?:[\w-]+\.)+(?:com|net|org|tr|io|dev|local|internal|test|gov|edu|corp|lan|cloud|app|co|biz|info)|(?:\d{1,3}\.){3}\d{1,3}|localhost))(?::\d{1,5})?(?:[/?#][\w.~:/?#@!&%*=+,\-]*)?(?=\s|$)|(?<!\S):\d{2,5}(?=\s|$)
        """,RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));

    internal static string Prose(string value) =>
        StaticAddress.Replace(value,"REDACTED_ENDPOINT");

    internal static string Comment(string value)
    {
        int start=value.StartsWith("///",StringComparison.Ordinal) ? 3 : 2;
        int end=value.EndsWith("*/",StringComparison.Ordinal) ? value.Length-2 : value.Length;
        if (end<=start) return value;
        return value[..start]+Prose(Replace(value[start..end]))+value[end..];
    }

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
