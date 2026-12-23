using System.Text.RegularExpressions;

namespace CodeBleach.Pilot;

public sealed class Mask
{
    readonly Dictionary<string,string> forward, reverse;
    readonly Regex input, output;
    static Regex Matcher(IEnumerable<string> values) => new(
        string.Join("|", values.OrderByDescending(v => v.Length).Select(Regex.Escape)),
        RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));

    public Mask(Dictionary<string,string> map)
    {
        forward = map;
        reverse = map.ToDictionary(p => p.Value, p => p.Key);
        if (map.Count == 0 || map.Keys.Concat(map.Values).Any(string.IsNullOrWhiteSpace) ||
            map.Values.Any(v => map.Keys.Any(k => v.Contains(k,StringComparison.OrdinalIgnoreCase))) ||
            map.Values.Distinct(StringComparer.OrdinalIgnoreCase).Count() != map.Count)
            throw new InvalidDataException();
        input = Matcher(forward.Keys);
        output = Matcher(reverse.Keys);
    }

    public string Encode(string text)
    {
        if (output.IsMatch(text) || text.Contains("CbAlias", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException();
        var result = input.Replace(text, m => Scanner.Boundary(text,m.Index,m.Length) ? forward[m.Value] : m.Value);
        if (Decode(result) != text) throw new InvalidDataException();
        return result;
    }

    public string Decode(string text, IReadOnlyDictionary<string,string>? keepTargets=null)
    {
        string plain = output.Replace(text, m => keepTargets?.ContainsKey(reverse[m.Value])==true ? m.Value : reverse[m.Value]);
        if (plain.Contains("CbAlias",StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
        return plain;
    }

    internal static string? ReviewPlaceholder(string path) =>
        Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".cs" or ".js" or ".ts" => "// CodeBleach omitted this file for review.",
            ".cshtml" or ".razor" => "@* CodeBleach omitted this file for review. *@",
            ".ps1" => "# CodeBleach omitted this file for review.",
            ".css" or ".scss" => "/* CodeBleach omitted this file for review. */",
            ".html" or ".hbs" or ".handlebars" => "<!-- CodeBleach omitted this file for review. -->",
            ".sql" => "-- CodeBleach omitted this file for review.",
            ".md" or ".txt" => "CodeBleach omitted this file for review.",
            _ => null
        };

    public static (Ledger Record, Item[] Files) Prepare(string source, string commit, Rules rules, List<Item> files, CancellationToken ct = default, Action<string,string?,int>? report = null, Action<string>? shape = null, Action<string,string>? stubBlocked = null, Action<string,Finding,string>? omissionDetail=null)
    {
        InvalidDataException Fail(string reason,string? path=null)
        {
            report?.Invoke(reason,path,0);
            return new InvalidDataException();
        }
        var stubs = rules.Stubs ?? new Dictionary<string,string>();
        var selected = files.Where(i => i.Decision != "excluded").ToDictionary(i => i.Path);
        foreach (var (path,stub) in stubs)
        {
            if (!selected.TryGetValue(path,out var original) || original.Decision != "text" ||
                string.IsNullOrWhiteSpace(stub) || stub.Contains('\0') ||
                System.Text.Encoding.UTF8.GetByteCount(stub) > 4*1024*1024)
                throw Fail("INVALID_STUB",path);
            selected[path] = original with { Text=stub };
        }
        var map = new Dictionary<string,string>();
        int index = 0;
        var spellings = new SortedSet<string>(rules.Names,StringComparer.Ordinal);
        foreach (var name in rules.Names)
        {
            if (string.IsNullOrWhiteSpace(name) || name.Length>128) throw Fail("INVALID_NAME");
            var needle = Scanner.Fold(name);
            if (needle.Length == 0) throw Fail("INVALID_NAME");
            foreach (var text in selected.Values.Where(i=>i.Decision=="text").SelectMany(i=>new[]{i.Path,i.Text}))
            {
                var folded = Scanner.Fold(text);
                if (folded.Length != text.Length) continue; // unmatched forms still block the final audit
                for (int i=folded.IndexOf(needle,StringComparison.Ordinal); i>=0;
                     i=folded.IndexOf(needle,i+1,StringComparison.Ordinal))
                    if (Scanner.Boundary(text,i,needle.Length))
                        spellings.Add(text.Substring(i,needle.Length));
            }
        }
        foreach (string key in spellings)
        {
            if (!Regex.IsMatch(key, @"^\p{L}[\p{L}\p{N}_. -]*$")) throw Fail("INVALID_NAME");
            map.Add(key, $"CbAlias{++index:D6}");
        }
        foreach (var (host, target) in rules.Targets)
        {
            if (!Regex.IsMatch(host, @"^[a-zA-Z0-9.-]+$") || !Regex.IsMatch(target, @"^[a-z0-9-]+\.invalid$"))
                throw Fail("INVALID_TARGET");
            if (!map.TryAdd(host,target)) throw Fail("DUPLICATE_RULE");
        }
        if (map.Keys.Any(k => Scanner.Scan(new Item("key.txt","text",k),0,[])
            .Any(f => f.Rule=="personal-or-secret"))) throw Fail("SENSITIVE_RULE");
        Mask mask;
        try { mask = new Mask(map); }
        catch (Exception e) when (e is InvalidDataException or ArgumentException)
        {
            throw Fail("ALIAS_CONFLICT");
        }
        void Explain(string path,Finding first,string phase,Item candidate,SolutionSymbols context)
        {
            if (omissionDetail==null) return;
            omissionDetail(path,first,phase);
            bool skipped=false;
            foreach (var f in Scanner.Scan(candidate,0,phase=="before-name-mapping" ? [] : [..rules.Names,..rules.Targets.Keys],context)
                .Where(f=>f.Severity=="block").Take(257))
            {
                ct.ThrowIfCancellationRequested();
                if (!skipped && f==first) { skipped=true; continue; }
                omissionDetail(path,f,phase);
            }
        }
        var originalsContext=new SolutionSymbols(selected.Values,ct);
        var encodedCandidates=new List<Item>();
        foreach (var item in selected.Values.Where(i=>i.Decision=="text" && Path.GetExtension(i.Path).ToLowerInvariant() is ".cs" or ".csproj"))
        {
            ct.ThrowIfCancellationRequested();
            try { encodedCandidates.Add(item with {Path=mask.Encode(item.Path),Text=mask.Encode(item.Text)}); }
            catch (InvalidDataException) { /* The normal validation below rejects this item. */ }
        }
        var maskedContext=new SolutionSymbols(encodedCandidates,ct);
        bool blocked=false;
        var stamps = new List<Stamp>();
        var result = new List<Item>();
        foreach (var original in files.Where(i => i.Decision != "excluded"))
        {
            ct.ThrowIfCancellationRequested();
            var item = selected[original.Path];
            if (item.Decision != "text") throw Fail("NOT_TEXT",item.Path);
            string? placeholder=stubBlocked==null || stubs.ContainsKey(item.Path) ? null :
                ReviewPlaceholder(item.Path);
            bool omitted=false;
            var hit=Scanner.Scan(item,0,[],originalsContext).FirstOrDefault(f=>f.Rule=="personal-or-secret");
            if (placeholder!=null && hit is { Line: >0 })
            {
                Explain(item.Path,hit,"before-name-mapping",item,originalsContext);
                stubBlocked!(hit.Category ?? hit.Rule,item.Path);
                item=item with { Text=placeholder };
                omitted=true;
                hit=null;
            }
            if (hit!=null)
            {
                if (report==null) throw new InvalidDataException();
                shape?.Invoke(hit.Shape ?? "unknown");
                report(hit.Category ?? hit.Rule,item.Path,hit.Line);
                blocked=true;
                continue;
            }
            Item changed;
            try { changed=item with { Path=mask.Encode(item.Path), Text=mask.Encode(item.Text) }; }
            catch (InvalidDataException)
            {
                if (report==null) throw;
                report("ALIAS_COLLISION",item.Path,0);
                blocked=true;
                continue;
            }
            if (stubBlocked!=null && !stubs.ContainsKey(item.Path) &&
                Path.GetExtension(item.Path).ToLowerInvariant() is ".csproj" or ".config" &&
                Scanner.Scan(changed,0,[]).Any(f=>f.Rule=="endpoint" && f.Line>0))
            {
                var cleaned=item.Path.EndsWith(".csproj",StringComparison.OrdinalIgnoreCase)
                    ? ReviewProject.Trim(changed)
                    : changed with { Text="<!-- CodeBleach omitted this file for review. --><configuration />" };
                if (cleaned!=changed)
                {
                    stubBlocked("endpoint",item.Path);
                    changed=cleaned;
                    omitted=true;
                }
            }
            if (!omitted && placeholder!=null)
            {
                var remaining=Scanner.Scan(changed,0,[..rules.Names,..rules.Targets.Keys],maskedContext)
                    .FirstOrDefault(f=>f.Severity=="block");
                if (remaining is {Line: >0})
                {
                    Explain(item.Path,remaining,"after-name-mapping",changed,maskedContext);
                    stubBlocked!(remaining.Category ?? remaining.Rule,item.Path);
                    changed=changed with {Text=placeholder};
                    omitted=true;
                }
            }
            stamps.Add(new(item.Path,changed.Path,Ledger.Hash(original.Bytes),Ledger.Hash(changed.Bytes),original.Bom,
                original.Text.Contains("\r\n") ? "CRLF" : "LF",omitted || stubs.ContainsKey(item.Path)));
            result.Add(changed);
        }
        if (blocked) throw new InvalidDataException();
        if (stubBlocked!=null)
        {
            // A type declaration can disappear when its file is stubbed. Rebind
            // the exact candidate bytes and never publish an invalid exemption.
            for (int pass=0;pass<4;pass++)
            {
                var finalContext=new SolutionSymbols(result,ct);
                bool changedAny=false;
                for (int i=0;i<result.Count;i++)
                {
                    ct.ThrowIfCancellationRequested();
                    if (stamps[i].Synthetic) continue;
                    var item=result[i];
                    var finding=Scanner.Scan(item,0,[..rules.Names,..rules.Targets.Keys],finalContext)
                        .FirstOrDefault(f=>f.Severity=="block");
                    if (finding is not {Line:>0} || ReviewPlaceholder(item.Path) is not string text) continue;
                    Explain(stamps[i].Path,finding,"candidate-rebind",item,finalContext);
                    stubBlocked(finding.Category ?? finding.Rule,stamps[i].Path);
                    result[i]=item with {Text=text};
                    stamps[i]=stamps[i] with {Synthetic=true,ExportHash=Ledger.Hash(result[i].Bytes)};
                    changedAny=true;
                }
                if (!changedAny) break;
                if (pass==3) throw Fail("SEMANTIC_REBIND_LIMIT");
            }
        }
        foreach (var config in files.Where(f => f.Decision == "excluded" && StandIns.IsNuGet(f.Path)))
        {
            using var input = File.OpenRead(Inventory.Resolve(source,config.Path));
            var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(input));
            var offline = new Item(mask.Encode(config.Path),"text",StandIns.OfflineConfig);
            stamps.Add(new(config.Path,offline.Path,hash,Ledger.Hash(offline.Bytes),false,"protected",true));
            result.Add(offline);
        }
        foreach (string path in rules.Images ?? [])
        {
            if (!files.Any(f => f.Path == path && f.Decision == "excluded")) throw Fail("INVALID_IMAGE",path);
            var original = Inventory.Resolve(source,path);
            using var input = File.OpenRead(original);
            var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(input));
            var image = new Item(mask.Encode(path), "image");
            stamps.Add(new(path,image.Path,hash,Ledger.Hash(image.Bytes),false,"binary",true));
            result.Add(image);
        }
        if (result.Count == 0 || result.Select(i => i.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() != result.Count)
            throw Fail(result.Count==0 ? "EMPTY_EXPORT" : "PATH_COLLISION");
        var excluded = files.Where(f => f.Decision == "excluded").Select(f => f.Path).ToArray();
        return (new Ledger(Ledger.CurrentVersion,source,commit,Ledger.RuleHash(rules),map,stamps.ToArray(),
            excluded) { ExcludedDigest = SourceSnapshot.Digest(source,excluded,ct) },result.ToArray());
    }
}
