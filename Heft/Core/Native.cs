using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Heft.Core;

static unsafe partial class Native
{
    [LibraryImport("kernel32", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial SafeFileHandle CreateFile(string name, uint access, uint share, nint sec, uint disposition, uint flags, nint template);
    [LibraryImport("kernel32", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool DeviceIoControl(SafeFileHandle h, uint code, void* inBuf, int inLen, void* outBuf, int outLen, out int got, nint ov);
    [LibraryImport("kernel32", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool ReadFile(SafeFileHandle h, void* buf, int len, out int got, NativeOverlapped* ov);
    [LibraryImport("kernel32", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool FlushFileBuffers(SafeFileHandle h);
    [LibraryImport("kernel32", EntryPoint = "GetVolumeNameForVolumeMountPointW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)] [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetVolumeName(string mount, char* buf, int len);

    public const uint Read = 0x80000000, ReadWrite = 0xC0000000, ShareAll = 7, OpenExisting = 3, NoBuffering = 0x20000000;
}

public sealed record Drive(string Root, string Label, long Total, long Free, bool Ntfs)
{
    public override string ToString() => $"{Root[..2]}  {Label}";

    /// <summary>Internal drives only: anything attached over USB, FireWire or an SD slot is ignored.</summary>
    public static List<Drive> Internal()
    {
        var list = new List<Drive>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (d.DriveType != DriveType.Fixed || !d.IsReady || BusType(d.Name[0]) is 4 or 7 or 12 or 14 or 15) continue;
                list.Add(new(d.Name, d.VolumeLabel is "" ? "Local Disk" : d.VolumeLabel, d.TotalSize, d.TotalFreeSpace, d.DriveFormat == "NTFS"));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return list;
    }

    static unsafe int BusType(char letter)
    {
        using var h = Native.CreateFile($@"\\.\{letter}:", 0, Native.ShareAll, 0, Native.OpenExisting, 0, 0);
        if (h.IsInvalid) return -1;
        int* query = stackalloc int[3]; new Span<int>(query, 3).Clear(); // StorageDeviceProperty, standard query
        byte* desc = stackalloc byte[1024];
        return Native.DeviceIoControl(h, 0x002D1400, query, 12, desc, 1024, out int got, 0) && got >= 32 ? *(int*)(desc + 28) : -1;
    }
}
