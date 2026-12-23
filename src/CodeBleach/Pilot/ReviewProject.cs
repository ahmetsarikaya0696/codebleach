using System.Xml.Linq;
using CodeBleach.Solutions;

namespace CodeBleach.Pilot;

internal static class ReviewProject
{
    // Only used for incomplete copies. Parse without evaluating builds or loading imports.
    public static Item Trim(Item file)
    {
        using var input=new MemoryStream(file.Bytes);
        var doc=SolutionGraph.Xml(input);
        var root=doc.Root ?? throw new InvalidDataException();
        if (root.Name.LocalName!="Project") throw new InvalidDataException();
        bool Endpoint(string value)=>Scanner.Scan(new("review.csproj","text",value),0,[])
            .Any(f=>f.Rule=="endpoint");
        bool modified=false;
        foreach (var comment in doc.DescendantNodes().OfType<XComment>().Where(c=>Endpoint(c.Value)).ToArray())
        {
            comment.Remove();
            modified=true;
        }
        foreach (var element in root.DescendantsAndSelf().ToArray())
        {
            var tag=element.Name.LocalName;
            foreach (var attr in element.Attributes().ToArray())
            {
                if (attr.IsNamespaceDeclaration || attr.Name.LocalName is "Sdk" or "Condition") continue;
                if (attr.Name.LocalName is "Include" or "Update" or "Remove" or "Project" or "Version" or "VersionOverride") continue;
                if (!Endpoint(attr.Value)) continue;
                attr.Remove();
                modified=true;
            }
            if (element.HasElements || element==root || tag is "Version" or "VersionOverride" or "AssemblyVersion" or "FileVersion") continue;
            if (element.Parent?.Name.LocalName=="PropertyGroup" || tag is "HintPath" or "Link")
            {
                if (!Endpoint(element.Value)) continue;
                element.Remove();
                modified=true;
            }
        }
        if (!modified) return file;
        root.AddFirst(new XComment(" CodeBleach omitted endpoint metadata for review. "));
        return file with { Text=doc.ToString(SaveOptions.DisableFormatting) };
    }
}
