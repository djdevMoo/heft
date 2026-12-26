using System.Collections.Frozen;
using System.Runtime.InteropServices;

namespace Heft.Core;

public enum Category : byte { Video, Images, Audio, Documents, Archives, Apps, Other }
public enum SortKey { Size, Name, Modified, Type, Folder }

[Flags] public enum FileFlags : byte { None = 0, OnlineOnly = 1 }

/// <summary>
/// Every listed file on one drive, held as flat arrays: far less memory and much faster to search than an object per file.
/// Files are stored largest first. Folders are stored parents before children; folder 0 is the drive root.
/// </summary>
public sealed class FileIndex
{
    public string Root = "";
    public int[] DirParent = [], DirOff = [0];
    public char[] DirChars = [];
    public int[] FileDir = [], NameOff = [0];
    public char[] NameChars = [];
    public long[] Size = [], Logical = [], Modified = [];
    public ushort[] Links = [];
    public byte[] Flags = [];
    public int Blocked;       // folders that could not be read
    public bool Fast;

    public byte[] Cat = [];
    public bool[] Gone = [];   // deleted since the scan
    public bool[] Ticked = [];

    public int Count => Size.Length;
    public ReadOnlySpan<char> Name(int i) => NameChars.AsSpan(NameOff[i], NameOff[i + 1] - NameOff[i]);
    public ReadOnlySpan<char> DirName(int d) => DirChars.AsSpan(DirOff[d], DirOff[d + 1] - DirOff[d]);
    public string FullPath(int i) => Path.Join(DirPath(FileDir[i]), Name(i));

    public string DirPath(int d)
    {
        if (d == 0) return Root;
        int len = Root.Length - 1;
        for (int x = d; x != 0; x = DirParent[x]) len += DirOff[x + 1] - DirOff[x] + 1;
        return string.Create(len, (this, d), static (s, a) =>
        {
            var (ix, x) = a; int end = s.Length;
            for (; x != 0; x = ix.DirParent[x])
            {
                var n = ix.DirName(x);
                end -= n.Length; n.CopyTo(s[end..]); s[--end] = '\\';
            }
            ix.Root.AsSpan(0, ix.Root.Length - 1).CopyTo(s);
        });
    }

    public int FindDir(string path)
    {
        path = Path.TrimEndingDirectorySeparator(path);
        for (int d = 0; d < DirParent.Length; d++)
        {
            var tail = d == 0 ? Root.AsSpan(0, 2) : DirName(d);
            if (path.AsSpan().EndsWith(tail, StringComparison.OrdinalIgnoreCase)
                && Path.TrimEndingDirectorySeparator(DirPath(d)).Equals(path.Length == 2 ? path + "\\" : path, StringComparison.OrdinalIgnoreCase)) return d;
        }
        return -1;
    }

    // ---- categories ----
    static readonly FrozenDictionary<string, Category> Map = Build();
    static FrozenDictionary<string, Category> Build()
    {
        var d = new Dictionary<string, Category>(StringComparer.OrdinalIgnoreCase);
        void Add(Category c, string exts) { foreach (var e in exts.Split(' ')) d[e] = c; }
        Add(Category.Video, "mp4 mkv avi mov wmv webm flv m4v mpg mpeg m2ts mts vob 3gp ogv bik bk2");
        Add(Category.Images, "jpg jpeg png gif bmp tif tiff webp heic heif avif raw cr2 cr3 nef arw dng psd psb svg ico xcf kra");
        Add(Category.Audio, "mp3 wav flac aac ogg opus m4a wma aif aiff mid midi flp als");
        Add(Category.Documents, "pdf doc docx xls xlsx ppt pptx txt rtf odt ods odp csv md epub mobi pst ost one log html htm");
        Add(Category.Archives, "zip rar 7z tar gz bz2 xz zst cab iso img vhd vhdx vmdk vdi wim esd jar nupkg");
        Add(Category.Apps, "exe dll msi msix msixbundle appx appxbundle sys ocx com bat cmd ps1 apk msp");
        return d.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    }
    static readonly FrozenDictionary<string, Category>.AlternateLookup<ReadOnlySpan<char>> Lookup = Map.GetAlternateLookup<ReadOnlySpan<char>>();

    public ReadOnlySpan<char> Ext(int i)
    {
        var n = Name(i); int dot = n.LastIndexOf('.');
        return dot <= 0 || n.Length - dot - 1 > 12 ? default : n[(dot + 1)..];
    }

    /// <summary>Fills in everything derived from the scan. Call once after building or loading.</summary>
    public FileIndex Finish()
    {
        Cat = new byte[Count]; Gone = new bool[Count]; Ticked = new bool[Count];
        Chunks.For(Count, (a, b) => { for (int i = a; i < b; i++) Cat[i] = (byte)(Lookup.TryGetValue(Ext(i), out var c) ? c : Category.Other); });
        return this;
    }

    // ---- sort orders: computed once per column, so filtering a sorted list never needs to sort again ----
    readonly Lazy<int[]>[] orders;
    public FileIndex()
    {
        orders = [Lz(() => Enumerable.Range(0, Count).ToArray()), Lz(ByName), Lz(ByModified), Lz(ByType), Lz(ByFolder)];
        static Lazy<int[]> Lz(Func<int[]> f) => new(f);
    }
    public int[] Order(SortKey k) => orders[(int)k].Value;

