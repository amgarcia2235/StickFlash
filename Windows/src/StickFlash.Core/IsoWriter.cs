using System.Text;
using DiscUtils.Fat;

namespace StickFlash.Core;

public sealed record IsoReport(string Path, int FilesVerified);

/// <summary>Makes the iKVM ISO (Mac: ISOWriter). Its boot image is a small FAT32 disk: servers booting the old way see it as
/// a hard disk (El Torito hard-disk emulation), UEFI ones open its partition directly. Nothing but temporary files and the
/// ISO itself is written, so it needs no administrator rights.</summary>
public sealed class IsoWriter
{
    const int ImageBlock = 512; // the boot image begins 1 MiB into the ISO (2048-byte blocks)
    public string Template { get; init; } = StickTemplate.DefaultPath;

    /// <summary>"X11SSL-F BIOS 3.6 iKVM.iso"</summary>
    public static string FileName(StickSelection sel) =>
        string.Concat($"{sel.Catalog.DisplayName} BIOS {sel.Entry.Version} iKVM.iso".Select(c => "/\\:*?\"<>|".Contains(c) ? '-' : c));

    /// <summary>Scripts/isoboot.s, assembled by Scripts/isoboot.sh.</summary>
    internal static readonly byte[] BootCode = Convert.FromBase64String(
        "61gAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"
        + "+vwxwI7YvgB8uOAfjsCJ97kAAfOl6nR84B+O2I7QvOB7+4gWMX20CM0TchGD4T90DIkOGHzB6ghCiRYafA4fiz72fbhgAI7AvQUAZqHyfWYx0mYPtw4YfGb3"
        + "8UJSZjHSZg+3Dhp8ZvfxWYjWiMXA5AYI4YoWMX0x27gBAs0Tcx8xwIoWMX3NE011wL4RfayEwHQJtA67BwDNEOvy9Ov9jMCDwCCOwGb/BvJ9T3Waih4xfeoA"
        + "AGAAU3RpY2tGbGFzaDogY2FuJ3QgcmVhZCB0aGUgSVNPLgAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"
        + "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"
        + "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAVao=");

