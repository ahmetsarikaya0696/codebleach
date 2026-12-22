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

    public string Decode(string text)
    {
        string plain = output.Replace(text, m => reverse[m.Value]);
        if (plain.Contains("CbAlias",StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
        return plain;
    }

    public static (Ledger Record, Item[] Files) Prepare(string source, string commit, Rules rules, List<Item> files)
    {
        var map = new Dictionary<string,string>();
        int index = 0;
        foreach (string key in rules.Names.Order(StringComparer.Ordinal))
        {
            if (!Regex.IsMatch(key, @"^\p{L}[\p{L}\p{N}_. -]*$")) throw new InvalidDataException();
            map.Add(key, $"CbAlias{++index:D6}");
        }
        foreach (var (host, target) in rules.Targets)
        {
            if (!Regex.IsMatch(host, @"^[a-zA-Z0-9.-]+$") || !Regex.IsMatch(target, @"^[a-z0-9-]+\.invalid$"))
                throw new InvalidDataException();
            map.Add(host,target);
        }
        var mask = new Mask(map);
        var stamps = new List<Stamp>();
        var result = new List<Item>();
        foreach (var item in files.Where(i => i.Decision != "excluded"))
        {
            if (item.Decision != "text" || Scanner.Scan(item,0,[]).Any(f => f.Rule == "personal-or-secret"))
                throw new InvalidDataException();
            var changed = item with { Path = mask.Encode(item.Path), Text = mask.Encode(item.Text) };
            stamps.Add(new(item.Path,changed.Path,Ledger.Hash(item.Bytes),Ledger.Hash(changed.Bytes),item.Bom,
                item.Text.Contains("\r\n") ? "CRLF" : "LF"));
            result.Add(changed);
        }
        if (result.Count == 0 || result.Select(i => i.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() != result.Count)
            throw new InvalidDataException();
        return (new Ledger(1,source,commit,Ledger.RuleHash(rules),map,stamps.ToArray(),
            files.Where(f => f.Decision == "excluded").Select(f => f.Path).ToArray()),result.ToArray());
    }
}
