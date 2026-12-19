using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace StickFlash.Core;

/// <summary>
/// Writes the boot template straight onto the disk (the Windows side of `dd of=/dev/rdiskN`).
/// That needs administrator rights: when the app isn't elevated it starts a copy of itself through the
/// standard UAC prompt to do only this step, the way the Mac app uses the admin password prompt.
/// </summary>
public static class RawWriter
{
    public const string HelperFlag = "--stickflash-raw-write";
    /// <summary>Next to the image: what goes at the very end of the disk.</summary>
    internal const string EndSuffix = ".end";

    public static bool IsElevated
    {
        get
        {
            if (!OperatingSystem.IsWindows()) return false;
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    /// <summary>Writes the template to the disk, elevating through UAC when needed. Throws on failure or cancel.</summary>
    /// <param name="readBack">Compare the disk with the file before Windows can use it.</param>
    /// <param name="format">Then have Windows make this file system (exFAT or NTFS) on the first partition, called `name`.</param>
    public static void WriteTemplate(string template, DiskInfo disk, bool allowDiskImage, bool readBack = false, string format = "", string name = "")
    {
        if (IsElevated)
        {
            WriteTemplateNow(template, disk.Identifier, disk.Size, allowDiskImage, readBack, format, name);
            return;
        }

        var exe = Environment.ProcessPath ?? throw new StickError(StickErrorKind.Disk, "Can't find StickFlash's own program file to elevate.");
        var resultFile = Path.Combine(Path.GetTempPath(), $"stickflash-{Guid.NewGuid():N}.txt");
        var args = new[] { HelperFlag, template, disk.Number.ToString(), disk.Size.ToString(), allowDiskImage ? "1" : "0", readBack ? "1" : "0", format.Length == 0 ? "-" : format, name.Length == 0 ? "-" : name, resultFile };
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden,
            Arguments = string.Join(" ", args.Select(Quote)),
        };
        try
        {
            using var p = Process.Start(psi) ?? throw new StickError(StickErrorKind.Disk, "Could not start the elevated writer.");
            p.WaitForExit();
            var message = File.Exists(resultFile) ? File.ReadAllText(resultFile).Trim() : "";
            if (p.ExitCode != 0)
                throw new StickError(StickErrorKind.Disk, $"Writing the stick failed: {(message.Length > 0 ? message : $"exit code {p.ExitCode}")}");
        }
        catch (Win32Exception e) when (e.NativeErrorCode == Native.ERROR_CANCELLED)
        {
            throw new StickError(StickErrorKind.Cancelled, "The permission prompt was cancelled. Nothing was written.");
        }
        finally
        {
            try { File.Delete(resultFile); } catch { }
        }
    }

    /// <summary>Entry point for the elevated copy: `StickFlash.exe --stickflash-raw-write TEMPLATE DISK SIZE ALLOW READBACK FORMAT NAME RESULTFILE`.</summary>
    public static int RunHelper(string[] args)
    {
        var i = Array.IndexOf(args, HelperFlag);
        if (i < 0 || args.Length < i + 9) return 2;
        var resultFile = args[i + 8];
        try
        {
            WriteTemplateNow(args[i + 1], "PhysicalDrive" + int.Parse(args[i + 2]), long.Parse(args[i + 3]), args[i + 4] == "1", args[i + 5] == "1", args[i + 6] == "-" ? "" : args[i + 6], args[i + 7]);
            File.WriteAllText(resultFile, "OK");
            return 0;
        }
        catch (Exception e)
        {
            try { File.WriteAllText(resultFile, e.Message); } catch { }
            return 1;
        }
    }

    /// <summary>Must already be elevated. Re-checks the disk, since its number can change if sticks are swapped.</summary>
    static void WriteTemplateNow(string template, string identifier, long expectedSize, bool allowDiskImage, bool readBack, string format, string name)
    {
        var disk = Disks.Info(identifier);
        if (disk.Size != expectedSize)
            throw new StickError(StickErrorKind.Unsafe, $"Disk {disk.Number} changed since it was picked (now {disk.SizeText}). Pick the stick again.");
        var templateSize = new FileInfo(template).Length;
        Disks.CheckWritable(disk, templateSize, allowDiskImage);

        // Lock and dismount every volume on the stick for the whole write (diskutil unmountDisk force).
        var locks = disk.Volumes.Select(Volumes.LockAndDismount).ToList();
        try
        {
            using var device = Native.Open(disk.DevicePath, Native.GENERIC_READ | Native.GENERIC_WRITE, Native.FILE_FLAG_WRITE_THROUGH);
            using var source = new FileStream(template, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan);
            if (!Native.SetFilePointerEx(device, 0, out _, 0))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Seek failed");
            var buffer = new byte[4 << 20];
            int n;
            while ((n = ReadFull(source, buffer)) > 0)
            {
                // Raw disks take whole 512-byte sectors only.
                var count = (n + 511) / 512 * 512;
                if (count > n) Array.Clear(buffer, n, count - n);
                if (!Native.WriteFile(device, buffer, (uint)count, out var written, IntPtr.Zero) || written != count)
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "Write failed");
            }
            // An old GPT keeps a spare copy at the end of the disk.
            if (disk.Size >= templateSize + (1 << 20))
            {
                var tail = File.Exists(template + EndSuffix) ? File.ReadAllBytes(template + EndSuffix) : new byte[1 << 20];
                if (!Native.SetFilePointerEx(device, disk.Size / 512 * 512 - tail.Length, out _, 0)
                    || !Native.WriteFile(device, tail, (uint)tail.Length, out var cleared, IntPtr.Zero) || cleared != tail.Length)
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not write the end of the stick");
            }
            if (!Native.FlushFileBuffers(device)) throw new Win32Exception(Marshal.GetLastWin32Error(), "The stick did not confirm the write");
            if (readBack) ReadBack(device, source);
            Native.Ioctl(device, Native.IOCTL_DISK_UPDATE_PROPERTIES); // re-read the new partition table
        }
        catch (Win32Exception e)
        {
            throw new StickError(StickErrorKind.Disk, $"{e.Message} (Windows error {e.NativeErrorCode}).");
        }
        finally
        {
            foreach (var h in locks) h?.Dispose();
        }

        // Windows normally mounts the new FAT32 partition by itself; give it a letter if it didn't.
        var deadline = DateTime.UtcNow.AddSeconds(8);
        while (DateTime.UtcNow < deadline && Volumes.LettersOnDisk(disk.Number).Count == 0) Thread.Sleep(500);
        if (format.Length > 0)
        {
            if (format is not ("exFAT" or "NTFS") || name != FormatOptions.CleanName(name)) throw new StickError(StickErrorKind.Disk, "Unknown format.");
            PowerShell($"$ErrorActionPreference = 'Stop'; Get-Partition -DiskNumber {disk.Number} | Where-Object {{ $_.Offset -eq 1MB }} | Format-Volume -FileSystem {format} -NewFileSystemLabel '{name}' -Force -Confirm:$false", 180_000);
        }
        if (Volumes.LettersOnDisk(disk.Number).Count == 0)
            PowerShell($"Get-Partition -DiskNumber {disk.Number} | Where-Object {{ -not $_.DriveLetter -and $_.Size -gt 0 }} | Select-Object -First 1 | Add-PartitionAccessPath -AssignDriveLetter");
    }