    int[] ByName()
    {
        var prefix = new ulong[Count];
        Chunks.For(Count, (a, b) =>
        {
            for (int i = a; i < b; i++)
            {
                var n = Name(i); ulong k = 0;
                for (int c = 0; c < 4; c++) k = k << 16 | (c < n.Length ? char.ToUpperInvariant(n[c]) : '\0');
                prefix[i] = k;
            }
        });
        return ParallelSort.Run(Count, (x, y) =>
        {
            int c = prefix[x].CompareTo(prefix[y]);
            if (c == 0) c = Name(x).CompareTo(Name(y), StringComparison.OrdinalIgnoreCase);
            return c != 0 ? c : x.CompareTo(y);
        });
    }
    int[] ByModified() => ParallelSort.Run(Count, (x, y) => { int c = Modified[x].CompareTo(Modified[y]); return c != 0 ? c : x.CompareTo(y); });
    int[] ByType() => ParallelSort.Run(Count, (x, y) => { int c = Ext(x).CompareTo(Ext(y), StringComparison.OrdinalIgnoreCase); return c != 0 ? c : x.CompareTo(y); });
    int[] ByFolder()
    {
        var paths = new string[DirParent.Length];
        Chunks.For(paths.Length, (a, b) => { for (int d = a; d < b; d++) paths[d] = DirPath(d); });
        var sorted = ParallelSort.Run(paths.Length, (x, y) => string.Compare(paths[x], paths[y], StringComparison.OrdinalIgnoreCase));
        var rank = new int[paths.Length];
        for (int r = 0; r < sorted.Length; r++) rank[sorted[r]] = r;
        return ParallelSort.Run(Count, (x, y) => { int c = rank[FileDir[x]].CompareTo(rank[FileDir[y]]); return c != 0 ? c : x.CompareTo(y); });
    }

    // ---- transfer between the scan helper and the window ----
    public void Write(Stream s)
    {
        using var w = new BinaryWriter(s, System.Text.Encoding.UTF8, true);
        w.Write(Root); w.Write(Blocked); w.Write(Fast);
        Put(w, DirParent); Put(w, DirOff); Put(w, DirChars); Put(w, FileDir); Put(w, NameOff); Put(w, NameChars);
        Put(w, Size); Put(w, Logical); Put(w, Modified); Put(w, Links); Put(w, Flags);
    }
    public static FileIndex Read(Stream s)
    {
        using var r = new BinaryReader(s, System.Text.Encoding.UTF8, true);
        return new FileIndex
        {
            Root = r.ReadString(), Blocked = r.ReadInt32(), Fast = r.ReadBoolean(),
            DirParent = Get<int>(r), DirOff = Get<int>(r), DirChars = Get<char>(r), FileDir = Get<int>(r), NameOff = Get<int>(r), NameChars = Get<char>(r),
            Size = Get<long>(r), Logical = Get<long>(r), Modified = Get<long>(r), Links = Get<ushort>(r), Flags = Get<byte>(r),
        };
    }
    const int Block = 1 << 20;
    static void Put<T>(BinaryWriter w, T[] a) where T : unmanaged
    {
        w.Write(a.Length); w.Flush();
        var b = MemoryMarshal.AsBytes(a.AsSpan());
        for (; b.Length > 0; b = b[Math.Min(Block, b.Length)..]) w.BaseStream.Write(b[..Math.Min(Block, b.Length)]);
    }
    static T[] Get<T>(BinaryReader r) where T : unmanaged
    {
        var a = GC.AllocateUninitializedArray<T>(r.ReadInt32());
        r.BaseStream.ReadExactly(MemoryMarshal.AsBytes(a.AsSpan()));
        return a;
    }
}

public static class Chunks
{
    public static void For(int count, Action<int, int> body)
    {
        int n = Math.Max(1, Math.Min(Environment.ProcessorCount * 2, count / 4096 + 1));
        Parallel.For(0, n, c => body((int)((long)count * c / n), (int)((long)count * (c + 1) / n)));
    }
}

static class ParallelSort
{
    /// <summary>Sorts 0..count-1: pieces in parallel, then parallel merges.</summary>
    public static int[] Run(int count, Comparison<int> cmp)
    {
        var a = new int[count];
        for (int i = 0; i < count; i++) a[i] = i;
        int parts = count < 20000 ? 1 : 16;
        int At(int p) => (int)((long)count * Math.Min(p, parts) / parts);
        Parallel.For(0, parts, p => a.AsSpan(At(p), At(p + 1) - At(p)).Sort(cmp));
        var b = new int[count];
        for (int w = 1; w < parts; w *= 2)
        {
            Parallel.For(0, parts / (2 * w), g =>
            {
                int lo = At(g * 2 * w), mid = At(g * 2 * w + w), hi = At(g * 2 * w + 2 * w), i = lo, j = mid, k = lo;
                while (i < mid && j < hi) b[k++] = cmp(a[i], a[j]) <= 0 ? a[i++] : a[j++];
                Array.Copy(a, i, b, k, mid - i); k += mid - i;
                Array.Copy(a, j, b, k, hi - j);
            });
            (a, b) = (b, a);
        }
        return a;
    }
}
