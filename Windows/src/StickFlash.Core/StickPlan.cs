using System.Text;

namespace StickFlash.Core;

public enum StickMode { Menu, Single, Auto, Iso }

public static class StickModeText
{
    public static readonly StickMode[] All = { StickMode.Menu, StickMode.Single, StickMode.Auto, StickMode.Iso };

    public static string Raw(this StickMode m) => m switch
    {
        StickMode.Menu => "Menu",            // NY1-style menu stick, many boards
        StickMode.Single => "Single board",  // same bootable stick and tools, one board, image also at the root
        StickMode.Iso => "iKVM ISO",         // one board, as a file for the BMC's virtual CD drive
        _ => "Auto-flash",                   // one board; boots straight into backup + flash after one keypress
    };

    public static string Summary(this StickMode m) => m switch
    {
        StickMode.Menu => "Many boards on one stick. Pick the board at the server from the boot menu.",
        StickMode.Single => "One board with its tools and vendor scripts, plus the BIOS file at the root for Instant Flash.",
        StickMode.Iso => "One board, as an ISO to mount in the BMC's remote console. Read-only, so it saves no BIOS backup.",
        _ => "One board. Boots, shows what it will flash, waits for one key, backs up, flashes and writes RESULT.TXT.",
    };

    public static string BestFor(this StickMode m) => m switch
    {
        StickMode.Menu => "Best for a toolkit stick you carry around the data center.",
        StickMode.Single => "Best when you know the exact server and want both ways to flash.",
        StickMode.Iso => "Best for a server nobody is standing at. No USB stick needed.",
        _ => "Best for a hand-off: plug in, check the board, press a key.",
    };

    public static bool HoldsOneBoard(this StickMode m) => m != StickMode.Menu;

    /// <summary>Flashes what it was made for, without a menu.</summary>
    internal static bool StartsItself(this StickMode m) => m is StickMode.Auto or StickMode.Iso;
}

/// <summary>Where a board landed on the stick.</summary>
public sealed record Placement(string Dir, string Image, string Package, BootMode Boot);

/// <summary>One board+version the user picked.</summary>
public sealed record StickSelection(string Folder, BoardCatalog Catalog, BiosEntry Entry);

/// <param name="Source">A file on this PC, or (FromStick) a path on the stick relative to its root.</param>
/// <param name="Dest">Path on the stick, forward slashes, relative to the volume root.</param>
public sealed record CopyItem(string Source, string Dest, bool FromStick = false);

public sealed record GeneratedFile(string Dest, string Text)
{
    /// <summary>DOS and the UEFI shell both read CRLF fine; DOS tools need it.</summary>
    public byte[] Data => Encoding.UTF8.GetBytes(Text.Replace("\r\n", "\n").Replace("\n", "\r\n"));
}

public sealed class StickPlan
{
    public StickMode Mode { get; }
    public List<CopyItem> Copies { get; } = new();
    public List<GeneratedFile> Generated { get; } = new();
    public List<string> Warnings { get; } = new();
    /// <summary>Reasons the plan must not be written (a missing image, …).</summary>
    public List<string> Blockers { get; } = new();
    public List<string> Boards { get; } = new();

    public StickPlan(StickMode mode) { Mode = mode; }

    public long TotalBytes => Copies.Sum(c =>
    {
        if (c.FromStick) return 0L;
        try { return new FileInfo(c.Source).Length; } catch { return 0L; }
    });
}

/// <summary>Turns selections into the exact files that go on the stick. Pure: reads the library, writes nothing.</summary>
public static partial class StickPlanner
{
    static readonly HashSet<string> SkipExtensions = new() { "zip", "pdf", "gz", "tar" };
    internal const string AfuEFI = "\\TOOLS\\AFUEFI\\AfuEfix64.efi";

    static string DateSuffix(BiosEntry e) => e.Date is { } d ? $" ({d})" : "";

