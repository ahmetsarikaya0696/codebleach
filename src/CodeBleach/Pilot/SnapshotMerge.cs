using System.Text;

namespace CodeBleach.Pilot;

// Conservative three-way text merge. A conflict is a refusal, never conflict markers
// or a best-effort overwrite. Lines are retained with their original terminators.
internal static class SnapshotMerge
{
    sealed record Edit(int Start,int End,string[] Lines);
    static readonly UTF8Encoding Strict = new(false,true);
    static string[] Lines(byte[] bytes) => System.Text.RegularExpressions.Regex
        .Matches(Strict.GetString(bytes),@"[^\n]*\n|[^\n]+\z").Select(m=>m.Value).ToArray();

    static List<Edit> Diff(string[] a,string[] b)
    {
        int start=0;
        while (start<a.Length && start<b.Length && a[start]==b[start]) start++;
        int endA=a.Length,endB=b.Length;
        while (endA>start && endB>start && a[endA-1]==b[endB-1]) {endA--;endB--;}
        if (endA==start && endB==start) return [];
        int n=endA-start,m=endB-start;
        if ((long)(n+1)*(m+1)>2_000_000)
            return [new(start,endA,b[start..endB])];
        var dp=new int[n+1,m+1];
        for (int i=n-1;i>=0;i--)
            for (int j=m-1;j>=0;j--)
                dp[i,j]=a[start+i]==b[start+j] ? 1+dp[i+1,j+1] : Math.Max(dp[i+1,j],dp[i,j+1]);
        var result=new List<Edit>();
        int x=0,y=0;
        while (x<n || y<m)
        {
            if (x<n && y<m && a[start+x]==b[start+y]) {x++;y++;continue;}
            int from=x,insert=y;
            while (x<n || y<m)
            {
                if (x<n && y<m && a[start+x]==b[start+y]) break;
                if (y<m && (x==n || dp[x,y+1]>=dp[x+1,y])) y++; else x++;
            }
            result.Add(new(start+from,start+x,b[(start+insert)..(start+y)]));
        }
        return result;
    }

    public static byte[] Merge(byte[] current,byte[] baseline,byte[] incoming,string path,bool protectRedactions=false)
    {
        if (current.SequenceEqual(baseline)) return incoming;
        if (incoming.SequenceEqual(baseline) || current.SequenceEqual(incoming)) return current;
        var a=Lines(baseline);
        var left=Diff(a,Lines(current));
        var right=Diff(a,Lines(incoming));
        if (protectRedactions)
        {
            // Repeated placeholder lines have no reliable identity across edits.
            // Refuse rather than restoring a value into an ambiguous occurrence.
            var counts=a.GroupBy(l=>l,StringComparer.Ordinal).ToDictionary(g=>g.Key,g=>g.Count());
            if (left.Any(e=>Enumerable.Range(e.Start,e.End-e.Start).Any(i=>counts[a[i]]>1)))
                throw Inventory.Failure("AMBIGUOUS_REDACTED_LINES",path);
        }
        foreach (var r in right)
        {
            bool duplicate=false;
            foreach (var l in left)
            {
                if (l.Start==r.Start && l.End==r.End && l.Lines.SequenceEqual(r.Lines))
                { duplicate=true; continue; }
                if (l.Start<=r.End && r.Start<=l.End &&
                    (l.Start==l.End || r.Start==r.End || l.Start<r.End && r.Start<l.End))
                    throw Inventory.Failure("SNAPSHOT_MERGE_CONFLICT",path);
            }
            if (!duplicate) left.Add(r);
        }
        var lines=a.ToList();
        foreach (var e in left.OrderByDescending(e=>e.Start))
        {
            lines.RemoveRange(e.Start,e.End-e.Start);
            lines.InsertRange(e.Start,e.Lines);
        }
        return Strict.GetBytes(string.Concat(lines));
    }
}
