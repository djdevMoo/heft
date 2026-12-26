using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Heft.Core;

public sealed record DeleteFailure(string Path, string Reason);
public sealed class DeleteReport
{
    public HashSet<string> Removed = new(StringComparer.OrdinalIgnoreCase);
    public List<DeleteFailure> Failed = [];
    public List<string> BinPaths = [];
}
public sealed record BinInfo(long Used, long Capacity, bool Disabled); // Capacity -1: unknown

/// <summary>Moves files to the Recycle Bin. Anything Windows would erase for good instead is refused.</summary>
public static class Recycler
{
    const uint Flags = 0x40 /*allow undo*/ | 0x10 /*no confirmation: the app asks*/ | 0x4 /*silent*/ | 0x400 /*no error popups*/
        | 0x2000 /*only the files picked, no companions*/ | 0x40000 /*let Windows ask for approval if needed*/ | 0x80000 /*recycle on delete*/ | 0x20000000 /*Explorer undo*/;
    const uint RecycleIfPossible = 0x80;

    public static unsafe BinInfo Bin(string root)
    {
        long used = 0, cap = -1; bool off = false;
        var q = new QueryInfo { Size = sizeof(QueryInfo) };
        if (SHQueryRecycleBin(root, ref q) == 0) used = q.Bytes;
        char* buf = stackalloc char[64];
        if (Native.GetVolumeName(root, buf, 64))
        {
            var v = new string(buf); var guid = v[v.IndexOf('{')..(v.IndexOf('}') + 1)];
            using var k = Registry.CurrentUser.OpenSubKey($@"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket\Volume\{guid}");
            if (k?.GetValue("MaxCapacity") is int mb) cap = (long)(uint)mb << 20;
            off = k?.GetValue("NukeOnDelete") is 1;
        }
        return new(used, cap, off);
    }

    public static Task<DeleteReport> DeleteAsync(IReadOnlyList<string> paths, nint owner, Action<int>? progress = null)
    {
        var tcs = new TaskCompletionSource<DeleteReport>();
        var t = new Thread(() => { try { tcs.SetResult(Delete(paths, owner, progress)); } catch (Exception e) { tcs.SetException(e); } }) { IsBackground = true };
        t.SetApartmentState(ApartmentState.STA); t.Start();
        return tcs.Task;
    }

    static DeleteReport Delete(IReadOnlyList<string> paths, nint owner, Action<int>? progress)
    {
        var rep = new DeleteReport();
        var left = new List<string>();
        var bins = paths.Select(p => Path.GetPathRoot(p)!).Distinct().ToDictionary(r => r, Bin);
        foreach (var p in paths)
        {
            var bin = bins[Path.GetPathRoot(p)!];
            if (Protected.FullPath(p)) rep.Failed.Add(new(p, "Windows system file"));
            else if (bin.Disabled) rep.Failed.Add(new(p, "The Recycle Bin is turned off for this drive"));
            else if (!File.Exists(p))
            {
                if (Directory.Exists(Path.GetDirectoryName(p))) rep.Removed.Add(p); // already gone
                else rep.Failed.Add(new(p, "Heft can't reach this file"));
            }
            else if (bin.Capacity >= 0 && new FileInfo(p).Length > bin.Capacity) rep.Failed.Add(new(p, "Too big for the Recycle Bin"));
            else left.Add(p);
        }

        // Windows abandons the rest of a batch when one file is refused, so carry on with whatever is left.
        while (left.Count > 0)
        {
            var sink = new Sink(progress);
            var op = (IFileOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(new("3ad05575-8857-4850-9277-11b85bdb8e09"))!)!;
            var tooLong = new List<string>();
            try
            {
                op.SetOperationFlags(Flags);
                if (owner != 0) op.SetOwnerWindow(owner);
                op.Advise(sink, out _);
                foreach (var p in left)
                {
                    if (SHCreateItemFromParsingName(p, 0, typeof(IShellItem).GUID, out var item) != 0) { tooLong.Add(p); continue; }
                    op.DeleteItem(item, null);
                }
                op.PerformOperations();
            }
            finally { Marshal.FinalReleaseComObject(op); }

            rep.BinPaths.AddRange(sink.BinPaths);
            var again = new List<string>();
            foreach (var p in left)
            {
                if (!File.Exists(p)) rep.Removed.Add(p);
                else if (tooLong.Contains(p)) rep.Failed.Add(new(p, "Windows can't open this path"));
                else if (sink.Refused.Contains(p)) rep.Failed.Add(new(p, "Can't go to the Recycle Bin, so it was left alone"));
                else if (sink.Results.TryGetValue(p, out int hr)) rep.Failed.Add(new(p, Explain(hr)));
                else again.Add(p);
            }
            if (again.Count == left.Count)
            {
                rep.Failed.AddRange(again.Select(p => new DeleteFailure(p, "Windows didn't delete it")));
                break;
            }
            left = again;
        }
        return rep;
    }

    static string Explain(int hr) => (uint)hr switch
    {
        0x80270020 or 0x80070020 or 0x80070021 or 0x80270027 => "In use by another program",
        0x80270021 or 0x80070005 or 0x80270022 or 0x80270023 or 0x80270024 => "Windows didn't allow it",
        0x80270000 or 0x800704C7 => "Cancelled",
        _ => hr >= 0 ? "Skipped by Windows" : $"Windows error 0x{hr:X8}",
    };

    sealed class Sink(Action<int>? progress) : IFileOperationProgressSink
    {
        public readonly HashSet<string> Refused = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, int> Results = new(StringComparer.OrdinalIgnoreCase);
        public readonly List<string> BinPaths = [];