    public static StickPlan Plan(IReadOnlyList<StickSelection> selections, StickMode mode)
    {
        var plan = new StickPlan(mode);
        if (selections.Count == 0) plan.Blockers.Add("Pick at least one board.");
        if (mode.HoldsOneBoard() && selections.Count > 1) plan.Blockers.Add(mode == StickMode.Iso ? "An iKVM ISO holds one board." : $"A {mode.Raw().ToLowerInvariant()} stick holds one board.");

        foreach (var sel in selections)
        {
            var title = $"{sel.Catalog.Vendor.Raw()} {sel.Catalog.DisplayName} BIOS {sel.Entry.Version}";
            plan.Boards.Add(title);
            if (sel.Entry.ImageMissing(sel.Folder)) plan.Blockers.Add($"{title}: the BIOS image isn't in the folder.");
            if (sel.Entry.Status == ReleaseStatus.Beta) plan.Warnings.Add($"{title} is a BETA BIOS.");
            switch (mode)
            {
                case StickMode.Single:
                    AddMenuBoard(sel, plan);
                    AddRootImage(sel, plan);
                    break;
                case StickMode.Menu:
                    AddMenuBoard(sel, plan);
                    break;
                case StickMode.Auto:
                    if (AddMenuBoard(sel, plan) is { } placed) AddAutoFlash(sel, placed, plan);
                    break;
                case StickMode.Iso:
                    if (AddMenuBoard(sel, plan) is { } onDisc) AddIso(sel, onDisc, plan);
                    break;
            }
        }
        if (mode != StickMode.Iso && selections.Count > 0 && plan.Generated.All(g => g.Dest != "STARTUP.NSH"))
            plan.Generated.Add(new GeneratedFile("STARTUP.NSH", MenuStartup));
        return plan;
    }

    // MARK: Single board: the bootable menu stick plus the image at the root for Instant Flash

