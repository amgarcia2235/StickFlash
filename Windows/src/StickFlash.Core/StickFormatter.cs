using System.Text;
using DiscUtils.Fat;

namespace StickFlash.Core;

public enum FormatBoot { Nothing, FreeDos, UefiShell, Image }
public enum FormatScheme { Mbr, Gpt }
public enum FormatFileSystem { Fat32, ExFat, Ntfs }

/// <summary>The choices in the Format window, like the ones in Rufus (Mac: FormatOptions, without NTFS).</summary>
/// <param name="Image">The ISO or disk image, for FormatBoot.Image.</param>
public sealed record FormatOptions(FormatBoot Boot = FormatBoot.Nothing, FormatScheme Scheme = FormatScheme.Mbr,
                                   FormatFileSystem FileSystem = FormatFileSystem.Fat32, string Name = "USB STICK", string? Image = null)
{
    /// <summary>DOS only starts from MBR, and servers start FAT32 sticks only.</summary>
    public FormatScheme[] Schemes => Boot == FormatBoot.FreeDos ? new[] { FormatScheme.Mbr } : Enum.GetValues<FormatScheme>();
    public FormatFileSystem[] FileSystems => Boot == FormatBoot.Nothing ? Enum.GetValues<FormatFileSystem>() : new[] { FormatFileSystem.Fat32 };

    /// <summary>The same choices with the ones that don't go together put right, and a name every system can read.</summary>
    public FormatOptions Checked() => this with
    {
        Scheme = Schemes.Contains(Scheme) ? Scheme : Schemes[0],
        FileSystem = FileSystems.Contains(FileSystem) ? FileSystem : FileSystems[0],
        Name = CleanName(Name) is { Length: > 0 } n ? n : "USB STICK",
    };

    /// <summary>FAT32 names: up to 11 capitals, digits, spaces, - and _.</summary>
    public static string CleanName(string s)
    {
        var kept = string.Concat(s.ToUpperInvariant().Where(c => c is >= 'A' and <= 'Z' or >= '0' and <= '9' or ' ' or '-' or '_'));
        return kept[..Math.Min(11, kept.Length)].Trim();
    }
}

/// <summary>Exact: written as it is, it already holds a partition table. Files: a CD-only ISO, like Windows setup;
/// its files are copied to a FAT32 stick, which starts in UEFI mode.</summary>
public enum ImageKind { Exact, Files }

public static class ImageFile
{
    public static ImageKind Inspect(string path)
    {
        using var f = File.OpenRead(path);
        byte[] first = new byte[512], mark = new byte[5];
        var full = f.ReadAtLeast(first, 512, throwOnEndOfStream: false) == 512;
        f.Position = 32769;
        var disc = f.ReadAtLeast(mark, 5, throwOnEndOfStream: false) == 5 && Encoding.ASCII.GetString(mark) == "CD001";
        if (full && first[510] == 0x55 && first[511] == 0xAA)
        {
            var partitions = Enumerable.Range(0, 4).Any(i => first[450 + i * 16] != 0 && BitConverter.ToUInt32(first, 458 + i * 16) != 0);
            if (partitions || (!disc && first[0] == 0xEB)) return ImageKind.Exact;
        }
        return disc ? ImageKind.Files : throw new StickError(StickErrorKind.Blocked,
            new[] { $"{Path.GetFileName(path)} isn't a bootable ISO or disk image. If it's a zip or other archive, unpack it first." });
    }

    internal static void CheckDisc(IEnumerable<(string Path, long Size)> files, string name)
    {
        var all = files.ToList();
        if (!all.Any(f => f.Path.Replace('\\', '/').Equals("efi/boot/bootx64.efi", StringComparison.OrdinalIgnoreCase)))
            throw new StickError(StickErrorKind.Blocked, new[] { $"{name} only starts from a CD: it has no UEFI start file (EFI/BOOT/BOOTX64.EFI)." });
        if (all.FirstOrDefault(f => f.Size >= 4_294_967_296) is { Path: not null } big)
            throw new StickError(StickErrorKind.Blocked, new[] { $"{Fs.LastComponent(big.Path)} on this ISO is {Fs.FormatBytes(big.Size)}, and FAT32 holds files up to 4 GB. StickFlash can't split it. For this ISO use Rufus or Microsoft's Media Creation Tool." });
    }
}

/// <param name="Drive">The stick's drive, like E:\, or null when Windows can't open what's on it.</param>
/// <param name="Files">Files copied and compared, for a CD-only ISO.</param>
public sealed record FormatReport(FormatOptions Options, string? Drive, int Files);

/// <summary>Erases a disk and sets it up as the options say. The start of the disk is made as a small file and written raw,
/// so FAT32 works for any size (Windows' own format stops at 32 GB). exFAT and NTFS are then made by Windows itself.</summary>
public sealed class StickFormatter
{
    public const long MinimumSize = 64_000_000;
    readonly bool _allowDiskImage;
    public string Template { get; init; } = StickTemplate.DefaultPath;

