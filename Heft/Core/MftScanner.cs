using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Heft.Core;

/// <summary>
/// The fast scan. NTFS keeps one record per file in a master table; this reads that table straight off the volume
/// and never opens a folder. Needs administrator rights. Strictly read-only.
/// </summary>
public static unsafe class MftScanner
{
    struct Rec
    {
        public long Name, Size, Alloc, Wof, Modified; // Name: chunk << 40 | offset << 8 | length
        public int Parent; public ushort Links; public byte Flags;
    }
    const byte Present = 1, IsDir = 2, Cloud = 4;
    readonly record struct Run(long Vcn, long Lcn, long Len);
    readonly record struct Chunk(long Offset, int Bytes, long First);
    readonly record struct Extra(int Target, int Parent, long Name);

    public static FileIndex Scan(string root, Action<int>? progress = null, CancellationToken ct = default)
    {
        var device = $@"\\.\{root[0]}:";
        // Ask Windows to write out pending changes first, so files deleted a moment ago don't reappear.
        using (var f = Native.CreateFile(device, Native.ReadWrite, Native.ShareAll, 0, Native.OpenExisting, 0, 0))
            if (!f.IsInvalid) Native.FlushFileBuffers(f);

        using var vol = Open(device);
        long* v = stackalloc long[16];
        if (!Native.DeviceIoControl(vol, 0x00090064, null, 0, v, 128, out _, 0)) throw new Win32Exception();
        int cluster = (int)((uint*)v)[11], recSize = (int)((uint*)v)[12];
        long mftBytes = v[7], mftLcn = v[8];
        if (cluster < recSize || recSize < 1024) throw new NotSupportedException("Unusual NTFS layout.");

        var runs = MftRuns(vol, mftLcn, cluster, recSize, mftBytes);
        var chunks = new List<Chunk>();
        const int Max = 2 << 20;
        foreach (var r in runs)
            for (long at = 0, len = r.Len * cluster; at < len;)
            {
                long pos = r.Vcn * cluster + at; if (pos >= mftBytes) break;
                int step = (int)Math.Min(Math.Max(Max / cluster, 1) * (long)cluster, len - at);
                chunks.Add(new(r.Lcn * cluster + at, step, pos / recSize));
                at += step;
            }

        var recs = new Rec[mftBytes / recSize];
        var pools = new char[chunks.Count][];
        var extras = new List<Extra>();
        int next = -1, done = 0;
        Exception? fail = null;
        int workers = Math.Min(Environment.ProcessorCount, 12);
        int biggest = chunks.Max(c => c.Bytes);
        var threads = new Thread[workers];
        for (int t = 0; t < workers; t++)
        {
            threads[t] = new Thread(() =>
            {
                byte* buf = (byte*)NativeMemory.AlignedAlloc((nuint)biggest, 4096);
                try
                {
                    using var h = Open(device);
                    var names = new char[1 << 16]; var mine = new List<Extra>();
                    while (fail == null && !ct.IsCancellationRequested)
                    {
                        int c = Interlocked.Increment(ref next); if (c >= chunks.Count) break;
                        var ch = chunks[c];
                        ReadAt(h, ch.Offset, buf, ch.Bytes);
                        int used = 0;
                        for (int i = 0; i < ch.Bytes / recSize && ch.First + i < recs.Length; i++)
                            Parse(buf + (long)i * recSize, recSize, (int)(ch.First + i), recs, c, ref names, ref used, mine);
                        pools[c] = names.AsSpan(0, used).ToArray();
                        progress?.Invoke(Interlocked.Increment(ref done) * 100 / chunks.Count);
                    }
                    lock (extras) extras.AddRange(mine);
                }
                catch (Exception e) { fail = e; }
                finally { NativeMemory.AlignedFree(buf); }
            }) { IsBackground = true };
            threads[t].Start();
        }
        foreach (var t in threads) t.Join();
        ct.ThrowIfCancellationRequested();
        if (fail != null) throw new IOException("Could not read the file table: " + fail.Message, fail);

        foreach (var e in extras.OrderBy(e => e.Name))
        {
            ref var r = ref recs[e.Target];
            if (r.Name == 0) { r.Name = e.Name; r.Parent = e.Parent; }
            r.Links++;
        }
        return Build(root, recs, pools);
    }

