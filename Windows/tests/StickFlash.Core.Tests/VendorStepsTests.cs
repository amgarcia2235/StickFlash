using StickFlash.Core;
using Xunit;

namespace StickFlash.Core.Tests;

// Ported from Tests/StickFlashCoreTests/VendorStepsTests.swift.
public class VendorStepsTests
{
    readonly List<string> _usual = BoardCatalog.DefaultPostFlash(Vendor.Supermicro);

    static string Package(params (string Name, string Text)[] files)
    {
        var dir = Path.Combine(Path.GetTempPath(), "steps-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        foreach (var (name, text) in files) File.WriteAllText(Path.Combine(dir, name), text);
        return dir;
    }

    [Fact]
    public void NothingSpecial()
    {
        var s = VendorSteps.Read(Package(("readme.txt", "Do not interrupt the process.")), _usual);
        Assert.Empty(s.Before);
        Assert.Equal(_usual, s.After);
    }

    [Fact]
    public void JumpersAndBmcVersion()
    {
        var s = VendorSteps.Read(Package(("Readme for AMI BIOS 3.0ME.txt",
            "You must update the IPMI firmware to version 2.0 or above first, Before upgrading this BIOS.\r\npower down the system, and set the JPME1 and/or JPME2\r\n(if applicable) jumpers on the motherboard to pin 2-3\r\nlocation. unplug the AC, clear the CMOS, and then plug in the AC")), _usual);
        Assert.Equal(2, s.Before.Count);
        Assert.Contains("2.0 or newer", s.Before[0]);
        Assert.Contains("JPME1", s.Before[1]);
        Assert.Equal(_usual.Count, s.After.Count);
        Assert.Contains("clear the CMOS", s.After[0]);
        Assert.Contains("back on pins 1-2", s.After[0]);
    }

    /// <summary>Cutting the power is the usual first step, and the one thing that must not happen while the BMC flashes.</summary>
    [Fact]
    public void BmcFlashIsLeftAlone()
    {
        var s = VendorSteps.Read(Package(("saa_activate_RHI.nsh", ""), ("readme.txt", "")), _usual);
        Assert.DoesNotContain(s.After, x => x.StartsWith("AC power-cycle"));
        Assert.Contains("Don't touch the power", s.After[0]);
        Assert.Contains("saa_deactivate_RHI.nsh", s.After[1]);
    }

    [Fact]
    public void GigabyteScriptIsForOneCpu() =>
        Assert.Contains("EPYC 9005", Assert.Single(VendorSteps.Read(Package(("f.nsh", ""), ("f_GtoT.nsh", "")), _usual).Before));

    [Fact]
    public void WhichScriptForWhichBios()
    {
        var dir = Package(("ReadMeFirst.txt", "- AMI_1.BAT      Batch file to update BIOS from R1.1a or lower\r\n- AMI_2.BAT   Batch file to update BIOS from R2.00 or higher\r\n"));
        Assert.Equal("from R1.1a or lower", VendorSteps.ScriptUse("ami_1.bat", dir));
        Assert.Equal("from R2.00 or higher", VendorSteps.ScriptUse("AMI_2.BAT", dir));
        Assert.Null(VendorSteps.ScriptUse("FLASH.BAT", dir));
    }

    [Fact]
    public void WrongBmcChipIsCalledOut()
    {
        var readme = ("X11SSL-F_Software_Package_Readme.txt", "BMC Firmware - BMC_X11AST2400-3101MS_20251128_1.79_STDsp.zip");
        var dir = Package(("BMC_X11AST2500-4101MS.bin", ""), readme);
        Assert.StartsWith("Don't use this BMC file", LibraryScanner.WrongBmcChip(Path.Combine(dir, "BMC_X11AST2500-4101MS.bin"), dir));
        Assert.Null(LibraryScanner.WrongBmcChip(Path.Combine(dir, "BMC_X11AST2400-3101MS.bin"), dir));
    }

    [Fact]
    public void EveryStartupScriptCanOpenTheMenu()
    {
        var plan = StickPlanner.Plan(new[] { new Fixture().Selection("TRX40D8-2N2T") }, StickMode.Auto);
        Assert.Contains(plan.Generated, g => g.Dest == "MENU.NSH" && g.Text.Contains("FWMENU.EFI"));
        Assert.Contains("Type \\MENU.NSH", plan.Generated.Single(g => g.Dest == "STARTUP.NSH").Text);
    }

    [Fact]
    public void WrapKeepsWords()
    {
        var text = string.Join(" ", Enumerable.Repeat("jumper pins", 20));
        var lines = StickPlanner.Wrap(text);
        Assert.All(lines, l => Assert.True(l.Length <= 72));
        Assert.Equal(text, string.Join(" ", lines));
    }
}
