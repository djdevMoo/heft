using System.Collections.Concurrent;
using System.IO.Enumeration;

namespace Heft.Core;

/// <summary>The standard scan: folder by folder, many at once. Used when the fast scan isn't available or allowed.</summary>
public static class FolderWalker
{
    readonly record struct Item(int Dir, string Name, long Size, long Logical, long Modified, bool Online);
    readonly record struct Entry(string Name, long Size, long Modified, FileAttributes Attr);

    public static FileIndex Scan(string root, Action<int>? found = null, CancellationToken ct = default, string? start = null)
    {
        var opt = new EnumerationOptions { IgnoreInaccessible = false, AttributesToSkip = 0, BufferSize = 65536 };
        bool win = Protected.HasWindows(root);
        var dirs = new List<(int Parent, string Name)> { (0, "") };
        var work = new ConcurrentStack<(int Id, string Path, int Depth)>();
        int first = 0, depth0 = 0; var cur = root;
        if (start != null) // tests scan a single folder
            foreach (var part in Path.GetFullPath(start)[root.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
            { dirs.Add((first, part)); first = dirs.Count - 1; depth0++; cur = Path.Join(cur, part); }
        work.Push((first, cur, depth0));
        int pending = 1, blocked = 0, total = 0;
        var all = new List<Item>[Environment.ProcessorCount];
        var threads = Enumerable.Range(0, all.Length).Select(t => new Thread(() =>
        {
            var mine = all[t] = [];
            var spin = new SpinWait();
            while (Volatile.Read(ref pending) > 0 && !ct.IsCancellationRequested)
            {
                if (!work.TryPop(out var dir)) { spin.SpinOnce(1); continue; }
                int before = mine.Count;
                try
                {
                    foreach (var e in new FileSystemEnumerable<Entry>(dir.Path,
                        (ref FileSystemEntry x) => new(x.FileName.ToString(), x.Length, x.LastWriteTimeUtc.ToFileTime(), x.Attributes), opt))
                    {
                        if ((e.Attr & FileAttributes.Directory) != 0)
                        {
                            var p = Path.Join(dir.Path, e.Name);
                            if (Protected.Dir(e.Name, dir.Depth + 1, win, () => p)) continue;
                            if ((e.Attr & FileAttributes.ReparsePoint) != 0 && IsLink(p)) continue;
                            int id; lock (dirs) { dirs.Add((dir.Id, e.Name)); id = dirs.Count - 1; }
                            Interlocked.Increment(ref pending); work.Push((id, p, dir.Depth + 1));
                        }
                        else if (!Protected.File(e.Name, dir.Depth))
                        {
                            bool online = ((int)e.Attr & 0x400000) != 0; // kept in the cloud, not on this drive
                            mine.Add(new(dir.Id, e.Name, online ? 0 : e.Size, e.Size, e.Modified, online));
                        }
                    }
                }
                catch (Exception x) when (x is UnauthorizedAccessException or IOException) { Interlocked.Increment(ref blocked); }
                finally { Interlocked.Decrement(ref pending); }
                found?.Invoke(Interlocked.Add(ref total, mine.Count - before));
            }
        }) { IsBackground = true }).ToArray();
        foreach (var t in threads) t.Start();
        foreach (var t in threads) t.Join();
        ct.ThrowIfCancellationRequested();

        var items = all.SelectMany(x => x).ToArray();
        Array.Sort(items, (a, b) => b.Size.CompareTo(a.Size));
        int n = items.Length;
        var ix = new FileIndex
        {
            Root = root, Blocked = blocked, DirParent = new int[dirs.Count], DirOff = new int[dirs.Count + 1],
            FileDir = new int[n], NameOff = new int[n + 1], Size = new long[n], Logical = new long[n], Modified = new long[n], Links = new ushort[n], Flags = new byte[n],
        };
        for (int d = 0; d < dirs.Count; d++) { ix.DirParent[d] = dirs[d].Parent; ix.DirOff[d + 1] = ix.DirOff[d] + dirs[d].Name.Length; }
        ix.DirChars = string.Concat(dirs.Select(d => d.Name)).ToCharArray();
        for (int i = 0; i < n; i++)
        {
            var it = items[i];
            ix.FileDir[i] = it.Dir; ix.Size[i] = it.Size; ix.Logical[i] = it.Logical; ix.Modified[i] = it.Modified; ix.Links[i] = 1;
            ix.Flags[i] = it.Online ? (byte)FileFlags.OnlineOnly : (byte)0; ix.NameOff[i + 1] = ix.NameOff[i] + it.Name.Length;
        }
        ix.NameChars = new char[ix.NameOff[n]];
        for (int i = 0; i < n; i++) items[i].Name.CopyTo(ix.NameChars.AsSpan(ix.NameOff[i]));
        return ix;
    }

    static bool IsLink(string path)
    {
        try { return new DirectoryInfo(path).LinkTarget != null; }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { return true; }
    }
}