    static SafeFileHandle Open(string device)
    {
        var h = Native.CreateFile(device, Native.Read, Native.ShareAll, 0, Native.OpenExisting, Native.NoBuffering, 0);
        return h.IsInvalid ? throw new Win32Exception() : h;
    }

    static void ReadAt(SafeFileHandle h, long offset, byte* buf, int len)
    {
        for (int at = 0; at < len;)
        {
            NativeOverlapped ov = default;
            ov.OffsetLow = (int)(offset + at); ov.OffsetHigh = (int)((offset + at) >> 32);
            if (!Native.ReadFile(h, buf + at, len - at, out int got, &ov)) throw new Win32Exception();
            if (got == 0) throw new EndOfStreamException();
            at += got;
        }
    }

    static bool Fixup(byte* p, int size)
    {
        if (*(uint*)p != 0x454C4946) return false; // "FILE"
        int ofs = *(ushort*)(p + 4), cnt = *(ushort*)(p + 6);
        if (cnt < 2 || ofs + cnt * 2 > size || (cnt - 1) * 512 > size) return false;
        ushort usn = *(ushort*)(p + ofs);
        for (int i = 1; i < cnt; i++)
        {
            var end = (ushort*)(p + i * 512 - 2);
            if (*end != usn) return false;
            *end = *(ushort*)(p + ofs + i * 2);
        }
        return true;
    }

    /// <summary>Finds where the table itself lives on disk. It can be split into pieces like any other file.</summary>
    static List<Run> MftRuns(SafeFileHandle vol, long lcn, int cluster, int recSize, long mftBytes)
    {
        int len = Math.Max(cluster, 4096);
        byte* p = (byte*)NativeMemory.AlignedAlloc((nuint)len, 4096);
        byte* q = (byte*)NativeMemory.AlignedAlloc((nuint)len, 4096);
        try
        {
            ReadAt(vol, lcn * cluster, p, len);
            if (!Fixup(p, recSize)) throw new InvalidDataException("File table header is unreadable.");
            var runs = new List<Run>(); var more = new List<long>();
            void Collect(byte* rec, bool list)
            {
                for (int o = *(ushort*)(rec + 0x14); o + 24 <= recSize;)
                {
                    uint type = *(uint*)(rec + o); int alen = *(int*)(rec + o + 4);
                    if (type == 0xFFFFFFFF || alen < 24 || o + alen > recSize) break;
                    byte* a = rec + o;
                    if (type == 0x80 && a[8] != 0 && a[9] == 0) Decode(a, alen, runs);
                    if (type == 0x20 && list)
                    {
                        if (a[8] != 0) throw new NotSupportedException("File table is too fragmented.");
                        byte* c = a + *(ushort*)(a + 0x14), end = c + *(int*)(a + 0x10);
                        if (end > a + alen) break;
                        for (; c + 26 <= end && *(ushort*)(c + 4) >= 26; c += *(ushort*)(c + 4))
                            if (*(uint*)c == 0x80 && (*(long*)(c + 16) & 0xFFFFFFFFFFFF) is > 0 and var n && !more.Contains(n)) more.Add(n);
                    }
                    o += alen;
                }
            }
            Collect(p, true);
            foreach (var n in more)
            {
                long vcn = n * recSize / cluster;
                var r = runs.FirstOrDefault(r => vcn >= r.Vcn && vcn < r.Vcn + r.Len);
                if (r.Len == 0) throw new InvalidDataException("File table map is incomplete.");
                ReadAt(vol, (r.Lcn + vcn - r.Vcn) * cluster, q, len);
                byte* rec = q + n * recSize % cluster;
                if (!Fixup(rec, recSize)) throw new InvalidDataException("File table map is unreadable.");
                Collect(rec, false);
            }
            runs.Sort((a, b) => a.Vcn.CompareTo(b.Vcn));
            long covered = 0;
            foreach (var r in runs) { if (r.Vcn != covered) throw new InvalidDataException("File table map has a gap."); covered += r.Len; }
            if (covered * cluster < mftBytes) throw new InvalidDataException("File table map is too short.");
            return runs;
        }
        finally { NativeMemory.AlignedFree(p); NativeMemory.AlignedFree(q); }
    }

