using System.Text.RegularExpressions;
using System.Xml;

namespace CodeBleach.Pilot;

// A scan-only view. The original bytes remain authoritative for masking, hashes,
// dictionary checks, secret detection, package processing and the exported file.
internal static class PackageIdentityView
{
    static readonly Regex Attribute=new("""
        \G(?:Include|Update|Remove)\s*=\s*(?<quote>["'])(?<id>[A-Za-z0-9_][A-Za-z0-9_.-]{0,99})\k<quote>
        """,RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
    static readonly Regex Token=new(@"^[A-Za-z0-9_]+(?:[.-][A-Za-z0-9_]+)*$",
        RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));

    public static string[]? AddressLines(string text)
    {
        if (!text.Contains("Package",StringComparison.Ordinal)) return null;
        var starts=new List<int>{0};
        for (int i=0;i<text.Length;i++)
        {
            if (text[i]=='\r' && i+1<text.Length && text[i+1]=='\n') i++;
            if (text[i] is '\n' or '\r') starts.Add(i+1);
        }
        char[]? view=null;
        try
        {
            using var xml=XmlReader.Create(new StringReader(text),new XmlReaderSettings
            {
                DtdProcessing=DtdProcessing.Prohibit, XmlResolver=null, MaxCharactersInDocument=4194304
            });
            int group=-1;
            string ns="";
            while (xml.Read())
            {
                if (xml.NodeType==XmlNodeType.EndElement && xml.Depth==group) group=-1;
                if (xml.NodeType!=XmlNodeType.Element) continue;
                if (xml.Depth==0)
                {
                    if (xml.LocalName!="Project" || xml.NamespaceURI is not ("" or "http://schemas.microsoft.com/developer/msbuild/2003"))
                        return null;
                    ns=xml.NamespaceURI;
                }
                if (xml.NamespaceURI!=ns) continue;
                if (xml.LocalName=="ItemGroup" && !xml.IsEmptyElement) group=xml.Depth;
                if (group<0 || xml.Depth!=group+1 ||
                    xml.LocalName is not ("PackageReference" or "PackageVersion" or "GlobalPackageReference" or "PackageDownload")) continue;
                while (xml.MoveToNextAttribute())
                {
                    if (xml.Name is not ("Include" or "Update" or "Remove")) continue;
                    var info=(IXmlLineInfo)xml;
                    if (!info.HasLineInfo() || info.LineNumber<1 || info.LineNumber>starts.Count) continue;
                    int start=starts[info.LineNumber-1]+info.LinePosition-1;
                    if ((uint)start>=text.Length) continue;
                    var id=Attribute.Match(text,start).Groups["id"];
                    if (!id.Success || id.Value!=xml.Value || !Token.IsMatch(id.Value) ||
                        !id.Value.Any(char.IsAsciiLetter)) continue;
                    // Replace only separators in the exact XML value. Preserve positions,
                    // numeric address checks and the rest of the line, including comments.
                    view??=text.ToCharArray();
                    for (int i=id.Index;i<id.Index+id.Length;i++)
                        if (view[i]=='.' && !(char.IsAsciiDigit(view[i-1]) && char.IsAsciiDigit(view[i+1])))
                            view[i]='_';
                }
                xml.MoveToElement();
            }
        }
        catch (XmlException) { return null; }
        return view==null ? null : new string(view).Split('\n');
    }
}
