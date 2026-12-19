using StickFlash.Core;
using Xunit;

namespace StickFlash.Core.Tests;

public class FormatTests
{
    static byte[] Disk(Action<string> make)
    {
        var path = Path.Combine(Path.GetTempPath(), $"fmt-{Guid.NewGuid()}.img");
        try { make(path); return File.ReadAllBytes(path); }
        finally { File.Delete(path); File.Delete(path + RawWriter.EndSuffix); }
    }

    /// <summary>The Mac app's FatDisk has the same check with the same number.</summary>
    [Fact]
    public void SameBytesAsMac()
    {
        var code = Enumerable.Repeat((byte)0xCC, 512).ToArray();
        byte[] end = Array.Empty<byte>();
        var start = Disk(p => end = FatDisk.Make(p, 2_000_000, "SAME",
            new List<FatDisk.Entry> { new("KERNEL.SYS", new byte[9000]), new("EFI/BOOT/A.EFI", new byte[] { 1, 2, 3 }) },
            new FatDisk.Boot(code, code), 0xDEADBEEF, new DateTime(2026, 12, 18, 10, 20, 30), Enumerable.Range(1, 16).Select(i => (byte)i).ToArray()).End);
        Assert.Equal("98b3a4c", FatDisk.Crc32(start.Concat(end).ToArray()).ToString("x"));
    }

    [Theory]
    [InlineData(FormatFileSystem.Fat32, 0x0C)]
    [InlineData(FormatFileSystem.ExFat, 0x07)]
    [InlineData(FormatFileSystem.Ntfs, 0x07)]
    public void BlankMbrHasTheRightType(FormatFileSystem fs, byte type)
    {
        var b = Disk(p => StickFormatter.MakeImage(p, 61_865_984_000, new FormatOptions(FileSystem: fs), "none"));
        Assert.Equal(type, b[450]);
        Assert.Equal(new byte[] { 0x55, 0xAA }, b[510..512]);
    }

    [Fact]
    public void ChoicesThatCantWorkAreCorrected()
    {
        Assert.Equal(new FormatOptions(FormatBoot.FreeDos, Name: "MY DOS STIC"),
                     new FormatOptions(FormatBoot.FreeDos, FormatScheme.Gpt, FormatFileSystem.Ntfs, "My dos: stick!").Checked());
        Assert.Equal(FormatFileSystem.Fat32, new FormatOptions(FormatBoot.UefiShell, FormatScheme.Gpt, FormatFileSystem.ExFat).Checked().FileSystem);
        Assert.Equal("USB STICK", new FormatOptions(Name: "  ").Checked().Name);
        Assert.Equal("A RM X", FormatOptions.CleanName("a\"'; rm $(x)"));
    }

    [Fact]
    public void ImagesAreRecognised()
    {
        ImageKind Kind(Action<byte[]> set)
        {
            var b = new byte[40_000];
            set(b);
            var path = Path.GetTempFileName();
            try { File.WriteAllBytes(path, b); return ImageFile.Inspect(path); } finally { File.Delete(path); }
        }
        void Cd(byte[] b) => "CD001"u8.CopyTo(b.AsSpan(32769));
        Assert.Equal(ImageKind.Files, Kind(Cd));
        Assert.Equal(ImageKind.Exact, Kind(b => { Cd(b); b[510] = 0x55; b[511] = 0xAA; b[450] = 0x0C; b[458] = 1; }));
        Assert.Throws<StickError>(() => Kind(_ => { }));
        Assert.Throws<StickError>(() => ImageFile.CheckDisc(new[] { ("isolinux\\isolinux.bin", 1L) }, "x.iso"));
        Assert.Throws<StickError>(() => ImageFile.CheckDisc(new[] { ("EFI\\BOOT\\BOOTX64.EFI", 1L), ("sources\\install.wim", 5_000_000_000L) }, "x.iso"));
        ImageFile.CheckDisc(new[] { ("efi\\boot\\bootx64.efi", 1L) }, "x.iso");
    }
}