    static void ReadBack(SafeFileHandle device, Stream source)
    {
        source.Position = 0;
        if (!Native.SetFilePointerEx(device, 0, out _, 0)) throw new Win32Exception(Marshal.GetLastWin32Error(), "Seek failed");
        byte[] want = new byte[4 << 20], got = new byte[4 << 20];
        int n;
        while ((n = ReadFull(source, want)) > 0)
        {
            var count = (n + 511) / 512 * 512;
            if (!Native.ReadFile(device, got, (uint)count, out var read, IntPtr.Zero) || read != count)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not read the stick back");
            if (!want.AsSpan(0, n).SequenceEqual(got.AsSpan(0, n)))
                throw new StickError(StickErrorKind.Verify, new[] { "What the stick holds isn't what was written. It may be worn out." });
        }
    }

    static int ReadFull(Stream s, byte[] buffer)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var n = s.Read(buffer, total, buffer.Length - total);
            if (n == 0) break;
            total += n;
        }
        return total;
    }

    /// <summary>Runs a script and returns what it printed. Throws with its error when it fails.</summary>
    internal static string PowerShell(string script, int timeout = 60_000)
    {
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes("$ProgressPreference = 'SilentlyContinue'; " + script));
        var psi = new ProcessStartInfo("powershell.exe", $"-NoProfile -NonInteractive -OutputFormat Text -ExecutionPolicy Bypass -EncodedCommand {encoded}")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        using var p = Process.Start(psi) ?? throw new StickError(StickErrorKind.Disk, "Could not start PowerShell.");
        var output = p.StandardOutput.ReadToEndAsync();
        var error = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(timeout)) { p.Kill(); throw new StickError(StickErrorKind.Disk, "Windows took too long to answer."); }
        return p.ExitCode == 0 ? output.Result : throw new StickError(StickErrorKind.Disk, error.Result.Trim());
    }

    /// <summary>Windows command-line quoting for one argument.</summary>
    static string Quote(string arg)
    {
        if (arg.Length > 0 && arg.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return arg;
        var sb = new StringBuilder("\"");
        var slashes = 0;
        foreach (var c in arg)
        {
            if (c == '\\') { slashes++; continue; }
            if (c == '"') sb.Append('\\', slashes * 2 + 1);
            else sb.Append('\\', slashes);
            slashes = 0;
            sb.Append(c);
        }
        sb.Append('\\', slashes * 2).Append('"');
        return sb.ToString();
    }
}