    static void Decode(byte* a, int alen, List<Run> runs)
    {
        long vcn = *(long*)(a + 0x10), lcn = 0;
        byte* p = a + *(ushort*)(a + 0x20), end = a + alen;
        while (p < end && *p != 0)
        {
            int ln = *p & 15, on = *p >> 4; p++;
            if (p + ln + on > end || ln == 0 || ln > 8 || on is 0 or > 8) throw new InvalidDataException("Bad file table map.");
            long len = 0, ofs = 0;
            for (int i = 0; i < ln; i++) len |= (long)p[i] << (8 * i);
            for (int i = 0; i < on; i++) ofs |= (long)p[ln + i] << (8 * i);
            if (on < 8 && (p[ln + on - 1] & 0x80) != 0) ofs |= -1L << (8 * on);
            p += ln + on; lcn += ofs;
            runs.Add(new(vcn, lcn, len)); vcn += len;
        }
    }

    static void Parse(byte* p, int size, int rec, Rec[] recs, int pool, ref char[] names, ref int used, List<Extra> extras)
    {
        if (!Fixup(p, size)) return;
        int flags = *(ushort*)(p + 0x16); if ((flags & 1) == 0) return;
        ulong baseRef = *(ulong*)(p + 0x20);
        bool ext = baseRef != 0;
        long target = ext ? (long)(baseRef & 0xFFFFFFFFFFFF) : rec;
        if (target >= recs.Length) return;
        ref var r = ref recs[target];
        byte f = (byte)(Present | ((flags & 2) != 0 ? IsDir : 0));

        for (int o = *(ushort*)(p + 0x14); o + 24 <= size;)
        {
            uint type = *(uint*)(p + o); int len = *(int*)(p + o + 4);
            if (type == 0xFFFFFFFF || len < 24 || o + len > size) break;
            byte* a = p + o; o += len;
            bool resident = a[8] == 0; int nameLen = a[9];
            int vlen = resident ? *(int*)(a + 0x10) : 0, vofs = resident ? *(ushort*)(a + 0x14) : 0;
            if (resident && (vlen < 0 || vofs + vlen > len)) continue;
            byte* c = a + vofs;
            switch (type)
            {
                case 0x10 when resident && vlen >= 0x24: r.Modified = *(long*)(c + 8); break;
                case 0x30 when resident && vlen >= 0x42 && c[0x41] != 2: // skip old 8.3 aliases
                    int n = c[0x40]; if (n == 0 || 0x42 + n * 2 > vlen) break;
                    if (used + n > names.Length) Array.Resize(ref names, names.Length * 2);
                    new ReadOnlySpan<char>(c + 0x42, n).CopyTo(names.AsSpan(used));
                    long nameRef = (long)pool << 40 | (long)used << 8 | (uint)n; used += n;
                    int parent = (int)(*(long*)c & 0xFFFFFFFFFFFF);
                    if (ext) extras.Add(new((int)target, parent, nameRef));
                    else { if (r.Name == 0) { r.Name = nameRef; r.Parent = parent; } r.Links++; }
                    break;
                case 0x80 when nameLen == 0:
                    if (resident) r.Size = r.Alloc = vlen;
                    else if (len >= 0x40 && *(long*)(a + 0x10) == 0)
                    {
                        r.Size = *(long*)(a + 0x30);
                        r.Alloc = (*(ushort*)(a + 0x0C) & 0x80FF) != 0 && len >= 0x48 ? *(long*)(a + 0x40) : *(long*)(a + 0x28);
                    }
                    break;
                case 0x80 when !resident && nameLen == 17 && len >= 0x40 && *(long*)(a + 0x10) == 0
                    && new ReadOnlySpan<char>(a + *(ushort*)(a + 10), 17).SequenceEqual("WofCompressedData"):
                    r.Wof = *(long*)(a + 0x28); break;
                case 0xC0 when resident && vlen >= 4:
                    if ((*(uint*)c & 0xFFFF0FFF) == 0x9000001A) f |= Cloud; break;
            }
        }
        if (!ext) r.Flags = f;
    }

