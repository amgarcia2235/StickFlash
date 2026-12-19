using System.Text;

namespace StickFlash.Core;

/// <summary>The start of a disk holding one FAT32 partition, up to the last used cluster. Everything after it is
/// free space. Sources/StickFlashCore/StickFormatter.swift makes the same bytes; this one also writes long names.</summary>
internal static class FatDisk
{
    internal sealed record Entry(string Path, byte[] Data);

    internal sealed record Layout(int Cluster, int Count, int Reserved, int Fat)
    {
        public const int Start = 2048;
        public int Data => Reserved + 2 * Fat;
        public int Clusters => (Count - Data) / Cluster;
        /// <summary>Where a cluster begins on the disk, in sectors.</summary>
        public long Lba(int cluster) => Start + Data + (long)(cluster - 2) * Cluster;
    }

    /// <summary>Boot code for the partition table and the partition, when the disk should start something.</summary>
    internal sealed record Boot(byte[] Mbr, byte[] Sector);

    /// <summary>Prints a line and restarts when a key is pressed. The message follows the 29 bytes of code.</summary>
    static byte[] NotBootable(int origin)
    {
        var text = origin + 29;
        byte[] code = { 0x0E, 0x1F, 0xBE, (byte)text, (byte)(text >> 8), 0xAC, 0x22, 0xC0, 0x74, 0x0B, 0x56, 0xB4, 0x0E, 0xBB, 0x07, 0x00,
                        0xCD, 0x10, 0x5E, 0xEB, 0xF0, 0x32, 0xE4, 0xCD, 0x16, 0xCD, 0x19, 0xEB, 0xFE };
        return code.Concat(Encoding.ASCII.GetBytes("This USB stick can't start a computer. Take it out and press a key.\r\n\0")).ToArray();
    }

    /// <summary>Cluster sizes as Windows picks them; the files start on a 1 MiB boundary, which flash drives like.</summary>
    internal static Layout Plan(long sectors)
    {
        const int gb = 2_097_152;
        var whole = Math.Min((sectors - Layout.Start - 2048) / 2048 * 2048, int.MaxValue / 2048 * 2048); // the last 1 MiB stays free, for the spare GPT
        if (whole <= 0) throw TooSmall();
        var count = (int)whole;
        var cluster = count <= 8 * gb ? 8 : count <= 16 * gb ? 16 : count <= 32 * gb ? 32 : 64;
        while (cluster > 1 && count / cluster < 70_000) cluster /= 2;
        var fat = ((count / cluster + 2) * 4 + 511) / 512;
        var l = new Layout(cluster, count, 32 + (2048 - (32 + 2 * fat) % 2048) % 2048, fat);
        return l.Clusters >= 65_525 ? l : throw TooSmall();
    }

    static StickError TooSmall() => new(StickErrorKind.Unsafe, "This drive is too small for FAT32.");

    sealed class Folder
    {
        public readonly List<string> Folders = new();
        public readonly List<Entry> Files = new();
        public int First, Count;
    }