    public StickFormatter(bool allowDiskImage = false) { _allowDiskImage = allowDiskImage; }

    /// <param name="expecting">The disk the person confirmed, checked again right before erasing. It stays mounted.</param>
    public FormatReport Format(string identifier, FormatOptions wanted, Action<WriteEvent> events, DiskInfo? expecting = null)
    {
        void Emit(WritePhase phase, string message, double? fraction = null) => events(new WriteEvent(phase, message, fraction, true));
        var options = wanted.Checked();
        var disk = Disks.Info(identifier);
        if (expecting != null) StickWriter.RequireSameDevice(disk, expecting);
        Disks.CheckWritable(disk, MinimumSize, _allowDiskImage);
        Emit(WritePhase.Checking, "Getting ready…");

        var dir = Directory.CreateTempSubdirectory("stickflash-format-").FullName;
        string? mounted = null;
        try
        {
            // 1. Everything that can be wrong with the choices comes out before anything is erased.
            string? image = null, disc = null;
            var discFiles = new List<(string Path, long Size)>();
            if (options.Boot == FormatBoot.Image)
            {
                var path = options.Image ?? throw new StickError(StickErrorKind.Blocked, new[] { "Choose an ISO or a disk image." });
                if (ImageFile.Inspect(path) == ImageKind.Exact)
                {
                    Disks.CheckWritable(disk, new FileInfo(path).Length, _allowDiskImage);
                    image = path;
                }
                else
                {
                    Emit(WritePhase.Checking, $"Opening {Path.GetFileName(path)}…");
                    mounted = path;
                    disc = MountIso(path);
                    discFiles = Directory.EnumerateFiles(disc, "*", SearchOption.AllDirectories)
                        .Select(f => (Path.GetRelativePath(disc, f), new FileInfo(f).Length)).OrderBy(f => f.Item1, StringComparer.Ordinal).ToList();
                    ImageFile.CheckDisc(discFiles, Path.GetFileName(path));
                    Disks.CheckWritable(disk, discFiles.Sum(f => f.Size + 32_768) + 50_000_000, _allowDiskImage);
                }
            }
            var start = Path.Combine(dir, "start.img");
            var files = image == null ? MakeImage(start, disk.Size, options, Template) : new List<FatDisk.Entry>();

            // 2. Erase. Look at the disk again first, in case the stick was swapped.
            StickWriter.RequireSameDevice(Disks.Info(identifier), disk);
            Emit(WritePhase.Erasing, image == null ? $"Formatting {disk.Title}…" : $"Writing {Path.GetFileName(image)}. A big image takes several minutes…");
            var format = options.FileSystem switch { FormatFileSystem.ExFat => "exFAT", FormatFileSystem.Ntfs => "NTFS", _ => "" };
            RawWriter.WriteTemplate(image ?? start, disk, _allowDiskImage, readBack: true, format: format, name: options.Name);
            if (image != null)
            {
                Emit(WritePhase.Finishing, "Written.", 1);
                return new FormatReport(options, Volumes.LettersOnDisk(disk.Number).FirstOrDefault(), 0);
            }

            // 3. Windows has to be able to open the result.
            Emit(WritePhase.Verifying, "Opening the stick…", 0);
            var root = Disks.MountPoint(disk.Number);
            var found = new DriveInfo(root).DriveFormat;
            if (!found.Equals(format.Length == 0 ? "FAT32" : format, StringComparison.OrdinalIgnoreCase))
                throw new StickError(StickErrorKind.Verify, new[] { $"The stick came out as {found}." });
            foreach (var f in files)
            {
                byte[]? back = null;
                try { back = File.ReadAllBytes(Fs.Join(root, f.Path)); } catch { }
                if (back == null || !back.AsSpan().SequenceEqual(f.Data)) throw new StickError(StickErrorKind.Verify, new[] { $"{f.Path}: content differs" });
            }
            if (disc != null) CopyDisc(disc, root, discFiles, Emit);
            Emit(WritePhase.Finishing, $"Ready at {root}", 1);
            return new FormatReport(options, root, discFiles.Count);
        }
        finally
        {
            if (mounted != null) try { RawWriter.PowerShell($"Dismount-DiskImage -ImagePath '{mounted.Replace("'", "''")}'"); } catch { }
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    internal static IReadOnlyList<FatDisk.Entry> MakeImage(string image, long size, FormatOptions options, string template)
    {
        var boot = options.Boot is FormatBoot.FreeDos or FormatBoot.UefiShell ? BootFiles.Load(template, options.Boot) : null;
        var files = boot?.Files ?? new List<FatDisk.Entry>();
        var (_, end) = FatDisk.Make(image, size / 512, options.Name, files, boot?.Boot, (uint)Random.Shared.NextInt64(1, uint.MaxValue), DateTime.Now,
                                    options.Scheme == FormatScheme.Gpt ? Guid.NewGuid().ToByteArray() : null, (byte)(options.FileSystem == FormatFileSystem.Fat32 ? 0x0C : 0x07));
        File.WriteAllBytes(image + RawWriter.EndSuffix, end);
        return files;
    }

    /// <summary>Windows opens ISOs by itself, without administrator rights.</summary>
    static string MountIso(string path)
    {
        var letter = RawWriter.PowerShell($"(Mount-DiskImage -ImagePath '{path.Replace("'", "''")}' -Access ReadOnly -PassThru | Get-Volume).DriveLetter").Trim();
        if (letter.Length != 1) throw new StickError(StickErrorKind.Disk, $"Windows could not open {Path.GetFileName(path)}.");
        return letter + ":\\";
    }

    static void CopyDisc(string disc, string root, List<(string Path, long Size)> files, Action<WritePhase, string, double?> emit)
    {
        double total = Math.Max(1, files.Sum(f => f.Size));
        long done = 0;
        foreach (var (path, size) in files)
        {
            var dest = Path.Combine(root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(Path.Combine(disc, path), dest, overwrite: true);
            File.SetAttributes(dest, FileAttributes.Normal); // files on a CD are read-only
            emit(WritePhase.Copying, $"Copied {path}", (done += size) / total);
        }
        Volumes.Flush(root);
        // Dismounting drops what Windows cached, so this reads the stick and not the PC's memory.
        if (!Volumes.Remount(root)) throw new StickError(StickErrorKind.Verify, new[] { $"Could not dismount {root} to read the stick back. Close any window showing the stick and try again." });
        done = 0;
        foreach (var (path, size) in files)
        {
            if (Hashing.Sha256(Path.Combine(root, path)) != Hashing.Sha256(Path.Combine(disc, path)))
                throw new StickError(StickErrorKind.Verify, new[] { $"{path}: content differs" });
            emit(WritePhase.Verifying, $"Checked {path}", (done += size) / total);
        }
    }
}

/// <summary>FreeDOS with the boot code that starts it, or the UEFI shell, taken from the boot template.</summary>
internal sealed record BootFiles(List<FatDisk.Entry> Files, FatDisk.Boot? Boot)
{
    internal const string AutoExec = "@ECHO OFF\r\nSET PATH=.;\\;\\LOCALE\r\nECHO.\r\nECHO FreeDOS is ready. Type DIR to see the files on this stick.\r\nECHO.\r\n";

    internal static BootFiles Load(string template, FormatBoot boot)
    {
        using var t = new TemplateReader(template);
        const string shell = "EFI/BOOT/BOOTX64.EFI";
        if (boot == FormatBoot.UefiShell) return new BootFiles(new() { new(shell, t.Read(shell)) }, null);
        var files = new List<FatDisk.Entry>
        {
            new("KERNEL.SYS", t.Read("KERNEL.SYS")), new("COMMAND.COM", t.Read("COMMAND.COM")), new("AUTOEXEC.BAT", Encoding.ASCII.GetBytes(AutoExec)),
        };
        // Keyboard and screen languages, as Rufus includes them.
        files.AddRange(t.List("LOCALE").Order(StringComparer.Ordinal).Select(n => new FatDisk.Entry("LOCALE/" + n, t.Read("LOCALE/" + n))));
        return new BootFiles(files, t.Boot());
    }
}

/// <summary>Reads files and boot code straight out of template.img; Windows can't mount a raw image.</summary>
internal sealed class TemplateReader : IDisposable
{
    readonly FileStream _file;
    readonly FatFileSystem _fs;
    readonly long _start;

    public TemplateReader(string template)
    {
        if (!File.Exists(template)) throw new StickError(StickErrorKind.Template, "No boot template yet: make it from the NY1 image first.");
        _file = new FileStream(template, FileMode.Open, FileAccess.Read, FileShare.Read);
        (_start, var length) = StickTemplate.FatPartition(_file);
        _fs = new FatFileSystem(new OffsetStream(_file, _start, length));
    }

    public byte[] Read(string path)
    {
        var name = path.Replace('/', '\\');
        if (!_fs.FileExists(name)) throw new StickError(StickErrorKind.Template, $"The boot template has no {path}.");
        using var s = _fs.OpenFile(name, FileMode.Open, FileAccess.Read);
        var data = new byte[s.Length];
        s.ReadExactly(data);
        return data;
    }

    public List<string> List(string folder) => !_fs.DirectoryExists(folder) ? new()
        : _fs.GetFiles(folder).Select(Fs.LastComponent).Where(n => !n.StartsWith('.')).ToList();

    public FatDisk.Boot Boot() => new(Sector(0), Sector(_start));

    byte[] Sector(long at)
    {
        var b = new byte[512];
        _file.Position = at;
        _file.ReadExactly(b);
        return b[510] == 0x55 && b[511] == 0xAA ? b : throw new StickError(StickErrorKind.Template, "The boot template is damaged.");
    }

    public void Dispose() { _fs.Dispose(); _file.Dispose(); }
}