    public IsoReport Write(StickPlan plan, string iso, Action<WriteEvent> events)
    {
        if (plan.Mode != StickMode.Iso) throw new StickError(StickErrorKind.Blocked, new[] { "Only an iKVM ISO plan can be saved as an ISO." });
        if (plan.Blockers.Count > 0) throw new StickError(StickErrorKind.Blocked, plan.Blockers);
        void Emit(WritePhase phase, string message, double? fraction = null) => events(new WriteEvent(phase, message, fraction, true));

        // 1. Gather the files: DOS, the UEFI shell and AMI's tools from the template, then the plan's own.
        Emit(WritePhase.Checking, $"Reading {plan.Copies.Count} files…", 0);
        var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        FatDisk.Boot boot;
        using (var t = new TemplateReader(Template))
        {
            boot = t.Boot();
            foreach (var f in new[] { "KERNEL.SYS", "COMMAND.COM", "TOOLS/AFUDOS.EXE", "TOOLS/AFUEFI/AfuEfix64.efi", "EFI/BOOT/BOOTX64.EFI" }) files[f] = t.Read(f);
            foreach (var c in plan.Copies)
                files[c.Dest] = c.FromStick ? t.Read(c.Source) : File.Exists(c.Source) ? File.ReadAllBytes(c.Source)
                    : throw new StickError(StickErrorKind.Blocked, new[] { $"Missing: {c.Source}" });
        }
        foreach (var g in plan.Generated) files[g.Dest] = g.Data;

        // 2. Make the boot disk, just big enough. FAT32 needs at least 65,525 clusters, so never under 40 MB.
        Emit(WritePhase.Erasing, "Making the boot disk…");
        var entries = files.OrderBy(f => f.Key.Equals("KERNEL.SYS", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                           .Select(f => new FatDisk.Entry(f.Key, f.Value)).ToList();
        var megabytes = Math.Max(40, (int)(files.Values.Sum(f => (long)f.Length) * 1.03 / 1_048_576) + 12);
        var dir = Directory.CreateTempSubdirectory("stickflash-iso-").FullName;
        try
        {
            var image = Path.Combine(dir, "disc.img");
            var (where, _) = FatDisk.Make(image, megabytes * 2048L, "STICKFLASH", entries, boot, (uint)Random.Shared.NextInt64(1, uint.MaxValue), DateTime.Now);
            using (var h = new FileStream(image, FileMode.Open, FileAccess.ReadWrite))
            {
                h.SetLength(megabytes * 1_048_576L);
                AddBootCode(h, where["KERNEL.SYS"], files["KERNEL.SYS"].Length);
            }

            // 3. Wrap it, then read every file back out of the finished ISO.
            Emit(WritePhase.Copying, "Making the ISO…");
            var draft = Path.Combine(dir, "out.iso");
            using (var output = File.Create(draft))
            {
                output.Write(Header(megabytes * 1_048_576, DateTime.UtcNow));
                using var input = File.OpenRead(image);
                input.CopyTo(output, 4 << 20);
            }
            Verify(draft, files, (n, name) => Emit(WritePhase.Verifying, $"Verified {name}", (double)n / files.Count));
            Emit(WritePhase.Finishing, $"Saving {Path.GetFileName(iso)}…");
            File.Copy(draft, iso, overwrite: true);
            if (Hashing.Sha256(iso) != Hashing.Sha256(draft)) throw new StickError(StickErrorKind.Verify, new[] { $"{iso} isn't what was written." });
            Emit(WritePhase.Finishing, $"Saved {iso}", 1);
            return new IsoReport(iso, files.Count);
        }
        finally { try { Directory.Delete(dir, recursive: true); } catch { } }
    }

    /// <summary>Our boot code around the disk's own measurements (bytes 3-89), told where KERNEL.SYS is.</summary>
    static void AddBootCode(Stream disk, long kernel, int bytes)
    {
        const long at = FatDisk.Layout.Start * 512L;
        var sector = new byte[512];
        disk.Position = at;
        disk.ReadExactly(sector);
        var boot = BootCode.ToArray();
        sector.AsSpan(3, 87).CopyTo(boot.AsSpan(3));
        FatDisk.Bytes(FatDisk.Le32((uint)kernel), FatDisk.Le16((bytes + 511) / 512)).CopyTo(boot, 498);
        disk.Position = at;
        disk.Write(boot);
    }

    /// <summary>Reads the ISO with a separate FAT reader and compares every file.</summary>
    static void Verify(string iso, Dictionary<string, byte[]> files, Action<int, string> progress)
    {
        using var file = File.OpenRead(iso);
        const long start = ImageBlock * 2048L + FatDisk.Layout.Start * 512L;
        using var fs = new FatFileSystem(new OffsetStream(file, start, file.Length - start));
        var failures = new List<string>();
        var n = 0;
        foreach (var (path, data) in files)
        {
            var name = path.Replace('/', '\\');
            var ok = false;
            if (fs.FileExists(name))
            {
                using var s = fs.OpenFile(name, FileMode.Open, FileAccess.Read);
                var back = new byte[s.Length];
                s.ReadExactly(back);
                ok = back.AsSpan().SequenceEqual(data);
            }
            if (!ok) failures.Add($"{path}: content differs");
            progress(++n, path);
        }
        if (failures.Count > 0) throw new StickError(StickErrorKind.Verify, failures);
    }

    // MARK: The ISO around it

    static byte[] Be(byte[] le) => le.Reverse().ToArray();
    static byte[] Both16(int v) => FatDisk.Bytes(FatDisk.Le16(v), Be(FatDisk.Le16(v)));
    static byte[] Both32(int v) => FatDisk.Bytes(FatDisk.Le32((uint)v), Be(FatDisk.Le32((uint)v)));
    static byte[] Text(string s, int n) => Encoding.ASCII.GetBytes(s.PadRight(n)[..n]);

    /// <summary>Everything before the boot image: one folder holding BOOT.IMG, and the boot catalog.</summary>
    internal static byte[] Header(int imageBytes, DateTime utc)
    {
        var imageBlocks = (imageBytes + 2047) / 2048;
        var stamp = new[] { (byte)(utc.Year - 1900), (byte)utc.Month, (byte)utc.Day, (byte)utc.Hour, (byte)utc.Minute, (byte)utc.Second, (byte)0 };
        var stampText = FatDisk.Bytes(Encoding.ASCII.GetBytes(utc.ToString("yyyyMMddHHmmss", System.Globalization.CultureInfo.InvariantCulture) + "00"), new byte[1]);
        byte[] Record(int block, int bytes, bool folder, byte[] name)
        {
            var pad = name.Length % 2 == 0 ? 1 : 0;
            return FatDisk.Bytes(new[] { (byte)(33 + name.Length + pad), (byte)0 }, Both32(block), Both32(bytes), stamp, new[] { (byte)(folder ? 2 : 0), (byte)0, (byte)0 },
                                 Both16(1), new[] { (byte)name.Length }, name, new byte[pad]);
        }
        var output = new byte[ImageBlock * 2048];
        void Put(byte[] bytes, int block, int offset = 0) => bytes.CopyTo(output, block * 2048 + offset);
        var cd = Encoding.ASCII.GetBytes("CD001");
        var zeros = Enumerable.Repeat((byte)'0', 16).ToArray();

        // 16: the disc's description.
        Put(FatDisk.Bytes(new byte[] { 1 }, cd, new byte[] { 1, 0 }, Text("", 32), Text("STICKFLASH", 32), new byte[8],
                          Both32(ImageBlock + imageBlocks), new byte[32], Both16(1), Both16(1), Both16(2048), Both32(10),
                          FatDisk.Le32(19), FatDisk.Le32(0), Be(FatDisk.Le32(20)), FatDisk.Le32(0),
                          Record(21, 2048, true, new byte[] { 0 }), Text("", 128), Text("", 128), Text("", 128), Text("STICKFLASH", 128), Text("", 111),
                          stampText, stampText, zeros, new byte[1], zeros, new byte[1], new byte[] { 1 }), 16);
        // 17: where the boot catalog is. 18: end of the list.
        Put(FatDisk.Bytes(new byte[] { 0 }, cd, new byte[] { 1 }, Encoding.ASCII.GetBytes("EL TORITO SPECIFICATION")), 17);
        Put(FatDisk.Le32(22), 17, 71);
        Put(FatDisk.Bytes(new byte[] { 255 }, cd, new byte[] { 1 }), 18);
        // 19, 20: path tables. 21: the root folder.
        Put(FatDisk.Bytes(new byte[] { 1, 0 }, FatDisk.Le32(21), new byte[] { 1, 0, 0, 0 }), 19);
        Put(FatDisk.Bytes(new byte[] { 1, 0 }, Be(FatDisk.Le32(21)), new byte[] { 0, 1, 0, 0 }), 20);
        Put(FatDisk.Bytes(Record(21, 2048, true, new byte[] { 0 }), Record(21, 2048, true, new byte[] { 1 }),
                          Record(ImageBlock, imageBytes, false, Encoding.ASCII.GetBytes("BOOT.IMG;1"))), 21);
        // 22: the boot catalog. First entry: BIOS, hard-disk emulation. Second: UEFI, the partition itself (0 = to the end of the disc).
        var check = new byte[32];
        check[0] = 1;
        Encoding.ASCII.GetBytes("StickFlash").CopyTo(check, 4);
        check[30] = 0x55; check[31] = 0xAA;
        var sum = 0;
        for (var i = 0; i < 32; i += 2) sum += check[i] | check[i + 1] << 8;
        FatDisk.Le16(0x10000 - (sum & 0xFFFF)).CopyTo(check, 28);
        byte[] Entry(byte media, byte type, int count, int block) =>
            FatDisk.Bytes(new byte[] { 0x88, media, 0, 0, type, 0 }, FatDisk.Le16(count), FatDisk.Le32((uint)block), new byte[20]);
        Put(FatDisk.Bytes(check, Entry(4, 0x0B, 1, ImageBlock), new byte[] { 0x91, 0xEF, 1, 0 }, new byte[28],
                          Entry(0, 0, 0, ImageBlock + FatDisk.Layout.Start * 512 / 2048)), 22);
        return output;
    }
}
