using System.Text;
using StickFlash.Core;
using Xunit;

namespace StickFlash.Core.Tests;

// Ported one for one from Tests/StickFlashCoreTests/ScannerTests.swift, plus a check that the
// catalog JSON stays the Mac app's format.

public class FolderNameTests
{
    [Fact]
    public void BiosAndBmc()
    {
        var n = new FolderName("X11SSL-F (BIOS 3.6, BMC 1.74.11)");
        Assert.Equal("X11SSL-F", n.Board);
        Assert.Equal("3.6", n.BiosVersion);
        Assert.Equal("1.74.11", n.BmcVersion);
        Assert.Equal(new[] { "X11SSL-F" }, n.Aliases);
    }

    [Fact]
    public void MultipleBoards()
    {
        var n = new FolderName("X10DRi-T + X10DRi (BIOS 3.4a)");
        Assert.Equal(new[] { "X10DRi-T", "X10DRi" }, n.Aliases);
        Assert.Equal("3.4a", n.BiosVersion);
    }

    [Fact]
    public void Revision()
    {
        var n = new FolderName("MZ33-AR1 rev 3.x (BIOS R26)");
        Assert.Equal("MZ33-AR1", n.Board);
        Assert.Equal("3.x", n.Revision);
        Assert.Equal("R26", n.BiosVersion);
    }

    [Fact]
    public void StickNamesWork()
    {
        Assert.Equal("X11SSL", StickNames.BoardFolder(Vendor.Supermicro, "X11SSL-F"));
        Assert.Equal("AR_E3C242D4", StickNames.BoardFolder(Vendor.AsrockRack, "E3C242D4U2-2T", BootMode.Uefi));
        Assert.Equal("V34A", StickNames.VersionFolder("3.4a"));
        Assert.Equal("R26", StickNames.VersionFolder("R26"));
    }
}

public class FileNameTests
{
    [Fact]
    public void DateFromName()
    {
        Assert.Equal("2025-04-25", LibraryScanner.DateFromFileName("BIOS_X11SSLF-089A_20250425_3.6_STD.bin"));
        Assert.Null(LibraryScanner.DateFromFileName("X10SRL1.BIN"));
    }
}

/// <summary>A small fake firmware library in a temp folder.</summary>
public sealed class Fixture
{
    public string Root { get; }

    public Fixture()
    {
        Root = Path.Combine(Path.GetTempPath(), "stickflash-" + Guid.NewGuid().ToString("N"));
        var image = Enumerable.Repeat((byte)0xAB, 1 << 20).ToArray();
        void Put(string path, byte[]? data = null)
        {
            var full = Fs.Join(Root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllBytes(full, data ?? Encoding.UTF8.GetBytes("x"));
        }
        Put("Supermicro/X10SRL-F (BIOS 3.4)/X10SRL1.609/X10SRL1.BIN", image);
        Put("Supermicro/X10SRL-F (BIOS 3.4)/X10SRL1.609/FLASH.BAT", Encoding.UTF8.GetBytes("fdt -r 50\r\nfdt -mauto %1\r\n"));
        Put("Supermicro/X10SRL-F (BIOS 3.4)/X10SRL1.609.zip");
        Put("ASRock Rack/TRX40D8-2N2T (BIOS 1.19F)/TRX40D8-2N2T_1.19F.ROM", image);
        Put("Gigabyte/MC13-LE3 (BIOS R23)/MC13-LE3_R23/f.nsh",
            Encoding.UTF8.GetBytes("echo -off\r\nSPI_UPD\\AfuEfix64.efi SPI_UPD\\image.bin /FAB /p /n /k /capsule\r\n"));
        Put("Gigabyte/MC13-LE3 (BIOS R23)/MC13-LE3_R23/SPI_UPD/image.bin", image);
        Put("Supermicro/X11SSL-F (BIOS 3.6, BMC 1.74.11)/BMC_X11AST2500_01.74.11.bin", image);
        Put("Supermicro/X11SSL-F (BIOS 3.6, BMC 1.74.11)/BIOS_X11SSLF-089A_20250425_3.6_STD/BIOS_X11SSLF-089A_20250425_3.6_STD.bin", image);
        Put("Supermicro/X11SSL-F (BIOS 3.6, BMC 1.74.11)/BIOS_X11SSLF-089A_20250425_3.6_STD/FLASH.BAT");
        Put("Supermicro/X11SSL-F (BIOS 3.6, BMC 1.74.11)/sum_2.14.0_Win_x86_64/big.bin", image);
    }

    public ScanResult Board(string name) => new LibraryScanner(Root).Scan().First(r => r.Catalog.Board == name);

    public StickSelection Selection(string board)
    {
        var r = Board(board);
        return new StickSelection(r.Folder, r.Catalog, r.Catalog.Bios[0]);
    }
}

public class ScannerFixtureTests
{
    readonly Fixture _f = new();

