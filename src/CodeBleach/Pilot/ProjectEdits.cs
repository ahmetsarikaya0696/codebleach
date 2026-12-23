using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using NuGet.Versioning;

namespace CodeBleach.Pilot;

// Only literal PackageReference additions and version bumps can cross a scrubbed
// project boundary. Never load MSBuild, resolve imports or evaluate properties.
internal static class ProjectEdits
{
    static readonly HashSet<string> PrivateProperties=new(StringComparer.OrdinalIgnoreCase)
    {
        "Authors","Company","Copyright","RepositoryUrl","PackageProjectUrl","RepositoryCommit","RepositoryBranch",
        "PackageReleaseNotes","UserSecretsId","Product","Description","PackageTags","PackageIconUrl","PackageOutputPath",
        "RestoreSources","RestoreAdditionalProjectSources","RestorePackagesPath","RestoreConfigFile","RestoreFallbackFolders",
        "ApiBaseUrl","ServiceUrl","PublishUrl","ApplicationUrl","PackageSourceUrl","DocumentationUrl","BaseAddress",
        "ServerUrl","ServiceEndpoint"
    };

    internal static bool IsPrivateMetadata(XElement element) =>
        element.Parent?.Name.LocalName.Equals("PropertyGroup",StringComparison.OrdinalIgnoreCase)==true &&
        PrivateProperties.Contains(element.Name.LocalName);

    static readonly UTF8Encoding Utf8=new(false,true);
    static readonly Regex PackageId=new(@"\A[A-Za-z0-9_]+(?:[.-][A-Za-z0-9_]+)*\z",RegexOptions.NonBacktracking);
    static readonly Regex Version=new(@"\A[0-9]+(?:\.[0-9]+){1,3}(?:-[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)*)?\z",
        RegexOptions.NonBacktracking);

    static bool Simple(XElement reference) =>
        reference.Parent is { HasAttributes:false } && !reference.Nodes().Any() &&
        reference.Attributes().Count()==2 &&
        (string?)reference.Attribute("Include") is { Length: >0 and <=100 } id && PackageId.IsMatch(id) &&
        (string?)reference.Attribute("Version") is { Length: >0 and <=128 } version &&
        Version.IsMatch(version) && NuGetVersion.TryParse(version,out _);

    // Keep the private original byte-for-byte apart from the validated edits.
    // Reserializing the original could change entities, comments, EOLs or a BOM.
    sealed class Project
    {
        public readonly string Text;
        public readonly XDocument Document;
        public readonly List<int> GroupEnds=[];
        public readonly int End;
        readonly List<int> starts=[0];

        int Offset(IXmlLineInfo line) => starts[line.LineNumber-1]+line.LinePosition-1;

        public int LiteralOffset(XAttribute attribute)
        {
            int quote=Text.IndexOfAny(['\'','"'],Offset(attribute));
            if (quote<0 || !Text.AsSpan(quote+1).StartsWith(attribute.Value,StringComparison.Ordinal) ||
                Text[quote+1+attribute.Value.Length]!=Text[quote])
                throw new InvalidDataException();
            return quote+1;
        }

