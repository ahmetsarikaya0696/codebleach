using System.IO.Compression;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using CodeBleach.Pilot;
using Mono.Cecil;

namespace CodeBleach.Solutions;

// Rebuild only plain managed libraries. Never extract arbitrary archive entries or load package code.
public static class ManagedPackage
{
    static readonly DateTimeOffset Epoch = new(2000,1,1,0,0,0,TimeSpan.Zero);

    static void Put(ZipArchive output,string path,byte[] bytes)
    {
        if (path.Contains("..") || path.Contains('\\') || path.StartsWith('/')) throw new InvalidDataException();
        var entry=output.CreateEntry(path);
        entry.LastWriteTime=Epoch;
        using var stream=entry.Open();
        stream.Write(bytes);
    }

    static XElement Dependencies(XElement item,Mask mask)
    {
        var name=item.Name.LocalName;
        if (name is not ("dependencies" or "dependency" or "group")) throw new InvalidDataException();
        var result=new XElement(name);
        foreach (var attribute in item.Attributes().Where(a=>!a.IsNamespaceDeclaration))
        {
            string key=attribute.Name.LocalName;
            if (key is not ("id" or "version" or "targetFramework" or "include" or "exclude"))
                throw new InvalidDataException();
            result.Add(new XAttribute(key,key=="id" ? mask.Encode(attribute.Value) : attribute.Value));
        }
        foreach (var child in item.Elements()) result.Add(Dependencies(child,mask));
        return result;
    }