    [Fact]
    public void SupermicroDOS()
    {
        var b = _f.Board("X10SRL-F").Catalog.Bios[0];
        Assert.Equal(Recipe.SupermicroAfudos, b.Recipe);
        Assert.Equal(BootMode.Legacy, b.Boot);
        Assert.Equal("X10SRL1.609", b.Path);
        Assert.Equal("X10SRL1.BIN", b.Image);
        Assert.Equal("FLASH.BAT X10SRL1.BIN", b.Command);
    }

    [Fact]
    public void SkipsBMCAndToolFolders()
    {
        var r = _f.Board("X11SSL-F");
        Assert.Single(r.ImageCandidates);
        Assert.Equal("2025-04-25", r.Catalog.Bios[0].Date);
        Assert.Equal("1.74.11", r.Catalog.Bmc[0].Version);
        Assert.Equal("BMC_X11AST2500_01.74.11.bin", r.Catalog.Bmc[0].Path);
    }

    [Fact]
    public void AsrockBetaIsInstantFlash()
    {
        var b = _f.Board("TRX40D8-2N2T").Catalog.Bios[0];
        Assert.Equal(Recipe.AsrockrackAfuefi, b.Recipe);
        Assert.Equal(BootMode.Uefi, b.Boot);
        Assert.Equal(ReleaseStatus.Beta, b.Status);
    }

    [Fact]
    public void GigabyteFlagsMissingTool()
    {
        var r = _f.Board("MC13-LE3");
        var b = r.Catalog.Bios[0];
        Assert.Equal("SPI_UPD/image.bin", b.Image);
        Assert.Equal("MC13-LE3_R23", b.Path);
        Assert.Contains(r.Warnings, w => w.Contains("AfuEfix64.efi"));
    }

    [Fact]
    public void SavedCatalogWinsAndHashesAreIgnored()
    {
        var r = _f.Board("X10SRL-F");
        r.Catalog.Bios[0].Sha256 = new string('0', 64);
        r.Catalog.Bios[0].VendorChecksum16 = "0000";
        r.Catalog.BootKey = "F12";
        CatalogStore.Save(r.Catalog, r.Folder);

        var again = _f.Board("X10SRL-F");
        Assert.True(again.IsSaved);
        Assert.Equal("F12", again.Catalog.BootKey);
        Assert.Equal(new string('0', 64), again.Catalog.Bios[0].Sha256);
        StickPlan Plan(BiosEntry e) => StickPlanner.Plan(new[] { new StickSelection(again.Folder, again.Catalog, e) }, StickMode.Menu);
        Assert.Empty(Plan(again.Catalog.Bios[0]).Blockers);
        Assert.DoesNotContain(Plan(again.Catalog.Bios[0]).Warnings, w => w.Contains("hash", StringComparison.OrdinalIgnoreCase));

        var gone = again.Catalog.Clone().Bios[0];
        gone.Image = "GONE.BIN";
        Assert.True(gone.ImageMissing(again.Folder));
        Assert.Contains(Plan(gone).Blockers, b => b.Contains("isn't in the folder"));
    }

