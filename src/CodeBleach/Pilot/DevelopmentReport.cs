using System.Text.Json;
using System.Text.Json.Serialization;

namespace CodeBleach.Pilot;

// Stored inside the existing DPAPI payload. Do not add a manifest of paths or
// classified findings to the external copy.
public sealed record ExportNotes(bool SkippedLocalNuget,int AutoExcluded,int ExplicitExclusions,
    Dictionary<string,string> Omitted)
{
    public Dictionary<string,Dictionary<string,int>>? Isolation {get;init;}
    public Dictionary<string,LockDetail>? Details {get; init;}
}

public sealed record BlockSite(string Rule,string Shape,int? Line,string? SyntaxContext);
public sealed record LockDetail(string Phase,string Shape,int? Line)
{
    public List<BlockSite> Findings {get;init;}=[];
    public bool Truncated {get;set;}
}

internal static class DevelopmentReport
{
    sealed record Entry(string Id,string Mode,string Reason,string State,string? MaskedPath,LockDetail? Detail,
        Dictionary<string,int>? Isolation);

    // Never concatenate paths, source text or compiler messages into the aggregate.
    // Counts from the raw and decoded scans can refer to the same source line.
    static object Summary(List<Entry> entries)
    {
        var locked=entries.Where(e=>e.Mode=="locked" && e.Detail!=null).ToArray();
        var sites=locked.SelectMany(e=>e.Detail!.Findings.Select(f=>(e.Id,Site:f))).ToArray();
        return new
        {
            filesWithFindings=sites.Select(s=>s.Id).Distinct().Count(),
            truncatedFiles=locked.Count(e=>e.Detail!.Truncated),
            isolatedFiles=entries.Count(e=>e.Mode=="protected-expressions"),
            isolatedThenLocked=locked.Count(e=>e.Isolation?.ContainsKey("isolated")==true),
            decisions=entries.SelectMany(e=>e.Isolation ?? []).GroupBy(pair=>pair.Key)
                .ToDictionary(g=>g.Key,g=>g.Sum(p=>p.Value)),
            findings=sites.GroupBy(s=>new {s.Site.Rule,s.Site.Shape,s.Site.SyntaxContext})
                .Select(g=>new
                {
                    g.Key.Rule,g.Key.Shape,g.Key.SyntaxContext,
                    hits=g.Count(), files=g.Select(s=>s.Id).Distinct().Count(),
                    knownLines=g.Where(s=>s.Site.Line!=null).Select(s=>(s.Id,s.Site.Line)).Distinct().Count()
                }).OrderByDescending(r=>r.files).ThenByDescending(r=>r.hits).ToArray()
        };
    }
    static readonly JsonSerializerOptions Json=new()
    {
        PropertyNamingPolicy=JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition=JsonIgnoreCondition.WhenWritingNull
    };

    static (string Mode,string Reason) Classify(Ledger book,Stamp file)
    {
        if (file.Synthetic)
            return ("locked",book.Solution?.Notes?.Omitted.GetValueOrDefault(file.Path) ?? "replacement-or-settings");
        if (book.Snapshot is null || !book.Snapshot.Redacted.TryGetValue(file.Path,out var masked))
            return ("editable","subject-to-import-checks");
        var ext=Path.GetExtension(file.Path).ToLowerInvariant();
        if (ext==".csproj" && book.Version>=4)
            return ("package-reference-only","private-project-metadata");
        if (book.Version>=6 && book.Snapshot.Expressions.ContainsKey(file.Path))
            return ("protected-expressions","keep-expression-markers-unchanged");
        if (ext==".cs" && book.Version>=4 &&
            ProtectedValues.TryMerge(book.Snapshot.Originals[file.Path],masked,masked,out _,book.Version>=5))
            return ("protected-values","independent-literals-only-on-protected-lines");
        return ("protected-lines","keep-masked-lines-unchanged");
    }

    internal static string Create(Ledger book,string output,bool diagnostics,CancellationToken ct)
    {
        var solution=book.Solution ?? throw new InvalidDataException();
        // Check all generated and locked bytes first, even for a summary.
        var actual=StandIns.Read(output,book,ct).Where(f=>f.Decision!="excluded")
            .ToDictionary(f=>f.Path,StringComparer.Ordinal);
        var entries=new List<Entry>();
        void Add(string path,string mode,string reason,string state,LockDetail? detail=null,Dictionary<string,int>? isolation=null) =>
            entries.Add(new($"F{entries.Count+1:D5}",mode,reason,state,diagnostics ? path : null,diagnostics ? detail : null,diagnostics ? isolation : null));
        foreach (var file in book.Files.OrderBy(f=>f.Mask,StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            var (mode,reason)=Classify(book,file);
            var state=!actual.Remove(file.Mask,out var found) ? "missing" :
                Ledger.Hash(found.Bytes)==file.ExportHash ? "unchanged" : "modified";
            Add(file.Mask,mode,reason,state,solution.Notes?.Details?.GetValueOrDefault(file.Path),
                solution.Notes?.Isolation?.GetValueOrDefault(file.Path));
        }
        foreach (var path in solution.Generated.Keys.Order(StringComparer.Ordinal))
            Add(path,"locked","generated","unchanged");
        // Do not echo paths of arbitrary new files from an untrusted return.
        int constrained=entries.Count(e=>e.Mode!="editable" && e.Mode!="locked");
        var notes=solution.Notes;
        return JsonSerializer.Serialize(new
        {
            format=book.Version, scope="export-baseline", buildVerified=false,
            requiresDryRun=true, skippedLocalNuget=notes?.SkippedLocalNuget,
            autoExcluded=notes?.AutoExcluded, explicitExclusions=notes?.ExplicitExclusions,
            editable=entries.Count(e=>e.Mode=="editable"), constrained,
            locked=entries.Count(e=>e.Mode=="locked"), generated=solution.Generated.Count,
            missing=entries.Count(e=>e.State=="missing"), modified=entries.Count(e=>e.State=="modified"),
            untracked=actual.Count,
            modes=entries.GroupBy(e=>e.Mode).ToDictionary(g=>g.Key,g=>g.Count()),
            reasons=entries.GroupBy(e=>e.Reason).ToDictionary(g=>g.Key,g=>g.Count()),
            diagnosticSummary=diagnostics ? Summary(entries) : null,
            files=diagnostics ? entries : null
        },Json);
    }
}