        static string PathOf(IShellItem i)
        {
            if (i.GetDisplayName(0x80058000, out nint s) != 0) return "";
            try { return Marshal.PtrToStringUni(s) ?? ""; } finally { Marshal.FreeCoTaskMem(s); }
        }
        public int PreDeleteItem(uint flags, IShellItem item)
        {
            if ((flags & RecycleIfPossible) != 0) return 0;
            Refused.Add(PathOf(item));
            return unchecked((int)0x80004004); // stop: this one would be erased for good
        }
        public int PostDeleteItem(uint flags, IShellItem item, int hr, IShellItem? moved)
        {
            Results[PathOf(item)] = hr;
            if (moved != null) BinPaths.Add(PathOf(moved));
            return 0;
        }
        public int UpdateProgress(uint total, uint done) { if (total > 0) progress?.Invoke((int)(done * 100L / total)); return 0; }
        public int StartOperations() => 0;
        public int FinishOperations(int hr) => 0;
        public int PreRenameItem(uint f, IShellItem i, nint n) => 0;
        public int PostRenameItem(uint f, IShellItem i, nint n, int hr, IShellItem? c) => 0;
        public int PreMoveItem(uint f, IShellItem i, IShellItem d, nint n) => 0;
        public int PostMoveItem(uint f, IShellItem i, IShellItem d, nint n, int hr, IShellItem? c) => 0;
        public int PreCopyItem(uint f, IShellItem i, IShellItem d, nint n) => 0;
        public int PostCopyItem(uint f, IShellItem i, IShellItem d, nint n, int hr, IShellItem? c) => 0;
        public int PreNewItem(uint f, IShellItem d, nint n) => 0;
        public int PostNewItem(uint f, IShellItem d, nint n, nint t, uint a, int hr, IShellItem? c) => 0;
        public int ResetTimer() => 0;
        public int PauseTimer() => 0;
        public int ResumeTimer() => 0;
    }

    struct QueryInfo { public int Size; public long Bytes, Items; }
    [DllImport("shell32", EntryPoint = "SHQueryRecycleBinW", CharSet = CharSet.Unicode)] static extern int SHQueryRecycleBin(string root, ref QueryInfo info);
    [DllImport("shell32", CharSet = CharSet.Unicode)]
    static extern int SHCreateItemFromParsingName(string path, nint ctx, in Guid iid, [MarshalAs(UnmanagedType.Interface)] out IShellItem item);
}

[ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IShellItem
{
    [PreserveSig] int BindToHandler(nint ctx, in Guid bhid, in Guid iid, out nint obj);
    [PreserveSig] int GetParent(out nint parent);
    [PreserveSig] int GetDisplayName(uint kind, out nint name);
    [PreserveSig] int GetAttributes(uint mask, out uint attrs);
    [PreserveSig] int Compare(nint other, uint hint, out int order);
}

[ComImport, Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IFileOperation
{
    void Advise(IFileOperationProgressSink sink, out uint cookie);
    void Unadvise(uint cookie);
    void SetOperationFlags(uint flags);
    void SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string msg);
    void SetProgressDialog(nint dlg);
    void SetProperties(nint props);
    void SetOwnerWindow(nint hwnd);
    void ApplyPropertiesToItem(IShellItem i);
    void ApplyPropertiesToItems(nint i);
    void RenameItem(IShellItem i, [MarshalAs(UnmanagedType.LPWStr)] string n, IFileOperationProgressSink? s);
    void RenameItems(nint i, [MarshalAs(UnmanagedType.LPWStr)] string n);
    void MoveItem(IShellItem i, IShellItem d, [MarshalAs(UnmanagedType.LPWStr)] string? n, IFileOperationProgressSink? s);
    void MoveItems(nint i, IShellItem d);
    void CopyItem(IShellItem i, IShellItem d, [MarshalAs(UnmanagedType.LPWStr)] string? n, IFileOperationProgressSink? s);
    void CopyItems(nint i, IShellItem d);
    void DeleteItem(IShellItem i, IFileOperationProgressSink? s);
    void DeleteItems(nint i);
    void NewItem(IShellItem d, uint a, [MarshalAs(UnmanagedType.LPWStr)] string n, [MarshalAs(UnmanagedType.LPWStr)] string? t, IFileOperationProgressSink? s);
    [PreserveSig] int PerformOperations();
    [PreserveSig] int GetAnyOperationsAborted(out int aborted);
}

[ComImport, Guid("04b0f1a7-9490-44bc-96e1-4296a31252e2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IFileOperationProgressSink
{
    [PreserveSig] int StartOperations();
    [PreserveSig] int FinishOperations(int hr);
    [PreserveSig] int PreRenameItem(uint f, IShellItem i, nint n);
    [PreserveSig] int PostRenameItem(uint f, IShellItem i, nint n, int hr, IShellItem? c);
    [PreserveSig] int PreMoveItem(uint f, IShellItem i, IShellItem d, nint n);
    [PreserveSig] int PostMoveItem(uint f, IShellItem i, IShellItem d, nint n, int hr, IShellItem? c);
    [PreserveSig] int PreCopyItem(uint f, IShellItem i, IShellItem d, nint n);
    [PreserveSig] int PostCopyItem(uint f, IShellItem i, IShellItem d, nint n, int hr, IShellItem? c);
    [PreserveSig] int PreDeleteItem(uint f, IShellItem i);
    [PreserveSig] int PostDeleteItem(uint f, IShellItem i, int hr, IShellItem? c);
    [PreserveSig] int PreNewItem(uint f, IShellItem d, nint n);
    [PreserveSig] int PostNewItem(uint f, IShellItem d, nint n, nint t, uint a, int hr, IShellItem? c);
    [PreserveSig] int UpdateProgress(uint total, uint done);
    [PreserveSig] int ResetTimer();
    [PreserveSig] int PauseTimer();
    [PreserveSig] int ResumeTimer();
}