    [Fact]
    public void ReadsTheMacAppsCatalogFormat()
    {
        const string mac = """
        {
          "aliases" : [ "X11SSL-F" ],
          "bios" : [ {
            "boot" : "legacy", "command" : "FLASH.BAT X11SSLF9.425", "date" : "2025-04-25", "image" : "X11SSLF9.425",
            "path" : "BIOS_X11SSLF-089A_20250425_3.6_STD", "recipe" : "supermicro-afudos", "sha256_source" : "Firmware Reference",
            "status" : "release", "version" : "3.6"
          } ],
          "bmc" : [ { "method" : "bmc-web", "version" : "1.74.11" } ],
          "board" : "X11SSL-F", "boot_key" : "F11", "post_flash" : [ "Set date and time" ], "schema" : 1,
          "setup_key" : "DEL", "smbios_match" : [ "X11SSL-F" ], "vendor" : "Supermicro"
        }
        """;
        var c = CatalogStore.Decode(Encoding.UTF8.GetBytes(mac));
        Assert.Equal(Vendor.Supermicro, c.Vendor);
        Assert.Equal(Recipe.SupermicroAfudos, c.Bios[0].Recipe);
        Assert.Equal("Firmware Reference", c.Bios[0].Sha256Source);
        var json = Encoding.UTF8.GetString(CatalogStore.Encode(c));
        Assert.Contains("\"sha256_source\": \"Firmware Reference\"", json);
        Assert.Contains("\"vendor\": \"Supermicro\"", json);
        Assert.DoesNotContain("\"notes\"", json); // empty optionals are left out, as on the Mac
        Assert.True(c.SameAs(CatalogStore.Decode(CatalogStore.Encode(c))));
    }
}

public class SafetyTests
{
    static readonly string SystemRoot = (Environment.GetEnvironmentVariable("SystemDrive") ?? "C:") + "\\";

    static DiskInfo Disk(bool onInternalBus = false, bool isVirtual = false, long size = 32_000_000_000, string[]? volumes = null) => new()
    {
        Identifier = "PhysicalDrive9", MediaName = "Test", Size = size, IsInternal = onInternalBus, IsVirtual = isVirtual,
        BusProtocol = "USB", Volumes = volumes ?? Array.Empty<string>(),
    };

    [Fact]
    public void RefusesUnsafeTargets()
    {
        Assert.Throws<StickError>(() => Disks.CheckWritable(Disk(onInternalBus: true), 1, true));
        Assert.Throws<StickError>(() => Disks.CheckWritable(Disk(isVirtual: true), 1, false));
        Assert.Throws<StickError>(() => Disks.CheckWritable(Disk(isVirtual: true) with { OwnedByUser = false }, 1, true));
        Assert.Throws<StickError>(() => Disks.CheckWritable(Disk() with { IsWritableMedia = false }, 1, false));
        Assert.Throws<StickError>(() => Disks.CheckWritable(Disk(volumes: new[] { SystemRoot }), 1, false));
        Assert.Throws<StickError>(() => Disks.CheckWritable(Disk() with { IsSystemDisk = true }, 1, false));
        Assert.Throws<StickError>(() => Disks.CheckWritable(Disk(size: 1_000_000_000), 2_000_000_000, false));
        Assert.Throws<StickError>(() => Disks.CheckWritable(Disk(size: 2_000_000_000_000), 1, false));
        Disks.CheckWritable(Disk(), 1, false); // does not throw
    }

    [Fact]
    public void RejectsBadIdentifiers()
    {
        Assert.Throws<StickError>(() => Disks.Info("disk0s1;rm"));
        Assert.Throws<StickError>(() => Disks.Info("/dev/disk4"));
        Assert.Equal("PhysicalDrive4", Disks.ParseIdentifier("4"));
        Assert.Equal("PhysicalDrive4", Disks.ParseIdentifier(@"\\.\PhysicalDrive4"));
    }

    [Fact]
    public void DosNames()
    {
        Assert.Equal("X11SSL36.BIN", StickNames.DosImageName("BIOS_X11SSLF-089A_20250425_3.6_STD.bin", "X11SSL-F", "3.6"));
        Assert.Equal("X10SRL1.BIN", StickNames.DosImageName("X10SRL1.BIN", "X10SRL-F", "3.4"));
    }
}

public class AutoFlashTests
{
    readonly Fixture _f = new();

    [Fact]
    public void LegacyAutoexec()
    {
        var plan = StickPlanner.Plan(new[] { _f.Selection("X10SRL-F") }, StickMode.Auto);
        Assert.Empty(plan.Blockers);
        var auto = plan.Generated.First(g => g.Dest == "AUTOEXEC.BAT").Text;
        Assert.Contains("CD \\FW\\X10SRL\\V34", auto);
        Assert.Contains("CALL FLASH.BAT X10SRL1.BIN", auto);
        Assert.Contains("IF EXIST \\DONE.TXT GOTO DONE", auto);
        // Every run makes its own backup: a second server must never be flashed without one.
        Assert.Contains("SET BK=\\BACKUP\\X10SRL.ROM\nIF EXIST %BK% SET BK=\\BACKUP\\X10SRL.RO2\n", auto);
        Assert.Contains("IF EXIST %BK% GOTO BKFULL", auto);
        Assert.DoesNotContain("GOTO FLASH", auto);
        Assert.Contains("IF NOT EXIST \\RESULT.TXT GOTO FIRST", auto);
        Assert.DoesNotContain("/X", auto);
        // AFUDOS wants the file first: "/O<file>" only opens its help screen (seen in the Mac boot test).
        Assert.Contains(".EXE %BK% /O", auto);
        Assert.DoesNotContain("/O%BK%", auto);
    }