    /// <summary>Writes the disk's start to `path`. Returns each file's first sector, and what goes in the disk's
    /// last 1 MiB: zeros, or the spare GPT.</summary>
    /// <param name="type">The partition's type in the table: 0x0C is FAT32, 0x07 is for exFAT and NTFS.</param>
    internal static (Dictionary<string, long> Where, byte[] End) Make(string path, long sectors, string label, IReadOnlyList<Entry> files,
                                                                        Boot? boot, uint serial, DateTime date, byte[]? gpt = null, byte type = 0x0C)
    {
        var l = Plan(sectors);
        var clusterBytes = l.Cluster * 512;

        var folders = new SortedDictionary<string, Folder>(StringComparer.Ordinal) { [""] = new() };
        Folder Open(string p)
        {
            if (folders.TryGetValue(p, out var f)) return f;
            Open(Parent(p)).Folders.Add(p);
            return folders[p] = new Folder();
        }
        foreach (var f in files) Open(Parent(f.Path)).Files.Add(f);
        foreach (var f in folders.Values) f.Folders.Sort(StringComparer.Ordinal);

        // DOS names are unique within a folder; names that aren't DOS ones also get their long form.
        var names = new Dictionary<string, (byte[] Long, byte[] Short)>();
        foreach (var f in folders.Values)
        {
            var taken = new HashSet<string>();
            var all = f.Folders.Concat(f.Files.Select(x => x.Path)).ToList();
            foreach (var p in all.OrderBy(p => IsDosName(Name(p).ToUpperInvariant()) ? 0 : 1)) names[p] = MakeName(Name(p), taken);
        }

        // Give every folder and file a run of clusters: folders first, files in the order given (KERNEL.SYS early).
        var next = 2;
        (int First, int Count) Take(long bytes)
        {
            var n = (int)((bytes + clusterBytes - 1) / clusterBytes);
            var at = n == 0 ? 0 : next;
            next += n;
            return (at, n);
        }
        foreach (var f in folders.Values)
            (f.First, f.Count) = Take((2 + f.Folders.Concat(f.Files.Select(x => x.Path)).Sum(p => names[p].Long.Length / 32 + 1)) * 32L);
        var runs = new Dictionary<string, (int First, int Count)>();
        foreach (var f in files)
            if (!runs.TryAdd(f.Path, Take(f.Data.Length))) throw new StickError(StickErrorKind.Disk, $"{f.Path} is listed twice.");
        if (next - 2 > l.Clusters) throw new StickError(StickErrorKind.Unsafe, "The files don't fit on this drive.");

        int day = Math.Max(0, date.Year - 1980) << 9 | date.Month << 5 | date.Day, time = date.Hour << 11 | date.Minute << 5 | date.Second / 2;
        byte[] Line(byte[] name, byte attributes, int first, int size) => Bytes(name, new byte[] { attributes, 0, 0 }, Le16(time), Le16(day), Le16(day),
            Le16(first >> 16), Le16(time), Le16(day), Le16(first), Le32((uint)size));

        // Boot sector: our measurements inside the boot code.
        var volume = Padded(label, 11);
        var sector = boot?.Sector.ToArray() ?? new byte[512];
        Bytes(new byte[] { 0xEB, 0x58, 0x90 }, Encoding.ASCII.GetBytes("MSDOS5.0"), Le16(512), new[] { (byte)l.Cluster }, Le16(l.Reserved),
              new byte[] { 2, 0, 0, 0, 0, 0xF8, 0, 0 }, Le16(63), Le16(255), Le32(Layout.Start), Le32((uint)l.Count), Le32((uint)l.Fat), new byte[4], Le32(2),
              Le16(1), Le16(6), new byte[12], new byte[] { 0x80, 0, 0x29 }, Le32(serial), volume, Encoding.ASCII.GetBytes("FAT32   ")).CopyTo(sector, 0);
        var mbr = boot?.Mbr.ToArray() ?? new byte[512];
        if (boot == null)
        {
            NotBootable(0x7C00 + 90).CopyTo(sector, 90);
            NotBootable(0x7C00).CopyTo(mbr, 0);
        }
        Bytes(Le32(serial), new byte[2], gpt == null ? Partition(l.Count, boot != null, type)
              : Bytes(new byte[] { 0, 0, 2, 0, 0xEE, 0xFF, 0xFF, 0xFF }, Le32(1), Le32((uint)Math.Min(sectors - 1, uint.MaxValue))), new byte[48], new byte[] { 0x55, 0xAA }).CopyTo(mbr, 440);
        sector[510] = 0x55; sector[511] = 0xAA;
        var info = new byte[512];
        Le32(0x41615252).CopyTo(info, 0);
        Bytes(Le32(0x61417272), Le32((uint)(l.Clusters - (next - 2))), Le32((uint)next)).CopyTo(info, 484);
        info[510] = 0x55; info[511] = 0xAA;

        // The table of cluster runs.
        var table = new byte[next * 4];
        Le32(0x0FFFFFF8).CopyTo(table, 0);
        Le32(0x0FFFFFFF).CopyTo(table, 4);
        foreach (var (first, count) in folders.Values.Select(f => (f.First, f.Count)).Concat(runs.Values))
            for (var c = first; c < first + count; c++)
                Le32(c == first + count - 1 ? 0x0FFFFFFF : (uint)c + 1).CopyTo(table, c * 4);

        using var h = new FileStream(path, FileMode.Create, FileAccess.ReadWrite);
        h.SetLength(l.Lba(next) * 512);
        void Put(byte[] data, long lba) { h.Position = lba * 512; h.Write(data); }
        Put(mbr, 0);
        var end = new byte[1 << 20];
        if (gpt != null)
        {
            var (head, last) = Gpt(gpt, sectors, l.Count);
            Put(head, 1);
            last.CopyTo(end, end.Length - last.Length);
        }
        foreach (var copy in new[] { 0, 6 }) { Put(sector, Layout.Start + copy); Put(info, Layout.Start + copy + 1); }
        for (var copy = 0; copy < 2; copy++) Put(table, Layout.Start + l.Reserved + copy * l.Fat);
        foreach (var (p, f) in folders)
        {
            var list = p.Length == 0 ? new List<byte[]> { Line(volume, 0x08, 0, 0) }
                : new List<byte[]> { Line(Padded(".", 11), 0x10, f.First, 0), Line(Padded("..", 11), 0x10, Parent(p).Length == 0 ? 0 : folders[Parent(p)].First, 0) };
            foreach (var x in f.Folders) { list.Add(names[x].Long); list.Add(Line(names[x].Short, 0x10, folders[x].First, 0)); }
            foreach (var x in f.Files) { list.Add(names[x.Path].Long); list.Add(Line(names[x.Path].Short, 0x20, runs[x.Path].First, x.Data.Length)); }
            Put(Bytes(list.ToArray()), l.Lba(f.First));
        }
        foreach (var f in files.Where(f => f.Data.Length > 0)) Put(f.Data, l.Lba(runs[f.Path].First));
        return (files.ToDictionary(f => f.Path, f => l.Lba(runs[f.Path].First)), end);
    }