    static void AddRootImage(StickSelection sel, StickPlan plan)
    {
        var pkg = Fs.Join(sel.Folder, sel.Entry.Path);
        var image = Fs.Join(pkg, sel.Entry.Image);
        var name = Fs.LastComponent(sel.Entry.Image);
        plan.Copies.Add(new CopyItem(image, name));
        var c = sel.Catalog;
        var vendor = StepsFor(sel);
        var lines = new List<string>
        {
            "StickFlash single-board stick",
            $"{c.Vendor.Raw()} {c.DisplayName}  BIOS {sel.Entry.Version}{DateSuffix(sel.Entry)}",
            $"Flash tools and vendor scripts are on this stick. The BIOS file is also at the root: {name}",
            "",
            BeforeText(vendor) + "1. Plug this stick into a rear USB port and power on.",
            $"2. Press {c.BootKey} for the boot menu. Pick the stick: {(sel.Entry.Boot == BootMode.Legacy ? "the entry WITHOUT \"UEFI\" (legacy)" : "the \"UEFI:\" entry (Secure Boot off)")}.",
            "3. In the menu pick the board, the version, then Back up, then Flash. Do not power off while it runs.",
            $"   Other way on boards with Instant Flash: press F6 at POST (or {c.SetupKey} > Tool > Instant Flash) and pick {name}.",
            string.Join("\n", vendor.After.Select((s, i) => $"{i + 4}. {s}")),
        };
        plan.Generated.Add(new GeneratedFile("README.TXT", string.Join("\n", lines)));
    }

    // MARK: Menu (NY1 layout)

    internal static Placement? AddMenuBoard(StickSelection sel, StickPlan plan)
    {
        var e = sel.Entry;
        var c = sel.Catalog;
        // Instant-Flash boards go in the UEFI menu with AFUEFI, like NY1 did.
        var boot = e.Boot == BootMode.Legacy ? BootMode.Legacy : BootMode.Uefi;
        var top = boot == BootMode.Legacy ? "FW" : "UEFI";
        var boardDir = $"{top}/{StickNames.BoardFolder(c.Vendor, c.Board, boot)}";
        var dir = $"{boardDir}/{StickNames.VersionFolder(e.Version)}";
        if (plan.Copies.Any(x => x.Dest.StartsWith(dir + "/", StringComparison.Ordinal)))
        {
            plan.Blockers.Add($"Two picks map to {dir}; pick one version per board.");
            return null;
        }

        var pkg = Fs.Join(sel.Folder, e.Path);
        var image = e.Image;
        if (boot == BootMode.Legacy)
            image = StickNames.DosImageName(Fs.LastComponent(e.Image), c.Board, e.Version);

        // Copy the vendor package as-is (minus archives and PDFs); the image may get a DOS-safe name.
        // Scripts that run AFU with /X (no board check) stay off auto-flash sticks: nobody chooses there.
        var bypass = LibraryScanner.BoardCheckBypassScripts(pkg);
        var bypassLower = new HashSet<string>(bypass.Select(b => b.ToLowerInvariant()));
        var imageSource = Fs.Join(pkg, e.Image);
        foreach (var file in ListPackage(pkg))
        {
            var rel = Fs.Relative(file, pkg);
            if (plan.Mode.StartsItself() && bypassLower.Contains(rel.ToLowerInvariant())) continue;
            var dest = Fs.SamePath(file, imageSource) ? image : rel;
            plan.Copies.Add(new CopyItem(file, $"{dir}/{dest}"));
        }
        if (bypass.Count > 0)
            plan.Warnings.Add(plan.Mode.StartsItself()
                ? $"{c.Board}: left off {(plan.Mode == StickMode.Iso ? "the ISO" : "this stick")} because they run AFU with /X (no board check): {string.Join(", ", bypass)}."
                : $"{c.Board}: {string.Join(", ", bypass)} run AFU with /X (no board check). They're on the stick with the vendor package; the menu never runs them.");
        if (!File.Exists(imageSource)) plan.Blockers.Add($"{c.Board}: image {e.Image} is missing.");
        if (image != e.Image) plan.Warnings.Add($"{c.Board}: image renamed to {image} for DOS (8.3 names).");

        plan.Generated.Add(new GeneratedFile($"{boardDir}/LABEL.TXT", MenuLabel(c)));
        var vlabel = $"BIOS {e.Version}" + DateSuffix(e) + (e.Status == ReleaseStatus.Beta ? " (beta)" : "");
        plan.Generated.Add(new GeneratedFile($"{dir}/LABEL.TXT", vlabel));
        var menu = MenuText(sel, image, pkg, dir, plan);
        menu = string.Concat(VendorNotes(sel).Select(n => n + "\n")) + menu;
        foreach (var step in StepsFor(sel).Before) plan.Warnings.Add($"{c.Board}: before the flash: {step}");
        var menuCommands = menu.Split('\n').Where(l => l.StartsWith("ACT="))
            .Select(l => l.Split('|', 3)).Where(p => p.Length == 3).Select(p => p[2]).ToList();
        if (BypassScript(menuCommands, bypass) is { } hit)
            plan.Blockers.Add($"{c.Board}: the flash entry runs {hit}, which calls AFU with /X and skips the board check. Pick another script for this board (Edit Ctrl+E) or flash it by hand.");
        if (bypass.Count > 0 && !plan.Mode.StartsItself())
            menu = $"NOTE={string.Join(", ", bypass.Select(Fs.LastComponent))} skip the board check (/X). Only run one if the maker says to for this server.\n" + menu;
        plan.Generated.Add(new GeneratedFile($"{dir}/MENU.TXT", WithNotesEntry(menu)));
        return new Placement(dir, image, pkg, boot);
    }

    internal static List<string> PackageNames(string pkg)
    {
        try { return Directory.EnumerateFileSystemEntries(pkg).Select(p => Path.GetFileName(p)).OfType<string>().ToList(); }
        catch { return new List<string>(); }
    }

    /// <summary>The package's vendor .bat scripts, in the scanner's preference order.</summary>
    internal static List<string> VendorBats(List<string> names) =>
        LibraryScanner.ScriptNames.Where(s => s.EndsWith(".bat"))
            .Select(want => names.FirstOrDefault(n => n.ToLowerInvariant() == want))
            .OfType<string>().ToList();

    /// <summary>The board's line in the stick's menu. The menu looks for the server's board name one word at a time,
    /// so a name with spaces in it ("WRX90 WS EVO") is only recognized when it's joined up.</summary>
    public static string MenuLabel(BoardCatalog c) =>
        $"{c.Vendor.Raw()} {string.Join(" + ", c.Board.Split(" + ").Select(x => x.Replace(' ', '-')))}"
        + (c.Revision is { } r ? $" rev {r}" : "");

    /// <summary>
    /// DOS commands that save the server's current BIOS. Every AFUDOS takes the file first, then /O;
    /// "/O&lt;file&gt;" only opens its help screen and saves nothing.
    /// vendorTool uses the AFU in the Supermicro package (shipped renamed to .SMC).
    /// </summary>
    internal static List<string> DosBackup(bool vendorTool, string file) => vendorTool
        ? new() { "REN AFUDOSU.SMC AFUDOSU.EXE", $"AFUDOSU.EXE {file} /O", "REN AFUDOSU.EXE AFUDOSU.SMC" }
        : new() { $"\\TOOLS\\AFUDOS.EXE {file} /O" };

    /// <summary>
    /// The menu program shows NOTE lines only inside an info entry (ACT=9). Boards without one get
    /// "Read first" at the top, so the entry selected by default is also never a flash.
    /// </summary>
    internal static string WithNotesEntry(string menu)
    {
        var first = menu.IndexOf("ACT=", StringComparison.Ordinal);
        if (first < 0 || !menu.Contains("NOTE=") || menu.Contains("ACT=9|")) return menu;
        return menu.Insert(first, "ACT=9|Read first: notes for this board|\n");
    }

    /// <summary>MENU.TXT lines: NOTE=text, ACT=&lt;level&gt;|&lt;label&gt;|&lt;cmd^cmd&gt;. Levels: 0 safe, 1 flash, 2 wipe, 3 wipe+ME, 9 info.</summary>
    internal static string MenuText(StickSelection sel, string image, string pkg, string dir, StickPlan plan)
    {
        var e = sel.Entry;
        var lines = new List<string>();
        bool Has(string name) => File.Exists(Fs.Join(pkg, name));
        var dosImage = image.Replace('/', '\\');

        switch (e.Recipe)
        {
            case Recipe.SupermicroAfudos:
            {
                var names = PackageNames(pkg);
                var bats = VendorBats(names);
                var texts = bats.Select(b => (LibraryScanner.ScriptText(Fs.Join(pkg, b)) ?? "").ToLowerInvariant()).ToList();
                if (texts.Any(t => t.Contains("fdt -mauto")))
                    lines.Add("NOTE=If the script says the flash descriptor (FDT) is different, the server restarts once. Boot this stick again (Legacy) and it carries on by itself.");
                if (bats.Count > 1) lines.Add($"NOTE=This board has {bats.Count} flash scripts. Check the BIOS version it has NOW in setup, then pick the entry for that version.");
                foreach (var (bat, text) in bats.Zip(texts))
                    if (text.Contains("run ami2.bat"))
                        lines.Add($"NOTE=If {bat.ToUpperInvariant()} tells you to run AMI2.BAT: restart from this stick, press Q for DOS, then type CD \\{dir.Replace('/', '\\')} and AMI2.BAT");
                var hasSMC = names.Any(n => n.ToUpperInvariant() == "AFUDOSU.SMC");
                lines.Add("ACT=0|Back up current BIOS to \\BACKUP|" + string.Join("^", DosBackup(hasSMC, "{BACKUP}")));
                foreach (var bat in bats)
                {
                    var what = VendorSteps.ScriptUse(bat, pkg) is { } use ? $"Full wipe, {use}  ({bat.ToUpperInvariant()})"
                        : StepsFor(sel).Before.Count == 0 ? $"Flash BIOS, full wipe  ({bat.ToUpperInvariant()} {dosImage})"
                        : $"Full wipe, AFTER the steps in Read first  ({bat.ToUpperInvariant()})";
                    lines.Add($"ACT={WipeLevel(Fs.Join(pkg, bat))}|{what}|CALL {bat.ToUpperInvariant()} {dosImage}");
                }
                if (bats.Count == 0) lines.Add($"ACT=2|Flash BIOS, full wipe  (AFUDOS /P /B /N /K)|\\TOOLS\\AFUDOS.EXE {dosImage} /P /B /N /K");
                break;
            }
            case Recipe.SupermicroUefi:
                if (NeedsBmcLogin(pkg))
                {
                    lines.Add("NOTE=The backup may fail: Supermicro says the AFU tool doesn't work on this board.");
                    lines.Add("NOTE=The flash script needs the BMC login (an administrator), so start it by hand. Press Esc until you can press Q for the shell, then type:");
                    lines.Add($"NOTE=cd \\{dir.Replace('/', '\\')}");
                    lines.Add("NOTE=saa_activate_RHI.nsh");
                    lines.Add($"NOTE=flash.nsh <BMC user> <BMC password> {dosImage}");
                    lines.Add($"ACT=0|Back up current BIOS to \\BACKUP  (AFUEFI /O)|{AfuEFI} {{BACKUP}} /O");
                    plan.Warnings.Add($"{sel.Catalog.Board}: its flash script needs the BMC username and password, so you start it by hand at the server. The {(plan.Mode == StickMode.Iso ? "screen" : "menu")} shows what to type.");
                    break;
                }
                lines.Add("NOTE=Supermicro flash.nsh: compares the flash descriptor, flashes BIOS + ME.");
                lines.Add("NOTE=If the flash descriptor is different, the server restarts once. Boot this stick again (UEFI) and it carries on by itself.");
                lines.Add($"ACT=0|Back up current BIOS to \\BACKUP  (AFUEFI /O)|{AfuEFI} {{BACKUP}} /O");
                lines.Add($"ACT={WipeLevel(Fs.Join(pkg, "flash.nsh"))}|Flash BIOS + ME, full wipe  (Supermicro flash.nsh)|flash.nsh {dosImage}");
                break;
            case Recipe.AsrockrackInstant:
            case Recipe.AsrockrackAfuefi:
            case Recipe.AsrockInstant:
                lines.Add("NOTE=ASRock method: AfuEfix64 <rom> /P /B /N /K from the EFI shell. /K makes it a full wipe.");
                lines.Add("NOTE=Other way, no menu needed: press F6 at POST (Instant Flash) and pick the ROM on this stick.");
                lines.Add($"ACT=0|Back up current BIOS to \\BACKUP  (AFUEFI /O)|{AfuEFI} {{BACKUP}} /O");
                lines.Add($"ACT=2|Flash BIOS, full wipe  (AFUEFI /P /B /N /K)|{AfuEFI} {dosImage} /P /B /N /K");
                lines.Add("ACT=9|Other way: Instant Flash (F6 at POST)|");
                break;
            case Recipe.GigabyteUefi:
            {
                var script = e.Script ?? "f.nsh";
                const string tool = "SPI_UPD\\AfuEfix64.efi";
                var noTool = NeedsGigabyteTool(pkg, script);
                if (!Has("SPI_UPD/AfuEfix64.efi") && !noTool)
                {
                    plan.Warnings.Add($"{sel.Catalog.Board}: {script} needs {tool}; StickFlash copies the template's AMI AfuEfix64 there. Gigabyte's own AFU is preferred if you have it.");
                    plan.Copies.Add(new CopyItem("TOOLS/AFUEFI/AfuEfix64.efi", $"{dir}/SPI_UPD/AfuEfix64.efi", FromStick: true));
                }
                lines.Add(noTool ? $"NOTE=Can't flash from here: {script} needs Gigabyte's own AfuEfix64 tool."
                                 : $"NOTE=Gigabyte {script} runs the vendor flash. If it errors, use the BMC web UI instead.");
                if (noTool) lines.Add("NOTE=Update the BIOS from the BMC web UI instead (RBU/image.RBU).");
                lines.Add($"ACT=0|Back up current BIOS to \\BACKUP  (AFU /O)|{AfuEFI} {{BACKUP}} /O");
                if (noTool)
                {
                    plan.Warnings.Add($"{sel.Catalog.Board}: {GigabyteToolText(script)} The menu only offers the backup.");
                    break;
                }
                var cpu = Has("f_GtoT.nsh") && script.ToLowerInvariant() == "f.nsh" ? "Full wipe, EPYC 9005 only" : "Flash BIOS, full wipe";
                lines.Add($"ACT=2|{cpu}  (Gigabyte {script})|{script}");
                break;
            }
            case Recipe.MsiAfuefi:
                lines.Add("NOTE=MSI ships no flash script, so this menu uses AMI's tool with StickFlash's own options. MSI's own way is the BMC web UI.");
                if (e.Notes is { } notes) lines.Add($"NOTE={notes}");
                lines.Add($"ACT=0|Back up current BIOS to \\BACKUP  (AFUEFI /O)|{AfuEFI} {{BACKUP}} /O");
                lines.Add($"ACT=2|Flash BIOS, full wipe  (AFUEFI /P /B /N /K /L)|{AfuEFI} {dosImage} /P /B /N /K /L");
                break;
            default:
                lines.Add("NOTE=No flash recipe set for this board in StickFlash.");
                lines.Add("ACT=9|Flash by hand: see the vendor readme in this folder|");
                plan.Warnings.Add($"{sel.Catalog.Board}: no recipe, the menu only shows an info entry.");
                break;
        }
        return string.Join("\n", lines) + "\n";
    }

    /// <summary>The menu's warning for a vendor script: 3 when it also rewrites the Intel ME, otherwise 2, a full wipe.</summary>
    internal static int WipeLevel(string script) =>
        System.Text.RegularExpressions.Regex.IsMatch((LibraryScanner.ScriptText(script) ?? "").ToUpperInvariant(), @"AFU\S*\s.*\s/MER?\b") ? 3 : 2;

    /// <summary>Supermicro's newer script hands the BIOS to the BMC and wants its login. StickFlash never puts a password on a stick.</summary>
    internal static bool NeedsBmcLogin(string package) =>
        (LibraryScanner.ScriptText(Fs.Join(package, "flash.nsh")) ?? "").ToLowerInvariant().Contains("<bmc username>");

    /// <summary>Gigabyte's /FAB option only exists in its own AfuEfix64; AMI's just prints its help screen.
    /// True when the script needs it and the package doesn't have it.</summary>
    internal static bool NeedsGigabyteTool(string package, string script) =>
        !File.Exists(Fs.Join(package, "SPI_UPD/AfuEfix64.efi"))
        && (LibraryScanner.ScriptText(Fs.Join(package, script)) ?? "").ToUpperInvariant().Contains(" /FAB");

    internal static string GigabyteToolText(string script) =>
        $"{script} needs Gigabyte's own AfuEfix64.efi, and the download doesn't include it. Update the BIOS from the BMC web UI (RBU/image.RBU), or put Gigabyte's tool in SPI_UPD.";

    /// <summary>The first bypass script that any of the commands runs, matched by file name as a whole token.</summary>
    internal static string? BypassScript(IEnumerable<string> commands, IReadOnlyCollection<string> bypass)
    {
        var names = new HashSet<string>(bypass.Select(b => Fs.LastComponent(b).ToLowerInvariant()));
        if (names.Count == 0) return null;
        foreach (var command in commands)
            foreach (var t in command.ToLowerInvariant().Split(new[] { ' ', '\t', '^', '\\', '/', '"' }, StringSplitOptions.RemoveEmptyEntries))
                if (names.Contains(t)) return t;
        return null;
    }

    internal static List<string> ListPackage(string pkg)
    {
        var output = new List<string>();
        void Walk(DirectoryInfo dir)
        {
            IEnumerable<FileSystemInfo> entries;
            try { entries = dir.EnumerateFileSystemInfos().ToList(); } catch { return; }
            foreach (var e in entries)
            {
                if (Fs.IsHidden(e)) continue;
                var lower = e.Name.ToLowerInvariant();
                if (e is DirectoryInfo d)
                {
                    if (!LibraryScanner.SkipNames.Contains(lower) && !LibraryScanner.IsSkippedFolder(e.Name)) Walk(d);
                    continue;
                }
                if (LibraryScanner.SkipNames.Contains(lower) || SkipExtensions.Contains(Fs.Extension(e.Name).ToLowerInvariant())
                    || lower == BoardCatalog.FileName) continue;
                output.Add(Fs.Normalize(e.FullName));
            }
        }
        if (Directory.Exists(pkg)) Walk(new DirectoryInfo(pkg));
        return output.OrderBy(Fs.SortKey, StringComparer.Ordinal).ToList();
    }
}