    string Menu(string board) => StickPlanner.Plan(new[] { _f.Selection(board) }, StickMode.Menu)
        .Generated.First(g => g.Dest.EndsWith("/MENU.TXT")).Text;

    [Fact]
    public void MenuBackupPutsTheFileFirst()
    {
        Assert.Contains("{BACKUP} /O", Menu("X10SRL-F"));
        Assert.DoesNotContain("/O{BACKUP}", Menu("X10SRL-F"));
    }

    [Theory]
    [InlineData("WRX90 WS EVO", null, "ASRock WRX90-WS-EVO")]
    [InlineData("X10DRi-T + X10DRi", null, "ASRock X10DRi-T + X10DRi")]
    [InlineData("MZ33-AR1", "3.x", "ASRock MZ33-AR1 rev 3.x")]
    public void MenuLabelKeepsBoardNamesMatchable(string board, string? revision, string label) =>
        Assert.Equal(label, StickPlanner.MenuLabel(new BoardCatalog { Vendor = Vendor.Asrock, Board = board, Revision = revision }));

    [Theory]
    [InlineData("afudos %1 /P /B /N /K /R /ME", 3)]
    [InlineData("AFUDOSU.EXE %1 /P /B /N /K /R /FDT /MER /OPR", 3)]
    [InlineData("AFUDOSU.EXE %1 /P /B /N /K /R", 2)]
    public void MenuWarnsAboutWhatTheScriptErases(string command, int level)
    {
        var f = Path.GetTempFileName();
        File.WriteAllText(f, "@echo off\r\n" + command + "\r\n");
        Assert.Equal(level, StickPlanner.WipeLevel(f));
    }

    /// <summary>Gigabyte's /FAB script only works with Gigabyte's own tool.</summary>
    [Fact]
    public void GigabyteScriptNeedsItsOwnTool()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        Directory.CreateDirectory(Path.Combine(dir, "SPI_UPD"));
        File.WriteAllText(Path.Combine(dir, "f.nsh"), "SPI_UPD\\AfuEfix64.efi SPI_UPD\\image.bin /FAB /p /n /k /capsule");
        Assert.True(StickPlanner.NeedsGigabyteTool(dir, "f.nsh"));
        File.WriteAllText(Path.Combine(dir, "SPI_UPD", "AfuEfix64.efi"), "x");
        Assert.False(StickPlanner.NeedsGigabyteTool(dir, "f.nsh"));
    }

