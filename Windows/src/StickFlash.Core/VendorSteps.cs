using System.Text.RegularExpressions;

namespace StickFlash.Core;

/// <summary>
/// What the maker asks for around the flash itself, read from the files in its own package: jumpers, a minimum BMC
/// version, which CPU a script is for. The menu, auto-flash and the app all show these.
/// </summary>
/// <param name="Before">To do before the flash starts.</param>
/// <param name="After">To do after it, in place of the board's plain list.</param>
public sealed record VendorSteps(List<string> Before, List<string> After)
{
    const string PowerCycle = "AC power-cycle";
    static bool IsPowerCycle(string step) => step.StartsWith(PowerCycle, StringComparison.Ordinal);

    public static VendorSteps Read(string package, IEnumerable<string> postFlash)
    {
        var names = new HashSet<string>(StickPlanner.PackageNames(package).Select(n => n.ToLowerInvariant()));
        var readme = string.Join(" ", StickPlanner.PackageNames(package).Where(n => n.ToLowerInvariant().EndsWith(".txt", StringComparison.Ordinal))
            .OrderBy(n => n.ToLowerInvariant(), StringComparer.Ordinal)
            .Select(n => LibraryScanner.ScriptText(Fs.Join(package, n)) ?? "")).ToLowerInvariant();
        readme = Regex.Replace(readme, @"\s+", " ");
        var s = new VendorSteps(new(), postFlash.ToList());

        // Supermicro H13: the BMC does the flash after the script has ended, with the screen dark.
        if (names.Contains("saa_activate_rhi.nsh"))
        {
            s.After.RemoveAll(IsPowerCycle);
            s.After.InsertRange(0, new[]
            {
                "The server restarts and the BMC flashes for 3 to 5 minutes with a dark screen. Don't touch the power until the BIOS logo shows",
                "Boot this again and run saa_deactivate_RHI.nsh from the same folder",
            });
            return s;
        }
        if (Regex.Match(readme, @"update the ipmi firmware to version ([\d.]+) or above first") is { Success: true } m)
            s.Before.Add($"Check the BMC (IPMI) firmware is {m.Groups[1].Value} or newer. If it's older, update it before the BIOS.");
        var jumpers = readme.Contains("jpme1") && readme.Contains("pin 2-3");
        if (jumpers) s.Before.Add("With the power off, move jumper JPME1 (and JPME2, if there is one) to pins 2-3.");
        if (names.Contains("f.nsh") && names.Contains("f_gtot.nsh"))
            s.Before.Add("Check the CPU is an AMD EPYC 9005. This flash is not for an EPYC 9004: Gigabyte has another script for those (f_GtoT.nsh).");
        var clearCmos = readme.Contains("clear the cmos");
        if (jumpers || clearCmos)
        {
            var step = "Pull both power cords, wait 30 seconds" + (clearCmos ? ", clear the CMOS" : "")
                + (jumpers ? ", put the JPME jumpers back on pins 1-2" : "") + ", then plug back in";
            var i = s.After.FindIndex(IsPowerCycle);
            if (i >= 0) s.After[i] = step; else s.After.Insert(0, step);
        }
        return s;
    }

    /// <summary>"AMI_1.BAT - Batch file to update BIOS from R1.1a or lower" → "from R1.1a or lower".</summary>
    internal static string? ScriptUse(string script, string package)
    {
        var text = LibraryScanner.ScriptText(Fs.Join(package, "ReadMeFirst.txt")) ?? "";
        var m = Regex.Match(text, Regex.Escape(script) + @"\s+Batch file to update BIOS (from [^\r\n]+)", RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value.Trim() : null;
    }
}

public static partial class StickPlanner
{
    /// <summary>The stick template's STARTUP.NSH, but looking past fs9: a server can have an EFI partition on every drive.</summary>
    internal static readonly string MenuStartup = string.Join("\n",
        "@echo -off",
        "for %a run (0 63)",
        @"  if exist fs%a:\EFI\FWMENU\FWMENU.EFI then",
        "    fs%a:",
        "    goto GO",
        "  endif",
        "endfor",
        "echo \"FWMENU.EFI not found on any drive.\"",
        "goto END",
        ":GO",
        @"if exist \FWRUN.NSH then",
        @"  rm -q \FWRUN.NSH",
        "endif",
        @"\EFI\FWMENU\FWMENU.EFI",
        @"if exist \FWRUN.NSH then",
        @"  \FWRUN.NSH",
        @"  rm -q \FWRUN.NSH",
        "  goto GO",
        "endif",
        ":END");

    internal static VendorSteps StepsFor(StickSelection sel) =>
        VendorSteps.Read(Fs.Join(sel.Folder, sel.Entry.Path), sel.Catalog.PostFlash);

    /// <summary>Lines for the menu's notes: what to do first, and any after-step that isn't in the usual list.</summary>
    internal static IEnumerable<string> VendorNotes(StickSelection sel)
    {
        var v = StepsFor(sel);
        return v.Before.Select(s => $"NOTE=First: {s}")
            .Concat(v.After.Where(s => !sel.Catalog.PostFlash.Contains(s)).Select(s => $"NOTE=After the flash: {s}."));
    }

    /// <summary>Splits text at spaces so it fits an 80-column screen without breaking words.</summary>
    internal static List<string> Wrap(string text, int width = 72)
    {
        var lines = new List<string>();
        foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            if (lines.Count > 0 && lines[^1].Length + 1 + word.Length <= width) lines[^1] += " " + word; else lines.Add(word);
        return lines;
    }

    /// <summary>The text of a numbered or dashed list for the screen, with wrapped lines indented under their item.</summary>
    internal static List<string> ScreenList(IEnumerable<string> items, Func<int, string> mark) =>
        items.SelectMany((item, i) => Wrap(item, 73).Select((line, n) => n == 0 ? $"  {mark(i)} {line}" : $"     {line}")).ToList();

    /// <summary>The "Before you start" part of a README, with the blank line after it.</summary>
    internal static string BeforeText(VendorSteps v) =>
        v.Before.Count == 0 ? "" : "Before you start:\n" + string.Concat(v.Before.Select(s => $"- {s}\n")) + "\n";
}
