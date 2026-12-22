using System.IO.Compression;
using System.Collections.Immutable;
using System.Reflection.PortableExecutable;
using Metadata = System.Reflection.Metadata;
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

    // Decode the actual emitted metadata. Do not construct attributes or load referenced DLLs.
    // Enum arguments have no width in the blob, so never guess the layout of a foreign enum.
    sealed class AttributeTypes(ModuleDefinition module) : Metadata.ICustomAttributeTypeProvider<string>
    {
        public string GetPrimitiveType(Metadata.PrimitiveTypeCode code)=>code.ToString();
        public string GetSystemType()=>"System.Type";
        public bool IsSystemType(string type)=>type==GetSystemType();
        public string GetSZArrayType(string elementType)=>elementType+"[]";
        public string GetTypeFromSerializedName(string name)=>name;

        public string GetTypeFromDefinition(Metadata.MetadataReader reader,Metadata.TypeDefinitionHandle handle,byte kind)
        {
            var type=reader.GetTypeDefinition(handle);
            return reader.GetString(type.Namespace)+"."+reader.GetString(type.Name);
        }

        public string GetTypeFromReference(Metadata.MetadataReader reader,Metadata.TypeReferenceHandle handle,byte kind)
        {
            var type=reader.GetTypeReference(handle);
            if (type.ResolutionScope.Kind==Metadata.HandleKind.TypeReference)
            {
                var parent=reader.GetTypeReference((Metadata.TypeReferenceHandle)type.ResolutionScope);
                return reader.GetString(parent.Namespace)+"."+reader.GetString(parent.Name)+"+"+reader.GetString(type.Name);
            }
            return reader.GetString(type.Namespace)+"."+reader.GetString(type.Name);
        }

        public Metadata.PrimitiveTypeCode GetUnderlyingEnumType(string type)
        {
            if (type is "System.Diagnostics.DebuggableAttribute+DebuggingModes" or "System.Diagnostics.DebuggerBrowsableState" or "System.AttributeTargets"
                or "System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes")
                return Metadata.PrimitiveTypeCode.Int32;
            var definition=module.GetType(type.TrimStart('.'));
            if (definition?.IsEnum!=true) throw new NotSupportedException();
            var storage=definition.Fields.Single(f=>f.Name=="value__").FieldType.MetadataType;
            // Both enums use ECMA-335 element type codes for integral primitives.
            return (Metadata.PrimitiveTypeCode)storage;
        }
    }

    static void CheckAttributes(byte[] data,ModuleDefinition module,Rules rules)
    {
        using var pe=new PEReader(new MemoryStream(data,false));
        var reader=Metadata.PEReaderExtensions.GetMetadataReader(pe);
        var types=new AttributeTypes(module);
        void Inspect(object? value)
        {
            if (value is string text) CheckText(text,rules);
            if (value is ImmutableArray<Metadata.CustomAttributeTypedArgument<string>> array)
                foreach (var item in array) Inspect(item.Value);
        }
        foreach (var handle in reader.CustomAttributes)
        {
            var dataRow=reader.GetCustomAttribute(handle);
            var attribute=dataRow.DecodeValue(types);
            // A four-component SDK file version is not an IPv4 address.
            if (dataRow.Constructor.Kind==Metadata.HandleKind.MemberReference &&
                reader.GetMemberReference((Metadata.MemberReferenceHandle)dataRow.Constructor).Parent is
                    { Kind: Metadata.HandleKind.TypeReference } parent &&
                types.GetTypeFromReference(reader,(Metadata.TypeReferenceHandle)parent,0)=="System.Reflection.AssemblyFileVersionAttribute" &&
                attribute.NamedArguments.IsEmpty && attribute.FixedArguments.Length==1 &&
                attribute.FixedArguments[0].Value is string version && Version.TryParse(version,out _))
                continue;
            foreach (var arg in attribute.FixedArguments) Inspect(arg.Value);
            foreach (var arg in attribute.NamedArguments) Inspect(arg.Value);
        }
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
        void RewriteConstant(IConstantProvider provider)
        {
            if (provider.HasConstant && provider.Constant is string value)
                provider.Constant=Literal(value);
        }
        foreach (var type in module.GetTypes())
        {
            type.Name=mask.Encode(type.Name);
            type.Namespace=mask.Encode(type.Namespace);
            foreach (var field in type.Fields)
            {
                field.Name=mask.Encode(field.Name);
                RewriteConstant(field);
            }
            foreach (var prop in type.Properties)
            {
                prop.Name=mask.Encode(prop.Name);
                RewriteConstant(prop);
            }
            foreach (var ev in type.Events) ev.Name=mask.Encode(ev.Name);
            foreach (var method in type.Methods)
            {
                if (method.IsPInvokeImpl) throw new NotSupportedException();
                method.Name=mask.Encode(method.Name);
                RewriteConstant(method.MethodReturnType);
                foreach (var parameter in method.Parameters)
                {
                    parameter.Name=mask.Encode(parameter.Name);
                    RewriteConstant(parameter);
                }
                if (!method.HasBody) continue;
                foreach (var instruction in method.Body.Instructions)
                    if (instruction.Operand is string literal) instruction.Operand=Literal(literal);
            }
        }
        using var result=new MemoryStream();
        assembly.Write(result,new WriterParameters { DeterministicMvid=true,Timestamp=0 });
        var data=result.ToArray();
        ClearVersionStrings(data);
        CheckAttributes(data,module,rules);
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