    /// <summary>One FAT32 entry. The BIOS reads the disk's shape from the end position, so it ends on head 254, sector 63.</summary>
    static byte[] Partition(int count, bool active, byte type)
    {
        const int start = Layout.Start, cylinder = 255 * 63;
        var last = Math.Min((start + (long)count - 1) / cylinder, 1023);
        return Bytes(new byte[] { (byte)(active ? 0x80 : 0), start / 63 % 255, start % 63 + 1, 0, type, 254, (byte)(63 | last >> 8 << 6), (byte)last },
                     Le32(start), Le32((uint)count));
    }

    internal static uint Crc32(byte[] bytes)
    {
        var c = uint.MaxValue;
        foreach (var b in bytes) { c ^= b; for (var i = 0; i < 8; i++) c = (c & 1) == 1 ? c >> 1 ^ 0xEDB88320 : c >> 1; }
        return ~c;
    }

    /// <summary>A GPT with one data partition: what goes after the first sector, and the spare copy at the disk's end.</summary>
    static (byte[] First, byte[] Last) Gpt(byte[] guid, long sectors, int count)
    {
        const long start = Layout.Start;
        static byte[] Le64(long v) => Bytes(Le32((uint)v), Le32((uint)(v >> 32)));
        var part = guid.ToArray();
        part[0] ^= 1;
        var table = new byte[128 * 128];
        Bytes(new byte[] { 0xA2, 0xA0, 0xD0, 0xEB, 0xE5, 0xB9, 0x33, 0x44, 0x87, 0xC0, 0x68, 0xB6, 0xB7, 0x26, 0x99, 0xC7 },
              part, Le64(start), Le64(start + count - 1), Le64(0), Encoding.Unicode.GetBytes("Main Data Partition")).CopyTo(table, 0);
        byte[] Header(long at, long other, long tableAt)
        {
            byte[] Make(uint crc) => Bytes(Encoding.ASCII.GetBytes("EFI PART"), new byte[] { 0, 0, 1, 0 }, Le32(92), Le32(crc), Le32(0), Le64(at), Le64(other),
                Le64(34), Le64(sectors - 34), guid, Le64(tableAt), Le32(128), Le32(128), Le32(Crc32(table)));
            return Bytes(Make(Crc32(Make(0))), new byte[420]);
        }
        return (Bytes(Header(1, sectors - 1, 2), table), Bytes(table, Header(sectors - 1, 1, sectors - 33)));
    }

