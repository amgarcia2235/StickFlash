using DiscUtils.Fat;

namespace StickFlash.Core;

/// <summary>The reusable boot image: the NY1 stick with its board folders emptied.</summary>
public static class StickTemplate
{
    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "StickFlash", "template.img");

    public static bool Exists => File.Exists(DefaultPath);

    static readonly string[] Needed =
    {
        "EFI/BOOT/BOOTX64.EFI", "EFI/FWMENU/FWMENU.EFI", "FWMENU.EXE", "KERNEL.SYS",
        "TOOLS/AFUEFI/AfuEfix64.efi", "TOOLS/AFUDOS.EXE", "STARTUP.NSH", "MENU.BAT",
    };

    /// <summary>Copies the NY1 image (the original is never opened for writing), then empties FW, UEFI and BACKUP.
    /// The Mac uses hdiutil to mount the copy; Windows can't mount a raw .img, so this edits its FAT32 partition directly.</summary>
    public static void Build(string source, string? dest = null, Action<string>? log = null)
    {
        dest ??= DefaultPath;
        log ??= _ => { };
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        var tmp = dest + ".tmp";
        if (File.Exists(tmp)) File.Delete(tmp);
        log($"Copying {Path.GetFileName(source)}…");
        File.Copy(source, tmp);

        try
        {
            using (var file = new FileStream(tmp, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var (offset, length) = FatPartition(file);
                using var part = new OffsetStream(file, offset, length);
                using (var fs = new FatFileSystem(part))
                {
                    foreach (var needed in Needed)
                    {
                        if (!fs.FileExists(Dos(needed)))
                            throw new StickError(StickErrorKind.Template, $"{Path.GetFileName(source)} is not an NY1-style stick: {needed} is missing.");
                    }
                    foreach (var folder in new[] { "FW", "UEFI", "BACKUP" })
                    {
                        if (fs.DirectoryExists(folder))
                        {
                            foreach (var f in fs.GetFiles(folder)) fs.DeleteFile(f);
                            foreach (var d in fs.GetDirectories(folder)) DeleteTree(fs, d);
                        }
                        log($"Emptied \\{folder}");
                    }
                    if (fs.FileExists("README.TXT")) fs.DeleteFile("README.TXT");
                    CleanMacFiles(fs);
                }
                // DiscUtils leaves the FAT32 free-space hint as it was; recount it so fsck/chkdsk find nothing to fix.
                RefreshFsInfo(part);
            }
            if (File.Exists(dest)) File.Delete(dest);
            File.Move(tmp, dest);
            log($"Template ready: {dest}");
        }
        catch (StickError)
        {
            TryDelete(tmp);
            throw;
        }
        catch (Exception e)
        {
            TryDelete(tmp);
            throw new StickError(StickErrorKind.Template, $"Could not read the image's FAT32 partition: {e.Message}");
        }
    }

    static string Dos(string path) => path.Replace('/', '\\');

    static void TryDelete(string path) { try { File.Delete(path); } catch { } }

    static void DeleteTree(FatFileSystem fs, string dir)
    {
        foreach (var f in fs.GetFiles(dir)) fs.DeleteFile(f);
        foreach (var d in fs.GetDirectories(dir)) DeleteTree(fs, d);
        fs.DeleteDirectory(dir);
    }

    /// <summary>Finder/Spotlight litter that DOS and the UEFI menu would otherwise list.</summary>
    static void CleanMacFiles(FatFileSystem fs)
    {
        foreach (var name in new[] { ".fseventsd", ".Spotlight-V100", ".Trashes", ".TemporaryItems" })
            if (fs.DirectoryExists(name)) DeleteTree(fs, name);
        void Walk(string dir)
        {
            foreach (var f in fs.GetFiles(dir))
            {
                var n = Path.GetFileName(f);
                if (n.StartsWith("._") || n == ".DS_Store") fs.DeleteFile(f);
            }
            foreach (var d in fs.GetDirectories(dir)) Walk(d);
        }
        Walk("");
    }

    /// <summary>Recomputes the FAT32 FSInfo free-cluster count and next-free hint from the FAT itself.</summary>
    internal static void RefreshFsInfo(Stream part)
    {
        var boot = new byte[512];
        part.Position = 0;
        if (part.Read(boot, 0, 512) != 512) return;
        int U16(byte[] b, int at) => BitConverter.ToUInt16(b, at);
        long U32(byte[] b, int at) => BitConverter.ToUInt32(b, at);
        if (U16(boot, 0x16) != 0) return; // FAT12/16 have no FSInfo
        int bytesPerSector = U16(boot, 0x0B), sectorsPerCluster = boot[0x0D], reserved = U16(boot, 0x0E), fats = boot[0x10];
        long fatSectors = U32(boot, 0x24), totalSectors = U32(boot, 0x20);
        int fsInfoSector = U16(boot, 0x30);
        if (bytesPerSector == 0 || sectorsPerCluster == 0 || fsInfoSector == 0 || fsInfoSector == 0xFFFF) return;

        var info = new byte[bytesPerSector];
        part.Position = (long)fsInfoSector * bytesPerSector;
        if (part.Read(info, 0, info.Length) != info.Length) return;
        if (U32(info, 0) != 0x41615252 || U32(info, 484) != 0x61417272) return;

        var dataSectors = totalSectors - reserved - fats * fatSectors;
        var clusters = dataSectors / sectorsPerCluster;
        var fat = new byte[fatSectors * bytesPerSector];
        part.Position = (long)reserved * bytesPerSector;
        var read = 0;
        while (read < fat.Length) { var n = part.Read(fat, read, fat.Length - read); if (n == 0) break; read += n; }

        long free = 0, nextFree = -1;
        for (long c = 2; c < clusters + 2 && c * 4 + 4 <= read; c++)
        {
            if ((BitConverter.ToUInt32(fat, (int)(c * 4)) & 0x0FFFFFFF) != 0) continue;
            free++;
            if (nextFree < 0) nextFree = c;
        }
        BitConverter.GetBytes((uint)free).CopyTo(info, 488);
        BitConverter.GetBytes(nextFree < 0 ? 0xFFFFFFFFu : (uint)nextFree).CopyTo(info, 492);
        part.Position = (long)fsInfoSector * bytesPerSector;
        part.Write(info, 0, info.Length);
        part.Flush();
    }

    /// <summary>Byte range of the FAT partition: the first FAT entry of the MBR, or the whole image if it has no partition table.</summary>
    internal static (long Offset, long Length) FatPartition(Stream image)
    {
        var sector = new byte[512];
        image.Position = 0;
        if (image.Read(sector, 0, 512) != 512) throw new InvalidDataException("The image is smaller than one sector.");
        image.Position = 0;
        bool Ascii(int at, string text) => System.Text.Encoding.ASCII.GetString(sector, at, text.Length) == text;
        if (Ascii(0x52, "FAT32") || Ascii(0x36, "FAT")) return (0, image.Length); // superfloppy
        if (sector[510] != 0x55 || sector[511] != 0xAA) throw new InvalidDataException("No MBR or FAT boot sector found.");
        byte[] fatTypes = { 0x01, 0x04, 0x06, 0x0B, 0x0C, 0x0E, 0xEF };
        for (var i = 0; i < 4; i++)
        {
            var e = 446 + i * 16;
            if (!fatTypes.Contains(sector[e + 4])) continue;
            long start = BitConverter.ToUInt32(sector, e + 8);
            long count = BitConverter.ToUInt32(sector, e + 12);
            if (start == 0 || count == 0) continue;
            return (start * 512, Math.Min(count * 512, image.Length - start * 512));
        }
        throw new InvalidDataException("The MBR has no FAT partition.");
    }
}

/// <summary>A window onto part of another stream (one partition of a disk image).</summary>
internal sealed class OffsetStream : Stream
{
    readonly Stream _inner;
    readonly long _offset, _length;
    long _position;

    public OffsetStream(Stream inner, long offset, long length) { _inner = inner; _offset = offset; _length = length; }

    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => _inner.CanWrite;
    public override long Length => _length;
    public override long Position { get => _position; set => _position = value; }
    public override void Flush() => _inner.Flush();

    public override int Read(byte[] buffer, int offset, int count)
    {
        var n = (int)Math.Max(0, Math.Min(count, _length - _position));
        if (n == 0) return 0;
        _inner.Position = _offset + _position;
        var read = _inner.Read(buffer, offset, n);
        _position += read;
        return read;
    }

    public override void Write(byte[] buffer, int offset, int count)
    {
        if (_position + count > _length) throw new IOException("Write past the end of the partition.");
        _inner.Position = _offset + _position;
        _inner.Write(buffer, offset, count);
        _position += count;
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        _position = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => _position + offset,
            _ => _length + offset,
        };
        return _position;
    }

    public override void SetLength(long value) => throw new NotSupportedException();
}
