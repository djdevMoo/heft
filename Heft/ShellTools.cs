using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace Heft;

static class ShellTools
{
    public static void Reveal(string path) => Process.Start("explorer.exe", $"/select,\"{path}\"")?.Dispose();
    public static void Open(string path) => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
    public static void OpenBin() => Process.Start("explorer.exe", "shell:RecycleBinFolder")?.Dispose();

    /// <summary>The same preview File Explorer shows, or the file's icon.</summary>
    public static Task<BitmapSource?> PreviewAsync(string path, bool iconOnly)
    {
        var tcs = new TaskCompletionSource<BitmapSource?>();
        var t = new Thread(() => { try { tcs.SetResult(Preview(path, iconOnly)); } catch (Exception) { tcs.SetResult(null); } }) { IsBackground = true };
        t.SetApartmentState(ApartmentState.STA); t.Start();
        return tcs.Task;
    }

    static BitmapSource? Preview(string path, bool iconOnly)
    {
        if (SHCreateItemFromParsingName(path, 0, typeof(IShellItemImageFactory).GUID, out var f) != 0) return null;
        nint bmp = 0;
        if (iconOnly || f.GetImage(new() { X = 256, Y = 256 }, 0x8 /*thumbnail only*/, out bmp) != 0)
            if (f.GetImage(new() { X = 96, Y = 96 }, 0x4 /*icon only*/, out bmp) != 0) return null;
        try
        {
            var src = Imaging.CreateBitmapSourceFromHBitmap(bmp, 0, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            src.Freeze(); return src;
        }
        finally { DeleteObject(bmp); }
    }

    struct SIZE { public int X, Y; }
    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItemImageFactory { [PreserveSig] int GetImage(SIZE size, int flags, out nint bitmap); }
    [DllImport("shell32", CharSet = CharSet.Unicode)]
    static extern int SHCreateItemFromParsingName(string path, nint ctx, in Guid iid, [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory item);
    [DllImport("gdi32")] static extern bool DeleteObject(nint h);
}