    /// <summary>Supermicro's H13 script is UTF-16 and only prints its usage text unless it gets the BMC login.</summary>
    [Fact]
    public void ReadsUtf16Scripts()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        File.WriteAllText(Path.Combine(dir, "flash.nsh"), "echo * Usage: flash.nsh <BMC Username> <BMC Password> <BIOS Filename>\r\n", System.Text.Encoding.Unicode);
        Assert.True(StickPlanner.NeedsBmcLogin(dir));
        File.WriteAllText(Path.Combine(dir, "flash.nsh"), "AfuEfix64.efi a.rom /P /X\r\n", System.Text.Encoding.Unicode);
        Assert.False(StickPlanner.NeedsBmcLogin(dir));
        Assert.Equal(new[] { "flash.nsh" }, LibraryScanner.BoardCheckBypassScripts(dir));
    }

    /// <summary>The menu program shows NOTE lines only inside an info entry (ACT=9).</summary>
    [Fact]
    public void MenuNotesCanBeRead()
    {
        foreach (var board in new[] { "X10SRL-F", "TRX40D8-2N2T" })
            Assert.Equal(2, Menu(board).Split("ACT=9|").Length);
        Assert.Equal("ACT=9|Read first: notes for this board|", Menu("X10SRL-F").Split('\n').First(l => l.StartsWith("ACT=")));
    }

    [Fact]
    public void UefiStartup()
    {
        var plan = StickPlanner.Plan(new[] { _f.Selection("TRX40D8-2N2T") }, StickMode.Auto);
        var nsh = plan.Generated.First(g => g.Dest == "STARTUP.NSH").Text;
        Assert.Contains("smbiosview -t 2", nsh);
        Assert.Contains("\\TOOLS\\AFUEFI\\AfuEfix64.efi TRX40D8-2N2T_1.19F.ROM /P /B /N /K", nsh);
        Assert.Contains("if not %lasterror% == 0x0 then", nsh);
        // smbiosview fills the screen, so what the stick flashes has to come after it.
        Assert.True(nsh.IndexOf("smbiosview -t 2") < nsh.IndexOf("This stick flashes:"));
        Assert.DoesNotContain(plan.Generated, g => g.Dest == "AUTOEXEC.BAT");
    }

    [Fact]
    public void OneBoardOnly()
    {
        var plan = StickPlanner.Plan(new[] { _f.Selection("X10SRL-F"), _f.Selection("TRX40D8-2N2T") }, StickMode.Auto);
        Assert.NotEmpty(plan.Blockers);
    }

    [Fact]
    public void MenuStickLayout()
    {
        var plan = StickPlanner.Plan(new[] { _f.Selection("X11SSL-F"), _f.Selection("MC13-LE3") }, StickMode.Menu);
        Assert.Empty(plan.Blockers);
        Assert.Contains(plan.Copies, c => c.Dest == "FW/X11SSL/V36/X11SSL36.BIN");
        Assert.DoesNotContain(plan.Copies, c => c.Dest.EndsWith(".zip"));
        // Its script needs Gigabyte's own tool (/FAB), so AMI's isn't put in its place and the menu offers no flash.
        Assert.DoesNotContain(plan.Copies, c => c.FromStick);
        var menu = plan.Generated.Single(g => g.Dest == "UEFI/GB_MC13/R23/MENU.TXT").Text;
        Assert.Contains("ACT=0|Back up", menu);
        Assert.DoesNotContain("ACT=2|", menu);
        Assert.All(plan.Generated, g => Assert.DoesNotContain("\n", Encoding.UTF8.GetString(g.Data).Replace("\r\n", "")));
    }
}

public class BoardCheckBypassTests
{
    readonly string _root;

