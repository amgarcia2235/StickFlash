using System.Management;
using System.Text.RegularExpressions;

namespace StickFlash.Core;

/// <summary>A whole disk that StickFlash might write to.</summary>
public sealed record DiskInfo
{
    /// <summary>PhysicalDrive4: the Windows name for "Disk 4" in Disk Management.</summary>
    public required string Identifier { get; init; }
    public required string MediaName { get; init; }
    public long Size { get; init; }
    public bool IsInternal { get; init; }
    /// <summary>Attached VHD/VHDX files ("File Backed Virtual").</summary>
    public bool IsVirtual { get; init; }
    public string BusProtocol { get; init; } = "";
    /// <summary>Drive roots on this disk, like E:\.</summary>
    public IReadOnlyList<string> Volumes { get; init; } = Array.Empty<string>();
    /// <summary>False for read-only media (locked SD cards, read-only VHDs).</summary>
    public bool IsWritableMedia { get; init; } = true;
    /// <summary>Windows boots from this disk or keeps its system files on it.</summary>
    public bool IsSystemDisk { get; init; }
    /// <summary>For disk images: false for ones Windows itself depends on (a VHD-boot system).</summary>
    public bool OwnedByUser { get; init; } = true;
    /// <summary>MSFT_Disk.UniqueId. With the name and size, it tells a swapped stick from the one that was picked.</summary>
    public string UniqueId { get; init; } = "";
    /// <summary>Labels of the volumes on the disk ("DEBIAN 13_5").</summary>
    public IReadOnlyList<string> VolumeLabels { get; init; } = Array.Empty<string>();
    /// <summary>Bytes used on the mounted volumes; null when none can be read.</summary>
    public long? UsedBytes { get; init; }

    public int Number => int.Parse(Identifier["PhysicalDrive".Length..]);
    public string DevicePath => $@"\\.\{Identifier}";
    public string SizeText => Fs.FormatBytes(Size);
    public string Title => $"{(MediaName.Length == 0 ? Identifier : MediaName)} · {SizeText} · Disk {Number}";
    public string DisplayName => MediaName.Length == 0 ? Identifier : MediaName;

    /// <summary>What is on the disk now, for the erase prompt: Holds "DEBIAN 13_5" (4.2 GB used).</summary>
    public string ContentsText
    {
        get
        {
            var used = UsedBytes is { } u ? $" ({Fs.FormatBytes(u)} used)" : "";
            var names = VolumeLabels.Where(l => l.Length > 0).Select(l => $"“{l}”").ToList();
            if (names.Count == 0) return Volumes.Count == 0 ? "No volumes found on it." : $"Holds {string.Join(", ", Volumes)}{used}.";
            return $"Holds {string.Join(", ", names)}{used}.";
        }
    }

    /// <summary>Same physical device: what can't change between picking a stick and erasing it.
    /// Volumes are left out on purpose; they go away when the stick is dismounted.</summary>
    public bool IsSameDevice(DiskInfo other) =>
        Identifier == other.Identifier && MediaName == other.MediaName && Size == other.Size
        && BusProtocol == other.BusProtocol && IsVirtual == other.IsVirtual && UniqueId == other.UniqueId;

    public bool Equals(DiskInfo? other) =>
        other is not null && Identifier == other.Identifier && MediaName == other.MediaName && Size == other.Size
        && IsInternal == other.IsInternal && IsVirtual == other.IsVirtual && BusProtocol == other.BusProtocol
        && Volumes.SequenceEqual(other.Volumes) && IsWritableMedia == other.IsWritableMedia
        && IsSystemDisk == other.IsSystemDisk && OwnedByUser == other.OwnedByUser
        && VolumeLabels.SequenceEqual(other.VolumeLabels) && UsedBytes == other.UsedBytes;

    public override int GetHashCode() => HashCode.Combine(Identifier, Size, Volumes.Count);
}

public static class Disks
{
    static readonly Regex IdentifierPattern = new(@"^PhysicalDrive\d+$");

