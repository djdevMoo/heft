namespace Heft.Core;

/// <summary>What counts as a Windows system file. Used to leave files out of the scan, and again as a guard before deleting.</summary>
public static class Protected
{
    static readonly string[] AnyDriveDirs = ["$Recycle.Bin", "System Volume Information", "$Extend", "Recovery", "Config.Msi", "$WinREAgent", "$SysReset", "$Windows.~BT", "$Windows.~WS"];
    static readonly string[] WindowsDriveDirs = ["Windows", "Boot", "EFI"];
    static readonly string[] RootFiles = ["pagefile.sys", "hiberfil.sys", "swapfile.sys", "bootmgr", "BOOTNXT", "BOOTSECT.BAK", "DumpStack.log", "DumpStack.log.tmp", "bootTel.dat"];
    static readonly string[] MachineDirs = ["Windows", "Windows Defender", "Crypto", "Protect", "Vault"];
    static readonly string[] UserDirs = ["Crypto", "Protect", "Credentials", "Vault"];

    static bool In(string[] set, ReadOnlySpan<char> name)
    {
        foreach (var s in set) if (name.Equals(s, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    public static bool HasWindows(string root) => Directory.Exists(Path.Join(root, "Windows", "System32"));

    /// <param name="depth">1 for a folder directly under the drive root.</param>
    /// <param name="path">Builds the folder's full path; only called for the few names that need it.</param>
    public static bool Dir(ReadOnlySpan<char> name, int depth, bool windowsDrive, Func<string> path)
    {
        if (depth == 1) return In(AnyDriveDirs, name) || (windowsDrive && In(WindowsDriveDirs, name));
        if (depth is not (3 or 6) || !(In(MachineDirs, name) || In(UserDirs, name))) return false;
        var p = path().Split('\\', StringSplitOptions.RemoveEmptyEntries); // C:, ...
        static bool Eq(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);
        if (depth == 3) return Eq(p[1], "ProgramData") && Eq(p[2], "Microsoft") && In(MachineDirs, name);
        return Eq(p[1], "Users") && Eq(p[3], "AppData") && Eq(p[5], "Microsoft") && In(UserDirs, name);
    }

    /// <param name="dirDepth">Depth of the containing folder; 0 for the drive root.</param>
    public static bool File(ReadOnlySpan<char> name, int dirDepth) =>
        (dirDepth == 0 && In(RootFiles, name))
        || name.StartsWith("ntuser.dat", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("usrclass.dat", StringComparison.OrdinalIgnoreCase);

    public static bool FullPath(string file)
    {
        file = Path.GetFullPath(file);
        var root = Path.GetPathRoot(file)!;
        bool win = HasWindows(root);
        var parts = file[root.Length..].Split('\\');
        var cur = root;
        for (int i = 0; i < parts.Length - 1; i++)
        {
            cur = Path.Join(cur, parts[i]);
            var here = cur;
            if (Dir(parts[i], i + 1, win, () => here)) return true;
        }
        return File(parts[^1], parts.Length - 1);
    }
}