    public BoardCheckBypassTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "stickflash-x-" + Guid.NewGuid().ToString("N"));
        var image = Enumerable.Repeat((byte)0xCD, 1 << 20).ToArray();
        void Put(string path, byte[] data)
        {
            var full = Fs.Join(_root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllBytes(full, data);
        }
        // Like the MZ33-AR1: the board's own f.nsh is fine, a migration script next to it uses /x.
        const string gb = "Gigabyte/MZ99-T (BIOS R01)/";
        Put(gb + "f.nsh", Encoding.UTF8.GetBytes("echo -off\r\nAfuEfix64.efi flash_T.rom /p /b /n /k /l\r\n"));
        Put(gb + "f_GtoT.nsh", Encoding.UTF8.GetBytes("echo -off\r\nSPI_UPD\\AfuEfix64.efi flash_T.rom /p /b /n /k /x /l\r\n"));
        Put(gb + "AfuEfix64.efi", Encoding.UTF8.GetBytes("efi"));
        Put(gb + "flash_T.rom", image);
        // A Supermicro package whose only flash script forces /X.
        const string sm = "Supermicro/X99T-F (BIOS 1.0)/";
        Put(sm + "X99T.BIN", image);
        Put(sm + "FLASH.BAT", Encoding.UTF8.GetBytes("@echo off\r\nrem afudos %1 /P /B /N\r\nafudos %1 /P /B /N /X\r\n"));
    }

    (ScanResult, StickSelection) Selection(string board)
    {
        var r = new LibraryScanner(_root).Scan().First(r => r.Catalog.Board == board);
        return (r, new StickSelection(r.Folder, r.Catalog, r.Catalog.Bios[0]));
    }

    [Fact]
    public void SpotsXOnlyInLinesThatRun()
    {
        Assert.True(LibraryScanner.RunsAfuWithX("afudos %1 /P /B /N /X"));
        Assert.True(LibraryScanner.RunsAfuWithX("  SPI_UPD\\AfuEfix64.efi a.rom /p /x /l"));
        Assert.True(LibraryScanner.RunsAfuWithX("echo @afudosu.exe %1 /X >>AMI2.BAT"));
        Assert.False(LibraryScanner.RunsAfuWithX("rem afudos %1 /X"));
        Assert.False(LibraryScanner.RunsAfuWithX("# afuefix64.efi %1 /x"));
        Assert.False(LibraryScanner.RunsAfuWithX(":: afudos %1 /X"));
        Assert.False(LibraryScanner.RunsAfuWithX("echo afudos %1 /X"));
        Assert.False(LibraryScanner.RunsAfuWithX("afudos %1 /P /B /N /K /R /ME"));
        Assert.False(LibraryScanner.RunsAfuWithX("afuefix64.efi a.rom /XYZ"));
        Assert.False(LibraryScanner.RunsAfuWithX("copy a.rom /x"));
    }

    [Fact]
    public void ScannerWarns()
    {
        var (r, _) = Selection("MZ99-T");
        Assert.Contains(r.Warnings, w => w.Contains("f_GtoT.nsh") && w.Contains("/X"));
    }

    [Fact]
    public void AutoStickLeavesBypassScriptOff()
    {
        var (_, sel) = Selection("MZ99-T");
        var plan = StickPlanner.Plan(new[] { sel }, StickMode.Auto);
        Assert.Empty(plan.Blockers);
        Assert.DoesNotContain(plan.Copies, c => c.Dest.ToLowerInvariant().EndsWith("f_gtot.nsh"));
        Assert.Contains(plan.Copies, c => c.Dest.EndsWith("/f.nsh"));
    }

    [Fact]
    public void MenuStickKeepsItWithANote()
    {
        var (_, sel) = Selection("MZ99-T");
        var plan = StickPlanner.Plan(new[] { sel }, StickMode.Menu);
        Assert.Empty(plan.Blockers);
        Assert.Contains(plan.Copies, c => c.Dest.EndsWith("/f_GtoT.nsh"));
        var menu = plan.Generated.First(g => g.Dest.EndsWith("/MENU.TXT")).Text;
        Assert.StartsWith("NOTE=f_GtoT.nsh skip the board check (/X).", menu);
        Assert.DoesNotContain(menu.Split('\n'), l => l.StartsWith("ACT=") && l.ToLowerInvariant().Contains("f_gtot"));
    }

    [Fact]
    public void FlashEntryThatForcesXIsBlocked()
    {
        var (_, sel) = Selection("X99T-F");
        Assert.Contains(StickPlanner.Plan(new[] { sel }, StickMode.Menu).Blockers,
            b => b.Contains("flash.bat", StringComparison.OrdinalIgnoreCase));
        Assert.NotEmpty(StickPlanner.Plan(new[] { sel }, StickMode.Auto).Blockers);
    }
}

public class DiskIdentityTests
{
    static readonly DiskInfo Picked = new()
    {
        Identifier = "PhysicalDrive3", MediaName = "SanDisk 3.2Gen1", Size = 61_524_148_224, BusProtocol = "USB",
        Volumes = new[] { @"E:\" }, UniqueId = "USBSTOR\\DISK&VEN_SANDISK&PROD_3.2GEN1\\0401", VolumeLabels = new[] { "DEBIAN 13_5" },
        UsedBytes = 4_220_000_000,
    };

    [Fact]
    public void SameStickAfterDismount() =>
        Assert.True((Picked with { Volumes = Array.Empty<string>(), VolumeLabels = Array.Empty<string>(), UsedBytes = null }).IsSameDevice(Picked));

    [Fact]
    public void SwappedStickIsCaught()
    {
        Assert.False((Picked with { Size = 32_000_000_000 }).IsSameDevice(Picked));
        Assert.False((Picked with { MediaName = "Kingston DataTraveler" }).IsSameDevice(Picked));
        Assert.False((Picked with { UniqueId = "USBSTOR\\OTHER" }).IsSameDevice(Picked));
        Assert.Throws<StickError>(() => StickWriter.RequireSameDevice(Picked with { UniqueId = "x" }, Picked));
    }

    [Fact]
    public void ConfirmTextNamesTheContents()
    {
        Assert.StartsWith("Holds “DEBIAN 13_5” (", Picked.ContentsText);
        Assert.Equal("No volumes found on it.", (Picked with { Volumes = Array.Empty<string>(), VolumeLabels = Array.Empty<string>(), UsedBytes = null }).ContentsText);
    }
}
