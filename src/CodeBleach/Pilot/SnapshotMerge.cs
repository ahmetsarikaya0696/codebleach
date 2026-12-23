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

    // Redaction never inserts line breaks. Where the line count is unchanged,
    // compare by position, even for files beyond the LCS matrix size limit.
    static List<Edit> Redactions(string[] sanitized,string[] original)
    {
        if (sanitized.Length!=original.Length) return Diff(sanitized,original);
        var edits=new List<Edit>();
        for (int i=0;i<sanitized.Length;i++)
        {
            if (sanitized[i]==original[i]) continue;
            int start=i;
            while (i+1<sanitized.Length && sanitized[i+1]!=original[i+1]) i++;
            edits.Add(new(start,i+1,original[start..(i+1)]));
        }
        return edits;
    }

    static void VerifyProtectedLines(string[] sanitized,string[] incoming,List<Edit> edits,string path)
    {
        // BOM and line endings cannot distinguish two otherwise identical placeholders.
        // The one allowed occurrence must still be byte-identical, in the same order.
        static string Key(string line)=>line.TrimStart('\uFEFF').TrimEnd('\r','\n');
        var expected=new List<string>();
        var keys=new HashSet<string>(StringComparer.Ordinal);
        foreach (var edit in edits)
        {
            if (edit.Start==edit.End) throw Inventory.Failure("AMBIGUOUS_REDACTED_LINES",path);
            for (int i=edit.Start;i<edit.End;i++)
            {
                if (!keys.Add(Key(sanitized[i]))) throw Inventory.Failure("AMBIGUOUS_REDACTED_LINES",path);
                expected.Add(sanitized[i]);
            }
        }
        foreach (var lines in new[]{sanitized,incoming})
        {
            int index=0;
            foreach (string line in lines)
            {
                if (!keys.Contains(Key(line))) continue;
                if (index==expected.Count || line!=expected[index++])
                    throw Inventory.Failure("AMBIGUOUS_REDACTED_LINES",path);
            }
            if (index!=expected.Count) throw Inventory.Failure("SNAPSHOT_MERGE_CONFLICT",path);
        }
    }

    public static byte[] Merge(byte[] current,byte[] baseline,byte[] incoming,string path,bool protectRedactions=false,bool allowValueEdits=true,bool allowExistingMarkers=true)
    {
        if (current.SequenceEqual(baseline)) return incoming;
        if (incoming.SequenceEqual(baseline) || !protectRedactions && current.SequenceEqual(incoming)) return current;
        if (protectRedactions && allowValueEdits && path.EndsWith(".cs",StringComparison.OrdinalIgnoreCase) &&
            ProtectedValues.TryMerge(current,baseline,incoming,out var result,allowExistingMarkers)) return result;
        var a=Lines(baseline);
        var local=Lines(current);
        var returned=Lines(incoming);
        var left=protectRedactions ? Redactions(a,local) : Diff(a,local);
        if (protectRedactions) VerifyProtectedLines(a,returned,left,path);
        var right=Diff(a,returned);
        var lines=new StringBuilder();
        int next=0;
        Edit? previous=null;
        foreach (var edit in left.Concat(right).OrderBy(e=>e.Start))
        {
            if (previous!=null)
            {
                if (!protectRedactions && previous.Start==edit.Start && previous.End==edit.End &&
                    previous.Lines.SequenceEqual(edit.Lines)) continue;
                // Adjacent replacements are independent. Inserting at either boundary
                // of a replacement has ambiguous order and must fail closed.
                if (next>edit.Start || next==edit.Start && (previous.Start==next || edit.Start==edit.End))
                    throw Inventory.Failure("SNAPSHOT_MERGE_CONFLICT",path);
            }
            while (next<edit.Start) lines.Append(a[next++]);
            foreach (var replacement in edit.Lines) lines.Append(replacement);
            next=edit.End;
            previous=edit;
        }
        while (next<a.Length) lines.Append(a[next++]);
        return Strict.GetBytes(lines.ToString());
    }
}