    public static string Write(LocalPackage pkg,string feed,Mask mask,Rules rules,CancellationToken ct)
    {
        var id=mask.Encode(pkg.Id);
        LocalPackage.ValidateId(id);
        if (id.Equals(pkg.Id,StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
        string version=pkg.Version.ToNormalizedString();
        var metadata=new XElement("metadata",new XElement("id",id),new XElement("version",version),
            new XElement("authors","Local"),new XElement("description","Local dependency"),
            pkg.Dependencies==null ? null : Dependencies(pkg.Dependencies,mask));
        string spec=new XElement("package",metadata).ToString();
        CheckText(spec,rules);
        string target=Inventory.Resolve(feed,$"{id}.{version}.nupkg");
        using var input=ZipFile.OpenRead(pkg.File);
        if (input.Entries.Count>2048 || input.Entries.Sum(e=>e.Length)>128L*1024*1024)
            throw new InvalidDataException();
        using var output=ZipFile.Open(target,ZipArchiveMode.Create);
        Put(output,id+".nuspec",Encoding.UTF8.GetBytes(spec));
        var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in input.Entries.OrderBy(e=>e.FullName,StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            string path=e.FullName;
            if (path.EndsWith('/') || path=="[Content_Types].xml" || path=="_rels/.rels" ||
                path.StartsWith("package/services/metadata/core-properties/",StringComparison.Ordinal) ||
                path.EndsWith(".nuspec",StringComparison.OrdinalIgnoreCase) ||
                Regex.IsMatch(path,@"^(lib|ref)/[^/]+/[^/]+\.(xml|pdb)$",RegexOptions.IgnoreCase) ||
                Regex.IsMatch(path,@"^[^/]+\.(md|png|jpg|txt)$",RegexOptions.IgnoreCase)) continue;
            if (!Regex.IsMatch(path,@"^(lib|ref)/[a-zA-Z0-9.+_-]+/[\p{L}\p{N}_.-]+\.dll$") ||
                e.Length>32*1024*1024) throw new NotSupportedException();
            string name=mask.Encode(path);
            if (!paths.Add(name)) throw new InvalidDataException();
            using var stream=e.Open();
            var bytes=new byte[e.Length];
            stream.ReadExactly(bytes);
            if (stream.ReadByte()!=-1) throw new InvalidDataException();
            var data=Rewrite(bytes,mask,rules);
            Put(output,name,data);
        }
        if (paths.Count==0 && !pkg.Children().Any()) throw new NotSupportedException();
        return target;
    }

    static void CheckText(string text,Rules rules)
    {
        if (Scanner.Scan(new Item("content.txt","text",text),0,[..rules.Names,..rules.Targets.Keys])
            .Any(f=>f.Severity=="block")) throw new InvalidDataException();
    }

    static byte[] Rewrite(byte[] bytes,Mask mask,Rules rules)
    {
        using var source=new MemoryStream(bytes,false);
        using var assembly=AssemblyDefinition.ReadAssembly(source);
        var module=assembly.MainModule;
        if (assembly.Name.HasPublicKey || assembly.Modules.Count!=1 ||
            !module.Attributes.HasFlag(ModuleAttributes.ILOnly) || module.HasResources ||
            module.HasExportedTypes || module.HasModuleReferences || module.EntryPoint!=null)
            throw new NotSupportedException();
        using (var pe=new PEReader(new MemoryStream(bytes,false)))
        {
            var headers=pe.PEHeaders;
            if (headers.PEHeader!.CertificateTableDirectory.Size!=0 ||
                headers.CorHeader!.StrongNameSignatureDirectory.Size!=0 ||
                headers.CorHeader.ManagedNativeHeaderDirectory.Size!=0)
                throw new NotSupportedException();
        }

        foreach (var attribute in assembly.CustomAttributes.ToArray())
        {
            if (attribute.AttributeType.FullName is
                "System.Reflection.AssemblyCompanyAttribute" or "System.Reflection.AssemblyProductAttribute" or
                "System.Reflection.AssemblyTitleAttribute" or "System.Reflection.AssemblyDescriptionAttribute" or
                "System.Reflection.AssemblyCopyrightAttribute" or "System.Reflection.AssemblyTrademarkAttribute" or
                "System.Reflection.AssemblyInformationalVersionAttribute" or "System.Reflection.AssemblyMetadataAttribute")
                assembly.CustomAttributes.Remove(attribute);
        }
        string original=assembly.Name.Name;
        assembly.Name.Name=mask.Encode(original);
        if (assembly.Name.Name==original) throw new InvalidDataException();
        module.Name=mask.Encode(module.Name);
        foreach (var reference in module.AssemblyReferences)
        {
            string changed=mask.Encode(reference.Name);
            if (changed!=reference.Name && reference.PublicKeyToken.Length!=0) throw new InvalidDataException();
            reference.Name=changed;
        }
        var references=module.GetTypeReferences().ToArray();
        var members=module.GetMemberReferences().ToArray();
        foreach (var type in references)
        {
            if (type.Scope is AssemblyNameReference r && r.PublicKeyToken.Length!=0) continue;
            type.Name=mask.Encode(type.Name);
            type.Namespace=mask.Encode(type.Namespace);
        }
        foreach (var member in members)
        {
            if (member.DeclaringType.Scope is AssemblyNameReference r && r.PublicKeyToken.Length!=0) continue;
            member.Name=mask.Encode(member.Name);
        }
        string Literal(string value)
        {
            var changed=mask.Encode(value);
            CheckText(changed,rules);
            return changed;
        }
        foreach (var type in module.GetTypes())
        {
            type.Name=mask.Encode(type.Name);
            type.Namespace=mask.Encode(type.Namespace);
            foreach (var field in type.Fields)
            {
                field.Name=mask.Encode(field.Name);
                if (field.HasConstant && field.Constant is string value) field.Constant=Literal(value);
            }
            foreach (var prop in type.Properties) prop.Name=mask.Encode(prop.Name);
            foreach (var ev in type.Events) ev.Name=mask.Encode(ev.Name);
            foreach (var method in type.Methods)
            {
                if (method.IsPInvokeImpl) throw new NotSupportedException();
                method.Name=mask.Encode(method.Name);
                foreach (var parameter in method.Parameters) parameter.Name=mask.Encode(parameter.Name);
                if (!method.HasBody) continue;
                foreach (var instruction in method.Body.Instructions)
                    if (instruction.Operand is string literal) instruction.Operand=Literal(literal);
            }
        }
        using var result=new MemoryStream();
        assembly.Write(result,new WriterParameters { DeterministicMvid=true,Timestamp=0 });
        var data=result.ToArray();
        ClearVersionStrings(data);
        foreach (var text in new[]{Encoding.UTF8.GetString(data),Encoding.Unicode.GetString(data),
            Encoding.Unicode.GetString(data,1,data.Length-1)})
            if (rules.Names.Concat(rules.Targets.Keys).Any(n=>text.Contains(n,StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException();
        using var check=AssemblyDefinition.ReadAssembly(new MemoryStream(data,false));
        if (check.Name.Name!=assembly.Name.Name) throw new InvalidDataException();
        return data;
    }

    // The SDK also emits the publisher and original filename in the Windows VERSIONINFO resource.
    // Only accept a single version resource. Clear string values, preserving the fixed version fields.
    static void ClearVersionStrings(byte[] data)
    {
        using var pe=new PEReader(new MemoryStream(data,false));
        var directory=pe.PEHeaders.PEHeader!.ResourceTableDirectory;
        if (directory.Size==0) return;
        if (!pe.PEHeaders.TryGetDirectoryOffset(directory,out int root)) throw new InvalidDataException();
        int offset=root;
        for (int level=0;level<3;level++)
        {
            if (BitConverter.ToUInt16(data,offset+12)!=0 || BitConverter.ToUInt16(data,offset+14)!=1 ||
                level==0 && BitConverter.ToInt32(data,offset+16)!=16) throw new NotSupportedException();
            offset=checked(root+(BitConverter.ToInt32(data,offset+20)&int.MaxValue));
        }
        int start=checked(root+BitConverter.ToInt32(data,offset)-directory.RelativeVirtualAddress);
        int end=checked(start+BitConverter.ToInt32(data,offset+4));
        if (start<root || end>root+directory.Size || end>data.Length) throw new InvalidDataException();
        void Clear(int at,int limit,int depth)
        {
            if (depth>4 || at+6>limit) throw new InvalidDataException();
            int next=at+BitConverter.ToUInt16(data,at);
            if (next>limit || next<at+6) throw new InvalidDataException();
            int size=BitConverter.ToUInt16(data,at+2);
            bool text=BitConverter.ToUInt16(data,at+4)==1;
            int p=at+6;
            while (p+2<=next && BitConverter.ToUInt16(data,p)!=0) p+=2;
            p=(p+5)&~3;
            if (text) size*=2;
            if (size>0 && p+size>next) throw new InvalidDataException();
            if (text && size>0) Array.Clear(data,p,size);
            p=(p+size+3)&~3;
            while (p+6<=next)
            {
                int length=BitConverter.ToUInt16(data,p);
                Clear(p,next,depth+1);
                p=(p+length+3)&~3;
            }
        }
        Clear(start,end,0);
    }
}
