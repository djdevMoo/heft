namespace Heft.Core;

public sealed record Query(string Text = "", Category? Cat = null, long MinSize = 0, long ModifiedBefore = long.MaxValue,
    int Folder = -1, bool OnlyTicked = false, SortKey Sort = SortKey.Size, bool Reverse = false);

public sealed class QueryResult
{
    public int[] Items = [];
    public long Total, Largest;
    /// <summary>Totals per category before the category filter, so the bar can show every type.</summary>
    public long[] CatSize = new long[7];
    public int[] CatCount = new int[7];
}

public static class Search
{
    public static QueryResult Run(FileIndex ix, Query q, CancellationToken ct = default)
    {
        var order = ix.Order(q.Sort);
        ct.ThrowIfCancellationRequested();
        // Every word must appear somewhere in the file's name or path.
        var terms = q.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var dirHit = terms.Select(t => DirMatches(ix, t)).ToArray();
        bool[]? scope = null;
        if (q.Folder > 0)
        {
            scope = new bool[ix.DirParent.Length]; scope[q.Folder] = true;
            for (int d = q.Folder + 1; d < scope.Length; d++) scope[d] = scope[ix.DirParent[d]];
        }

        int n = order.Length, parts = Math.Max(1, Math.Min(Environment.ProcessorCount * 2, n / 4096 + 1));
        var hits = new int[parts][]; var counts = new int[parts];
        var res = new QueryResult();
        Parallel.For(0, parts, p =>
        {
            int a = (int)((long)n * p / parts), b = (int)((long)n * (p + 1) / parts), k = 0;
            var buf = new int[b - a]; long total = 0, largest = 0;
            Span<long> cs = stackalloc long[7]; Span<int> cc = stackalloc int[7];
            for (int o = a; o < b; o++)
            {
                if ((o & 0x3FFF) == 0 && ct.IsCancellationRequested) break;
                int i = order[o];
                if (ix.Gone[i] || ix.Size[i] < q.MinSize || ix.Modified[i] >= q.ModifiedBefore) continue;
                if (q.OnlyTicked && !ix.Ticked[i]) continue;
                int dir = ix.FileDir[i];
                if (scope != null && !scope[dir]) continue;
                bool ok = true;
                for (int t = 0; t < terms.Length && ok; t++)
                    ok = dirHit[t][dir] || (terms[t].Contains('\\')
                        ? ix.FullPath(i).Contains(terms[t], StringComparison.OrdinalIgnoreCase)
                        : ix.Name(i).Contains(terms[t], StringComparison.OrdinalIgnoreCase));
                if (!ok) continue;
                int cat = ix.Cat[i]; long size = ix.Size[i];
                cs[cat] += size; cc[cat]++;
                if (q.Cat is { } want && cat != (int)want) continue;
                buf[k++] = i; total += size; if (size > largest) largest = size;
            }
            hits[p] = buf; counts[p] = k;
            lock (res)
            {
                res.Total += total; res.Largest = Math.Max(res.Largest, largest);
                for (int c = 0; c < 7; c++) { res.CatSize[c] += cs[c]; res.CatCount[c] += cc[c]; }
            }
        });
        ct.ThrowIfCancellationRequested();
        var items = new int[counts.Sum()]; int at = 0;
        for (int p = 0; p < parts; p++) { Array.Copy(hits[p], 0, items, at, counts[p]); at += counts[p]; }
        if (q.Reverse) Array.Reverse(items);
        res.Items = items;
        return res;
    }

    static bool[] DirMatches(FileIndex ix, string term)
    {
        var hit = new bool[ix.DirParent.Length];
        if (term.Contains('\\'))
        {
            Chunks.For(hit.Length, (a, b) => { for (int d = a; d < b; d++) hit[d] = (ix.DirPath(d) + "\\").Contains(term, StringComparison.OrdinalIgnoreCase); });
            return hit;
        }
        Chunks.For(hit.Length, (a, b) => { for (int d = Math.Max(a, 1); d < b; d++) hit[d] = ix.DirName(d).Contains(term, StringComparison.OrdinalIgnoreCase); });
        for (int d = 1; d < hit.Length; d++) hit[d] |= hit[ix.DirParent[d]];
        return hit;
    }
}
