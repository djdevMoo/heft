using System.Diagnostics;
using Heft.Core;

// Heft.Tests            : engine and Recycle Bin tests, on dummy files only
// Heft.Tests --mft FILE : compares the fast scan with the standard scan (run as administrator, read-only)
int failed = 0;
var log = args is ["--mft", var o] ? new StreamWriter(o) { AutoFlush = true } : Console.Out;
void Check(string what, bool ok, string detail = "") { if (!ok) failed++; log.WriteLine($"{(ok ? "PASS" : "FAIL")}  {what} {detail}"); }
void Info(string s) => log.WriteLine("      " + s);
double Ms(Action a) { var s = Stopwatch.StartNew(); a(); return s.Elapsed.TotalMilliseconds; }

if (args is ["--mft", _])
{
    try { Mft(); } catch (Exception e) { log.WriteLine("FAIL  " + e); }
    log.WriteLine($"DONE failed={failed}"); log.Dispose();
    return failed;
}

var dir = Path.Combine(Path.GetTempPath(), "heft-test-" + Guid.NewGuid().ToString("N")[..8]);
Directory.CreateDirectory(dir);
try
{
    // ---- protected paths ----
    foreach (var p in new[] { @"C:\Windows\notepad.exe", @"C:\windows\System32\a.dll", @"C:\pagefile.sys", @"C:\hiberfil.sys", @"C:\ProgramData\Microsoft\Windows\x", @"C:\Users\a\NTUSER.DAT", @"C:\Users\a\AppData\Roaming\Microsoft\Protect\k", @"C:\$Recycle.Bin\x", @"C:\Temp\..\Windows\x.dll" })
        Check("protected", Protected.FullPath(p), p);
    foreach (var p in new[] { @"C:\Users\a\Videos\pagefile.sys.mp4", @"C:\Users\a\Windows\x.txt", @"C:\Program Files\App\a.exe", @"C:\Games\Boot\x", @"C:\Users\a\Protect\x" })
        Check("not protected", !Protected.FullPath(p), p);

    // ---- drives ----
    var drives = Drive.Internal();
    Check("C: is offered, USB D: is not", drives.Any(d => d.Root == @"C:\") && drives.All(d => d.Root != @"D:\"), string.Join(", ", drives));

    // ---- walker + search on a known tree ----
    var rnd = new Random(7); var truth = new List<(string Path, long Size, DateTime When)>();
    string[] exts = ["mp4", "jpg", "txt", "zip", "exe", "bin", "MP4"];
    for (int i = 0; i < 600; i++)
    {
        var sub = Path.Combine(dir, "tree", "Folder " + i % 7, i % 3 == 0 ? "Deep Ünï" : "x" + i % 5); Directory.CreateDirectory(sub);
        var f = Path.Combine(sub, $"{(i % 2 == 0 ? "Clip" : "note")}{i}.{exts[i % 7]}");
        File.WriteAllBytes(f, new byte[rnd.Next(0, 9000)]);
        var when = DateTime.UtcNow.AddDays(-rnd.Next(0, 900)); File.SetLastWriteTimeUtc(f, when);
        truth.Add((f, new FileInfo(f).Length, File.GetLastWriteTimeUtc(f)));
    }
    var ix = FolderWalker.Scan(@"C:\", start: Path.Combine(dir, "tree")).Finish();
    Check("finds every file", Enumerable.Range(0, ix.Count).Select(ix.FullPath).ToHashSet().SetEquals(truth.Select(t => t.Path)), $"{ix.Count}");
    var ms = new MemoryStream(); ix.Write(ms); ms.Position = 0; var back = FileIndex.Read(ms).Finish();
    Check("survives transfer", Enumerable.Range(0, ix.Count).All(i => back.FullPath(i) == ix.FullPath(i) && back.Size[i] == ix.Size[i] && back.Modified[i] == ix.Modified[i]));

    void Q(string what, Query q, Func<(string Path, long Size, DateTime When), bool> want, Comparison<int>? sorted = null)
    {
        var r = Search.Run(ix, q); var exp = truth.Where(want).ToList();
        Check("query " + what, r.Items.Select(ix.FullPath).ToHashSet().SetEquals(exp.Select(t => t.Path)) && r.Items.Length == exp.Count && r.Total == exp.Sum(t => t.Size), $"{r.Items.Length} hits");
        if (sorted != null) Check("  in order", r.Items.Zip(r.Items.Skip(1)).All(p => sorted(p.First, p.Second) <= 0));
    }
    var ci = StringComparison.OrdinalIgnoreCase;
    Q("everything, largest first", new(), _ => true, (a, b) => ix.Size[b].CompareTo(ix.Size[a]));
    Q("everything, smallest first", new(Reverse: true), _ => true, (a, b) => ix.Size[a].CompareTo(ix.Size[b]));
    Q("by name", new(Sort: SortKey.Name), _ => true, (a, b) => ix.Name(a).CompareTo(ix.Name(b), ci));
    Q("by date", new(Sort: SortKey.Modified), _ => true, (a, b) => ix.Modified[a].CompareTo(ix.Modified[b]));
    Q("by folder", new(Sort: SortKey.Folder), _ => true, (a, b) => string.Compare(ix.DirPath(ix.FileDir[a]), ix.DirPath(ix.FileDir[b]), ci));
    Q("by type", new(Sort: SortKey.Type), _ => true, (a, b) => ix.Ext(a).CompareTo(ix.Ext(b), ci));
    Q("name text", new("CLIP1"), t => Path.GetFileName(t.Path).Contains("clip1", ci));
    Q("two words, one in folder", new("clip deep"), t => t.Path.Contains("clip", ci) && t.Path.Contains("deep", ci));
    Q("path with backslash", new(@"3\x"), t => t.Path.Contains(@"3\x", ci));
    Q("accents", new("ÜNÏ"), t => t.Path.Contains("ünï", ci));
    Q("no match", new("zzzqqq"), _ => false);
    Q("video only", new(Cat: Category.Video), t => t.Path.EndsWith("mp4", ci));
    Q("minimum size", new(MinSize: 5000), t => t.Size >= 5000);
    var cut = DateTime.UtcNow.AddDays(-365);
    Q("older than a year", new(ModifiedBefore: cut.ToFileTimeUtc()), t => t.When < cut);
    var f3 = Path.Combine(dir, "tree", "Folder 3"); int fd = ix.FindDir(f3);
    Check("finds folder", fd > 0 && ix.DirPath(fd) == f3);
    Q("one folder", new(Folder: fd), t => t.Path.StartsWith(f3 + "\\"));

    // ---- Recycle Bin, dummy files only ----
    var bin = Recycler.Bin(@"C:\"); Info($"Recycle Bin: used {bin.Used >> 20} MB, capacity {bin.Capacity >> 20} MB, off={bin.Disabled}");
    var del = Path.Combine(dir, "delete"); Directory.CreateDirectory(del);
    var victims = Enumerable.Range(0, 30).Select(i => Path.Combine(del, $"dummy {i}.txt")).ToList();
    foreach (var v in victims) File.WriteAllText(v, "dummy");
    var keep = Path.Combine(del, "keep me.txt"); File.WriteAllText(keep, "keep");
    var ghost = Path.Combine(del, "never existed.txt");
    DeleteReport rep;
    using (File.Open(victims[5], FileMode.Open, FileAccess.Read, FileShare.None))
        rep = await Recycler.DeleteAsync([.. victims, ghost, @"C:\Windows\notepad.exe"], 0);
    Check("29 of 30 deleted, open one survives", victims.Count(File.Exists) == 1 && File.Exists(victims[5]));
    Check("open file reported", rep.Failed.Any(f => f.Path == victims[5]), rep.Failed.FirstOrDefault(f => f.Path == victims[5])?.Reason ?? "");
    Check("system file refused", File.Exists(@"C:\Windows\notepad.exe") && rep.Failed.Any(f => f.Path.EndsWith("notepad.exe")));
    Check("unpicked file untouched", File.Exists(keep));
    Check("already-missing file counts as gone", rep.Removed.Contains(ghost));
    Check("all 29 are in the Recycle Bin", rep.BinPaths.Count == 29 && rep.BinPaths.All(p => p.Contains("$Recycle.Bin", ci) && File.ReadAllText(p) == "dummy"));
    foreach (var p in rep.BinPaths) // tidy up only what this test put there
    { File.Delete(p); var info = Path.Combine(Path.GetDirectoryName(p)!, "$I" + Path.GetFileName(p)[2..]); if (File.Exists(info)) File.Delete(info); }

    // ---- speed on the real C: (read-only) ----
    FileIndex big = null!;
    Info($"standard scan of C: {Ms(() => big = FolderWalker.Scan(@"C:\")):N0} ms, {big.Count:N0} files, blocked {big.Blocked}");
    Info($"prepare {Ms(() => big.Finish()):N0} ms");
    Check("no system files listed", !Enumerable.Range(0, big.Count).AsParallel().Any(i => Protected.FullPath(big.FullPath(i))));
    foreach (var k in Enum.GetValues<SortKey>()) Info($"first sort by {k}: {Ms(() => big.Order(k)):N0} ms");
    foreach (var q in new Query[] { new(), new("a"), new("video"), new("steam dll"), new(@"users\", Sort: SortKey.Name), new("zzzqqq") })
    { Search.Run(big, q); int n = 0; var t = Enumerable.Range(0, 5).Select(_ => Ms(() => n = Search.Run(big, q).Items.Length)).Order().ElementAt(2); Info($"search '{q.Text}': {t:N1} ms, {n:N0} hits"); }
}
finally { Directory.Delete(dir, true); }
Console.WriteLine($"DONE failed={failed}");
return failed;

void Mft()
{
    FileIndex m = null!, w = null!;
    for (int i = 1; i <= 3; i++) Info($"fast scan {i}: {Ms(() => m = MftScanner.Scan(@"C:\")):N0} ms, {m.Count:N0} files, {m.DirParent.Length:N0} folders, {m.Size.Sum() / 1e9:N1} GB");
    Info($"standard scan: {Ms(() => w = FolderWalker.Scan(@"C:\")):N0} ms, {w.Count:N0} files, {w.Size.Sum() / 1e9:N1} GB, blocked {w.Blocked}");
    m.Finish(); w.Finish();
    var fast = Enumerable.Range(0, m.Count).ToDictionary(m.FullPath, i => i, StringComparer.Ordinal);
    int merged = 0, missing = 0, wrong = 0, dates = 0, linked = 0; var samples = new List<string>();
    var links = Enumerable.Range(0, m.Count).Where(i => m.Links[i] > 1).Select(i => m.Logical[i]).ToHashSet();
    var packages = Directory.GetDirectories(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages"), "*_*").Where(d => Directory.Exists(Path.Combine(d, "LocalCache"))).Select(Path.GetFileName).ToArray();
    for (int i = 0; i < w.Count; i++)
    {
        var p = w.FullPath(i);
        if (!fast.TryGetValue(p, out int j))
        {
            // A test started from a packaged app sees that app's private AppData merged into the normal one.
            bool alias = packages.Any(k => fast.ContainsKey(p.Replace(@"\AppData\Local\", $@"\AppData\Local\Packages\{k}\LocalCache\Local\")) || fast.ContainsKey(p.Replace(@"\AppData\Roaming\", $@"\AppData\Local\Packages\{k}\LocalCache\Roaming\")));
            if (alias) { merged++; continue; }
            if (links.Contains(w.Logical[i])) { linked++; continue; } // another name for a file already listed
            missing++; if (samples.Count < 25) samples.Add($"missing {w.Size[i]:N0} {p}"); continue;
        }
        if (m.Logical[j] != w.Logical[i]) { wrong++; if (samples.Count < 25) samples.Add($"size fast={m.Logical[j]:N0} std={w.Logical[i]:N0} {p}"); }
        else if (m.Modified[j] != w.Modified[i]) dates++;
    }
    var std = Enumerable.Range(0, w.Count).Select(w.FullPath).ToHashSet(StringComparer.Ordinal);
    var only = Enumerable.Range(0, m.Count).Where(i => !std.Contains(m.FullPath(i))).ToList();
    Info($"merged view {merged:N0}, linked names {linked:N0}, only in fast scan {only.Count:N0} ({only.Sum(i => m.Size[i]) / 1e9:N2} GB), date differs {dates:N0}, online-only {m.Flags.Count(f => f != 0):N0}");
    foreach (var i in only.Take(8)) Info($"only fast: {m.Size[i]:N0} {m.FullPath(i)}");
    foreach (var s in samples) Info(s);
    Check("fast scan misses under 0.1% (live system churn)", missing < w.Count / 1000, $"{missing}");
    Check("sizes agree on over 99.9%", wrong < w.Count / 1000, $"{wrong}");
    Check("no system files listed", !Enumerable.Range(0, m.Count).AsParallel().Any(i => Protected.FullPath(m.FullPath(i))));
}
