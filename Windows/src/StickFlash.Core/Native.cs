using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace StickFlash.Core;

/// <summary>The few Win32 calls that replace dd, diskutil unmount/eject and sync.</summary>
internal static class Native
{
    public const uint GENERIC_READ = 0x80000000;
    public const uint GENERIC_WRITE = 0x40000000;
    public const uint FILE_SHARE_READ = 1;
    public const uint FILE_SHARE_WRITE = 2;
    public const uint OPEN_EXISTING = 3;
    public const uint FILE_FLAG_WRITE_THROUGH = 0x80000000;

    public const uint FSCTL_LOCK_VOLUME = 0x00090018;
    public const uint FSCTL_UNLOCK_VOLUME = 0x0009001C;
    public const uint FSCTL_DISMOUNT_VOLUME = 0x00090020;
    public const uint IOCTL_DISK_UPDATE_PROPERTIES = 0x00070140;
    public const uint IOCTL_STORAGE_MEDIA_REMOVAL = 0x002D4804;
    public const uint IOCTL_STORAGE_EJECT_MEDIA = 0x002D4808;
    public const uint IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS = 0x00560000;

    public const int ERROR_CANCELLED = 1223;

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security,
                                                   uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool DeviceIoControl(SafeFileHandle device, uint code, IntPtr inBuffer, uint inSize,
                                              IntPtr outBuffer, uint outSize, out uint returned, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool ReadFile(SafeFileHandle file, byte[] buffer, uint count, out uint read, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool WriteFile(SafeFileHandle file, byte[] buffer, uint count, out uint written, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool SetFilePointerEx(SafeFileHandle file, long distance, out long newPointer, uint method);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool FlushFileBuffers(SafeFileHandle file);

    public static SafeFileHandle Open(string path, uint access, uint flags = 0)
    {
        var h = CreateFile(path, access, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, flags, IntPtr.Zero);
        if (h.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error(), $"Could not open {path}");
        return h;
    }

    public static bool Ioctl(SafeFileHandle h, uint code) =>
        DeviceIoControl(h, code, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero);
}

/// <summary>Volumes (drive letters) and their disks.</summary>
public static class Volumes
{
    /// <summary>Drive roots (E:\) whose volume lives on the given physical disk.</summary>
    public static List<string> LettersOnDisk(int diskNumber)
    {
        var output = new List<string>();
        if (!OperatingSystem.IsWindows()) return output;
        foreach (var drive in DriveInfo.GetDrives())
        {
            if (drive.DriveType is DriveType.Network or DriveType.CDRom) continue;
            if (DiskNumbersOf(drive.Name).Contains(diskNumber)) output.Add(drive.Name);
        }
        return output;
    }

    /// <summary>IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS: works without admin rights (the handle asks for no access).</summary>
    static List<int> DiskNumbersOf(string root)
    {
        var result = new List<int>();
        try
        {
            using var h = Native.Open($@"\\.\{root.TrimEnd('\\')}", 0);
            const int size = 8 + 24 * 16; // VOLUME_DISK_EXTENTS with room for 16 extents
            var buffer = Marshal.AllocHGlobal(size);
            try
            {
                if (!Native.DeviceIoControl(h, Native.IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS, IntPtr.Zero, 0, buffer, size, out _, IntPtr.Zero))
                    return result;
                var count = Marshal.ReadInt32(buffer);
                for (var i = 0; i < Math.Min(count, 16); i++)
                    result.Add(Marshal.ReadInt32(buffer, 8 + i * 24)); // DISK_EXTENT.DiskNumber, then 4 bytes padding + 2 × LARGE_INTEGER
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        catch { }
        return result;
    }

    /// <summary>Opens a volume and locks it for exclusive use, so the raw disk under it can be written.
    /// Keep the handle open until the write is done.</summary>
    public static SafeFileHandle? LockAndDismount(string root)
    {
        try
        {
            var h = Native.Open($@"\\.\{root.TrimEnd('\\')}", Native.GENERIC_READ | Native.GENERIC_WRITE);
            Native.FlushFileBuffers(h);
            var locked = false;
            for (var i = 0; i < 20 && !locked; i++)
            {
                locked = Native.Ioctl(h, Native.FSCTL_LOCK_VOLUME);
                if (!locked) Thread.Sleep(250);
            }
            Native.Ioctl(h, Native.FSCTL_DISMOUNT_VOLUME);
            return h;
        }
        catch { return null; }
    }

    /// <summary>Flushes and dismounts a volume, then waits for Windows to mount it again on next use, so later
    /// reads come from the stick and not from what Windows cached while writing. False if it couldn't.</summary>
    public static bool Remount(string root)
    {
        try
        {
            using (var h = Native.Open($@"\\.\{root.TrimEnd('\\')}", Native.GENERIC_READ | Native.GENERIC_WRITE))
            {
                Native.FlushFileBuffers(h);
                for (var i = 0; i < 20 && !Native.Ioctl(h, Native.FSCTL_LOCK_VOLUME); i++) Thread.Sleep(250);
                if (!Native.Ioctl(h, Native.FSCTL_DISMOUNT_VOLUME)) return false;
            }
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (DateTime.UtcNow < deadline)
            {
                if (Directory.Exists(root)) return true;
                Thread.Sleep(250);
            }
            return false;
        }
        catch { return false; }
    }

    /// <summary>Flushes a volume's write cache (the Windows side of `sync`). Best effort.</summary>
    public static void Flush(string root)
    {
        try
        {
            using var h = Native.Open($@"\\.\{root.TrimEnd('\\')}", Native.GENERIC_READ | Native.GENERIC_WRITE);
            Native.FlushFileBuffers(h);
        }
        catch { }
    }

    /// <summary>Flush, lock, dismount and eject, like Safely Remove for a USB stick. True when it worked.</summary>
    public static bool Eject(string root)
    {
        try
        {
            using var h = Native.Open($@"\\.\{root.TrimEnd('\\')}", Native.GENERIC_READ | Native.GENERIC_WRITE);
            Native.FlushFileBuffers(h);
            var locked = false;
            for (var i = 0; i < 20 && !locked; i++)
            {
                locked = Native.Ioctl(h, Native.FSCTL_LOCK_VOLUME);
                if (!locked) Thread.Sleep(250);
            }
            if (!locked) return false;
            if (!Native.Ioctl(h, Native.FSCTL_DISMOUNT_VOLUME)) return false;
            var allow = Marshal.AllocHGlobal(1);
            try
            {
                Marshal.WriteByte(allow, 0); // PREVENT_MEDIA_REMOVAL { PreventMediaRemoval = FALSE }
                Native.DeviceIoControl(h, Native.IOCTL_STORAGE_MEDIA_REMOVAL, allow, 1, IntPtr.Zero, 0, out _, IntPtr.Zero);
            }
            finally { Marshal.FreeHGlobal(allow); }
            return Native.Ioctl(h, Native.IOCTL_STORAGE_EJECT_MEDIA);
        }
        catch { return false; }
    }
}