    // MARK: Names

    static string Parent(string p) { var i = p.LastIndexOf('/'); return i < 0 ? "" : p[..i]; }
    static string Name(string p) => p[(p.LastIndexOf('/') + 1)..];

    static bool IsDosChar(char c) => c is >= 'A' and <= 'Z' or >= '0' and <= '9' || "!#$%&'()-@^_`{}~".Contains(c);

    static bool IsDosName(string name)
    {
        var parts = name.Split('.');
        return parts.Length <= 2 && parts[0].Length is >= 1 and <= 8 && (parts.Length == 1 || parts[1].Length is >= 1 and <= 3)
            && parts.All(p => p.All(IsDosChar));
    }

    static (byte[] Long, byte[] Short) MakeName(string name, HashSet<string> taken)
    {
        var upper = name.ToUpperInvariant();
        string stem, ext;
        if (IsDosName(upper))
        {
            var parts = upper.Split('.');
            (stem, ext) = (parts[0], parts.Length > 1 ? parts[1] : "");
            if (!taken.Add(stem + "." + ext)) throw new StickError(StickErrorKind.Disk, $"Two files are called {name}.");
        }
        else
        {
            var dot = upper.LastIndexOf('.');
            string Clean(string s) => new(s.Where(c => c is not (' ' or '.')).Select(c => IsDosChar(c) ? c : '_').ToArray());
            var (head, tail) = (Clean(dot > 0 ? upper[..dot] : upper), dot > 0 ? Clean(upper[(dot + 1)..]) : "");
            ext = tail[..Math.Min(3, tail.Length)];
            var n = 1;
            do { var mark = "~" + n++; stem = head[..Math.Min(8 - mark.Length, head.Length)] + mark; } while (!taken.Add(stem + "." + ext));
        }
        var dos = Padded(stem, 8).Concat(Padded(ext, 3)).ToArray();
        if (name == upper && IsDosName(upper)) return (Array.Empty<byte>(), dos);

        // Long name entries, last piece first, tied to the DOS name by its checksum.
        byte sum = 0;
        foreach (var b in dos) sum = (byte)((sum >> 1 | sum << 7) + b);
        var pieces = (name.Length + 12) / 13;
        var output = new List<byte>();
        for (var i = pieces; i >= 1; i--)
        {
            var text = new byte[26];
            for (var k = 0; k < 13; k++)
            {
                var at = (i - 1) * 13 + k;
                Le16(at < name.Length ? name[at] : at == name.Length ? 0 : 0xFFFF).CopyTo(text, k * 2);
            }
            output.AddRange(Bytes(new[] { (byte)(i | (i == pieces ? 0x40 : 0)) }, text[..10], new byte[] { 0x0F, 0, sum }, text[10..22], new byte[2], text[22..]));
        }
        return (output.ToArray(), dos);
    }

    // MARK: Bytes

    static byte[] Padded(string s, int n) => Encoding.ASCII.GetBytes(s.PadRight(n)[..n]);
    internal static byte[] Le16(int v) => new[] { (byte)v, (byte)(v >> 8) };
    internal static byte[] Le32(uint v) => new[] { (byte)v, (byte)(v >> 8), (byte)(v >> 16), (byte)(v >> 24) };
    internal static byte[] Bytes(params byte[][] parts) => parts.SelectMany(p => p).ToArray();
}