        public Project(byte[] bytes)
        {
            if (bytes.Length>4194304) throw new InvalidDataException();
            Text=Utf8.GetString(bytes.AsSpan(bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? 3 : 0));
            for (int i=0;i<Text.Length;i++)
            {
                if (Text[i]=='\r' && i+1<Text.Length && Text[i+1]=='\n') i++;
                if (Text[i] is '\r' or '\n') starts.Add(i+1);
            }
            XmlReader Open()=>XmlReader.Create(new StringReader(Text),new XmlReaderSettings
            {
                DtdProcessing=DtdProcessing.Prohibit, XmlResolver=null, MaxCharactersInDocument=4194304
            });
            // Bound depth before comparison and record explicit group end tags.
            using (var xml=Open())
            while (xml.Read())
            {
                if (xml.Depth>64 || xml.NodeType==XmlNodeType.ProcessingInstruction ||
                    xml.NamespaceURI.Length!=0) throw new InvalidDataException();
                if (xml.NodeType==XmlNodeType.EndElement)
                {
                    int end=Offset((IXmlLineInfo)xml)-2;
                    if (xml.Depth==0) End=end;
                    if (xml.Depth==1 && xml.Name=="ItemGroup") GroupEnds.Add(end);
                }
                else if (xml.Depth==1 && xml.IsEmptyElement && xml.Name=="ItemGroup") GroupEnds.Add(-1);
            }
            using var reader=Open();
            Document=XDocument.Load(reader,LoadOptions.PreserveWhitespace|LoadOptions.SetLineInfo);
            if (Document.Root?.Name!="Project" || End<=0 ||
                Document.Declaration?.Encoding is string encoding && !encoding.Equals("utf-8",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException();
            // Ignore indentation between structural elements only.
            Document.DescendantNodes().OfType<XText>().Where(t=>t.NodeType==XmlNodeType.Text &&
                t.Parent?.Name.LocalName is "Project" or "ItemGroup" or "PropertyGroup" &&
                t.Value.AsSpan().IndexOfAnyExcept(" \t\r\n")<0).Remove();
            foreach (var group in Document.Root.Elements().Where(e=>e.Name.LocalName is "ItemGroup" or "PropertyGroup"))
                if (!group.Nodes().Any()) group.RemoveNodes();
        }

        public XDocument Scrub()
        {
            var settings=Document.Descendants().Where(IsPrivateMetadata).ToArray();
            if (settings.Length==0 || settings.Any(s=>s.Parent!.Parent!=Document.Root || s.HasElements))
                throw new InvalidDataException();
            settings.Remove();
            return Document;
        }
    }

    static Project Verify(byte[] original,Project scrubbed)
    {
        var source=new Project(original);
        if (!XNode.DeepEquals(source.Scrub(),scrubbed.Document)) throw new InvalidDataException();
        return source;
    }

    static bool Invalid(Exception e)=>e is InvalidDataException or XmlException or ArgumentException;

    internal static bool CanRestore(byte[] original,byte[] scrubbed)
    {
        try { return Restore(original,scrubbed,scrubbed,"").AsSpan().SequenceEqual(original); }
        catch (Exception e) when (Invalid(e)) { return false; }
    }

    internal static byte[] Restore(byte[] original,byte[] scrubbed,byte[] returned,string path)
    {
        try
        {
            var baseline=new Project(scrubbed);
            var source=Verify(original,baseline);
            var incoming=new Project(returned);
            if (incoming.Document.Declaration?.ToString()!=baseline.Document.Declaration?.ToString())
                throw new InvalidDataException();
            var existing=source.Document.Descendants("PackageReference")
                .Where(e=>e.Attribute("Include")!=null)
                .ToLookup(e=>e.Attribute("Include")!.Value,StringComparer.OrdinalIgnoreCase);
            var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var edits=new List<(int Start,int Length,string Text)>();
            var eol=source.Text.Contains("\r\n",StringComparison.Ordinal) ? "\r\n" : "\n";
            int index=0;
            foreach (var group in incoming.Document.Root!.Elements("ItemGroup"))
            {
                var added=new StringBuilder();
                foreach (var item in group.Elements("PackageReference").Where(Simple))
                {
                    incoming.LiteralOffset(item.Attribute("Include")!);
                    incoming.LiteralOffset(item.Attribute("Version")!);
                    var id=item.Attribute("Include")!.Value;
                    var version=item.Attribute("Version")!.Value;
                    if (!seen.Add(id)) throw new InvalidDataException();
                    var matches=existing[id].Take(2).ToArray();
                    if (matches.Length==0)
                    {
                        added.Append($"<PackageReference Include=\"{id}\" Version=\"{version}\" />").Append(eol);
                        continue;
                    }
                    if (matches.Length!=1 || !Simple(matches[0])) throw new InvalidDataException();
                    var old=matches[0].Attribute("Version")!;
                    if (old.Value==version) continue;
                    edits.Add((source.LiteralOffset(old),old.Value.Length,version));
                }
                if (added.Length!=0)
                {
                    if (index>=source.GroupEnds.Count)
                        edits.Add((source.End,0,$"<ItemGroup>{eol}{added}</ItemGroup>{eol}"));
                    else if (source.GroupEnds[index]>=0)
                        edits.Add((source.GroupEnds[index],0,added.ToString()));
                    else throw new InvalidDataException();
                }
                index++;
            }
            var result=new StringBuilder();
            int next=0;
            foreach (var edit in edits.OrderBy(e=>e.Start))
            {
                result.Append(source.Text,next,edit.Start-next).Append(edit.Text);
                next=edit.Start+edit.Length;
            }
            result.Append(source.Text,next,source.Text.Length-next);
            var bytes=Utf8.GetBytes(result.ToString());
            if (original.AsSpan().StartsWith(Encoding.UTF8.Preamble)) bytes=[..Encoding.UTF8.GetPreamble(),..bytes];
            // Re-project the trusted result, never the incoming XML. Every other
            // change, including hidden metadata, new conditions or tasks, fails.
            if (!XNode.DeepEquals(new Project(bytes).Scrub(),incoming.Document)) throw new InvalidDataException();
            return bytes;
        }
        catch (Exception e) when (Invalid(e))
        {
            throw Inventory.Failure("UNSAFE_PROJECT_EDIT",path);
        }
    }
}