    static FileIndex Build(string root, Rec[] recs, char[][] pools)
    {
        ReadOnlySpan<char> NameOf(long n) => pools[(int)(n >> 40)].AsSpan((int)(n >> 8), (int)(n & 0xFF));
        bool win = Protected.HasWindows(root);

        // Work out which folders are listed. depth: 0 unknown, -1 left out, otherwise depth + 1.
        const int Root = 5;
        var depth = new int[recs.Length]; depth[Root] = 1;
        var stack = new Stack<int>();
        string PathOf(int d)
        {
            var parts = new List<string>();
            for (; d != Root; d = recs[d].Parent) parts.Add(NameOf(recs[d].Name).ToString());
            parts.Reverse(); return root + string.Join('\\', parts);
        }
        for (int i = 0; i < recs.Length; i++)
        {
            if ((recs[i].Flags & IsDir) == 0 || depth[i] != 0) continue;
            int d = i;
            while (depth[d] == 0)
            {
                stack.Push(d);
                int up = recs[d].Parent;
                if (recs[d].Name == 0 || (uint)up >= recs.Length || (recs[up].Flags & IsDir) == 0 || stack.Count > 2000) { depth[d] = -1; break; }
                d = up;
            }
            while (stack.TryPop(out d))
            {
                if (depth[d] != 0) continue;
                int up = depth[recs[d].Parent];
                int me = d;
                depth[d] = up < 0 || Protected.Dir(NameOf(recs[d].Name), up, win, () => PathOf(me)) ? -1 : up + 1;
            }
        }

        var ix = new FileIndex { Root = root, Fast = true };
        var dirs = new List<int>();
        for (int i = 0; i < recs.Length; i++) if (depth[i] > 0) dirs.Add(i);
        var dirArr = dirs.ToArray();
        Array.Sort(dirArr.Select(d => depth[d]).ToArray(), dirArr); // parents before children
        var id = new int[recs.Length];
        ix.DirParent = new int[dirArr.Length]; ix.DirOff = new int[dirArr.Length + 1];
        for (int k = 0; k < dirArr.Length; k++)
        {
            int d = dirArr[k]; id[d] = k;
            ix.DirParent[k] = k == 0 ? 0 : id[recs[d].Parent];
            ix.DirOff[k + 1] = ix.DirOff[k] + (k == 0 ? 0 : (int)(recs[d].Name & 0xFF));
        }
        ix.DirChars = new char[ix.DirOff[^1]];
        for (int k = 1; k < dirArr.Length; k++) NameOf(recs[dirArr[k]].Name).CopyTo(ix.DirChars.AsSpan(ix.DirOff[k]));

        static long OnDisk(in Rec r) => Math.Min(r.Size, r.Wof > 0 ? r.Wof : r.Alloc);
        var files = new List<int>();
        for (int i = 24; i < recs.Length; i++)
        {
            ref var r = ref recs[i];
            if ((r.Flags & (Present | IsDir)) != Present || r.Name == 0 || (uint)r.Parent >= recs.Length || depth[r.Parent] <= 0) continue;
            if (Protected.File(NameOf(r.Name), depth[r.Parent] - 1)) continue;
            files.Add(i);
        }
        var order = files.ToArray();
        var keys = new long[order.Length];
        for (int k = 0; k < keys.Length; k++) keys[k] = -OnDisk(recs[order[k]]);
        Array.Sort(keys, order);

        int nf = order.Length;
        ix.FileDir = new int[nf]; ix.NameOff = new int[nf + 1]; ix.Size = new long[nf]; ix.Logical = new long[nf];
        ix.Modified = new long[nf]; ix.Links = new ushort[nf]; ix.Flags = new byte[nf];
        for (int k = 0; k < nf; k++) ix.NameOff[k + 1] = ix.NameOff[k] + (int)(recs[order[k]].Name & 0xFF);
        ix.NameChars = new char[ix.NameOff[nf]];
        Chunks.For(nf, (a, b) =>
        {
            for (int k = a; k < b; k++)
            {
                ref var r = ref recs[order[k]];
                NameOf(r.Name).CopyTo(ix.NameChars.AsSpan(ix.NameOff[k]));
                ix.FileDir[k] = id[r.Parent]; ix.Size[k] = OnDisk(r); ix.Logical[k] = r.Size;
                ix.Modified[k] = r.Modified; ix.Links[k] = r.Links;
                if ((r.Flags & Cloud) != 0 && r.Alloc == 0 && r.Size > 0) ix.Flags[k] = (byte)FileFlags.OnlineOnly;
            }
        });
        return ix;
    }
}