    /// <summary>Accepts PhysicalDrive4, \\.\PhysicalDrive4, disk4 or just 4.</summary>
    public static string ParseIdentifier(string text)
    {
        var t = text.Trim();
        if (t.StartsWith(@"\\.\")) t = t[4..];
        if (Regex.IsMatch(t, @"^\d+$")) t = "PhysicalDrive" + t;
        else if (Regex.IsMatch(t, @"^disk\d+$", RegexOptions.IgnoreCase)) t = "PhysicalDrive" + t[4..];
        if (!IdentifierPattern.IsMatch(t))
            throw new StickError(StickErrorKind.Disk, $"{text} is not a whole-disk identifier like PhysicalDrive4 (or 4).");
        return t;
    }

    /// <summary>MSFT_Disk.BusType codes (Storage Management API).</summary>
    static string BusName(ushort code) => code switch
    {
        1 => "SCSI", 2 => "ATAPI", 3 => "ATA", 4 => "1394", 5 => "SSA", 6 => "Fibre Channel", 7 => "USB",
        8 => "RAID", 9 => "iSCSI", 10 => "SAS", 11 => "SATA", 12 => "SD", 13 => "MMC", 14 => "Virtual",
        15 => "File Backed Virtual", 16 => "Storage Spaces", 17 => "NVMe", 18 => "SCM", 19 => "UFS",
        _ => "Unknown",
    };

    static readonly HashSet<string> ExternalBuses = new() { "USB", "SD", "MMC" };

    static List<DiskInfo> Query(string where)
    {
        if (!OperatingSystem.IsWindows()) throw new StickError(StickErrorKind.Disk, "Listing disks needs Windows.");
        var systemDrive = (Environment.GetEnvironmentVariable("SystemDrive") ?? "C:") + "\\";
        var output = new List<DiskInfo>();
        try
        {
            var scope = new ManagementScope(@"\\.\root\Microsoft\Windows\Storage");
            var query = new ObjectQuery("SELECT Number, FriendlyName, UniqueId, Size, BusType, IsBoot, IsSystem, IsReadOnly, IsOffline FROM MSFT_Disk" + where);
            using var searcher = new ManagementObjectSearcher(scope, query);
            foreach (ManagementObject d in searcher.Get())
            {
                var number = Convert.ToInt32(d["Number"]);
                var bus = BusName(Convert.ToUInt16(d["BusType"] ?? (ushort)0));
                var isVirtual = bus == "File Backed Virtual";
                var isBootOrSystem = (d["IsBoot"] as bool? ?? false) || (d["IsSystem"] as bool? ?? false);
                var volumes = Volumes.LettersOnDisk(number);
                var labels = new List<string>();
                long? used = null;
                foreach (var root in volumes)
                {
                    try
                    {
                        var drive = new DriveInfo(root);
                        if (!drive.IsReady) continue;
                        labels.Add(drive.VolumeLabel);
                        used = (used ?? 0) + Math.Max(drive.TotalSize - drive.TotalFreeSpace, 0);
                    }
                    catch { }
                }
                output.Add(new DiskInfo
                {
                    Identifier = $"PhysicalDrive{number}",
                    MediaName = ((d["FriendlyName"] as string) ?? "").Trim(),
                    Size = Convert.ToInt64(d["Size"] ?? 0L),
                    IsInternal = !isVirtual && !ExternalBuses.Contains(bus),
                    IsVirtual = isVirtual,
                    BusProtocol = bus,
                    Volumes = volumes,
                    IsWritableMedia = !(d["IsReadOnly"] as bool? ?? false),
                    IsSystemDisk = isBootOrSystem || volumes.Contains(systemDrive, StringComparer.OrdinalIgnoreCase),
                    OwnedByUser = !isBootOrSystem,
                    UniqueId = ((d["UniqueId"] as string) ?? "").Trim(),
                    VolumeLabels = labels,
                    UsedBytes = used,
                });
            }
        }
        catch (ManagementException e)
        {
            throw new StickError(StickErrorKind.Disk, $"Windows could not list the disks: {e.Message}");
        }
        return output.OrderBy(d => d.Number).ToList();
    }

    public static DiskInfo Info(string identifier)
    {
        var id = ParseIdentifier(identifier);
        var number = int.Parse(id["PhysicalDrive".Length..]);
        return Query($" WHERE Number = {number}").FirstOrDefault()
            ?? throw new StickError(StickErrorKind.Disk, $"Disk {number} is not attached.");
    }

    /// <summary>External physical disks only: internal disks are never offered.
    /// includeDiskImages adds attached VHDs, for testing the whole flow without a real stick.</summary>
    public static List<DiskInfo> ListExternal(bool includeDiskImages = false) =>
        Query("").Where(d =>
        {
            if (d.IsInternal || !d.IsWritableMedia || d.IsSystemDisk) return false;
            // Only disk images the user attached; never one Windows runs from.
            return d.IsVirtual ? includeDiskImages && d.OwnedByUser : true;
        }).ToList();

    /// <summary>Hard safety checks before anything is erased.</summary>
    public static void CheckWritable(DiskInfo disk, long minimumSize, bool allowDiskImage)
    {
        var name = $"Disk {disk.Number}";
        if (disk.IsInternal) throw new StickError(StickErrorKind.Unsafe, $"{name} is an internal disk.");
        if (disk.IsVirtual && !allowDiskImage) throw new StickError(StickErrorKind.Unsafe, $"{name} is a disk image, not a USB stick.");
        if (disk.IsVirtual && !disk.OwnedByUser) throw new StickError(StickErrorKind.Unsafe, $"{name} is a system disk image.");
        if (!disk.IsWritableMedia) throw new StickError(StickErrorKind.Unsafe, $"{name} is read-only (is the stick's lock switch on?).");
        var systemDrive = (Environment.GetEnvironmentVariable("SystemDrive") ?? "C:") + "\\";
        if (disk.IsSystemDisk || disk.Volumes.Contains(systemDrive, StringComparer.OrdinalIgnoreCase))
            throw new StickError(StickErrorKind.Unsafe, $"{name} holds the running system.");
        if (disk.Size < minimumSize)
            throw new StickError(StickErrorKind.Unsafe, $"{name} is {disk.SizeText}; this stick needs at least {Fs.FormatBytes(minimumSize)}.");
        if (disk.Size > 512_000_000_000 && !disk.IsVirtual)
            throw new StickError(StickErrorKind.Unsafe, $"{name} is {disk.SizeText}: too big for a USB stick, refusing in case it is a backup drive.");
    }

    /// <summary>Root of the first partition (like E:\), waiting for Windows to mount it and give it a letter.</summary>
    public static string MountPoint(int diskNumber, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(20));
        while (DateTime.UtcNow < deadline)
        {
            foreach (var root in Volumes.LettersOnDisk(diskNumber))
                if (Directory.Exists(root)) return root;
            Thread.Sleep(500);
        }
        throw new StickError(StickErrorKind.Disk, $"The stick's partition (Disk {diskNumber}) did not mount or got no drive letter. Give it one in Disk Management, then try again.");
    }
}

public enum StickErrorKind { Disk, Unsafe, Blocked, Verify, Template, Cancelled }

public sealed class StickError : Exception
{
    public StickErrorKind Kind { get; }
    public IReadOnlyList<string> Items { get; }

    public StickError(StickErrorKind kind, string message) : base(message)
    {
        Kind = kind;
        Items = new[] { message };
    }

    public StickError(StickErrorKind kind, IReadOnlyList<string> items) : base(Describe(kind, items))
    {
        Kind = kind;
        Items = items;
    }

    static string Describe(StickErrorKind kind, IReadOnlyList<string> items) => kind switch
    {
        StickErrorKind.Blocked => "Not written:\n" + string.Join("\n", items),
        StickErrorKind.Verify => "VERIFY FAILED, do not use this stick:\n" + string.Join("\n", items),
        _ => string.Join("\n", items),
    };
}
