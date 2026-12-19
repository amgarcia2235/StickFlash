namespace StickFlash.Core;

/// <summary>
/// Auto-flash: replaces the template's boot script for the board's boot mode
/// (AUTOEXEC.BAT for legacy, STARTUP.NSH for UEFI) with: show → one key → backup once → flash → RESULT.TXT.
///
/// Board safety: AMI AFU refuses a BIOS built for another board unless forced with /X, which StickFlash
/// never passes. UEFI sticks also print the board the server reports (smbiosview -t 2) before the keypress.
/// DONE.TXT stops a second flash if the server reboots with the stick still in.
/// </summary>
public static partial class StickPlanner
{
    internal sealed record AutoCommands(List<string> Backup, List<string> Flash, bool TrustsExitCode);

    internal static (AutoCommands? Commands, string? Problem) GetAutoCommands(StickSelection sel, Placement placed, string backupFile)
    {
        var e = sel.Entry;
        var img = placed.Image.Replace('/', '\\');
        var names = PackageNames(placed.Package);
        var hasSMC = names.Any(n => n.ToUpperInvariant() == "AFUDOSU.SMC");
        var uefiBackup = new List<string> { $"{AfuEFI} {backupFile} /O" };

        switch (e.Recipe)
        {
            case Recipe.SupermicroAfudos:
            {
                var bats = VendorBats(names);
                if (bats.Count > 1)
                    return (null, $"{sel.Catalog.Board} ships {bats.Count} vendor scripts and the right one depends on the BIOS it has now. Use a menu or single-board stick.");
                var backup = DosBackup(hasSMC, backupFile);
                if (bats.FirstOrDefault() is { } bat)
                    return (new AutoCommands(backup, new() { $"CALL {bat.ToUpperInvariant()} {img}" }, false), null);
                return (new AutoCommands(backup, new() { $"\\TOOLS\\AFUDOS.EXE {img} /P /B /N /K" }, true), null);
            }
            case Recipe.SupermicroUefi:
                if (NeedsBmcLogin(placed.Package))
                    return (null, $"{sel.Catalog.Board}'s flash script needs the BMC username and password, so it can't auto-flash. Use a menu or single-board stick.");
                return (new AutoCommands(uefiBackup, new() { $"flash.nsh {img}" }, false), null);
            case Recipe.AsrockrackAfuefi:
            case Recipe.AsrockrackInstant:
            case Recipe.AsrockInstant:
                return (new AutoCommands(uefiBackup, new() { $"{AfuEFI} {img} /P /B /N /K" }, true), null);
            case Recipe.GigabyteUefi:
                if (NeedsGigabyteTool(placed.Package, e.Script ?? "f.nsh"))
                    return (null, $"{sel.Catalog.Board} can't auto-flash: {GigabyteToolText(e.Script ?? "f.nsh")}");
                return (new AutoCommands(uefiBackup, new() { e.Script ?? "f.nsh" }, false), null);
            case Recipe.MsiAfuefi:
                return (new AutoCommands(uefiBackup, new() { $"{AfuEFI} {img} /P /B /N /K /L" }, true), null);
            default:
                return (null, $"{sel.Catalog.Board} has no flash recipe, so it can't auto-flash.");
        }
    }

    internal static void AddAutoFlash(StickSelection sel, Placement placed, StickPlan plan)
    {
        var c = sel.Catalog;
        var e = sel.Entry;
        var boardName = StickNames.BoardFolder(c.Vendor, c.Board, BootMode.Legacy);
        var backupName = $"\\BACKUP\\{boardName}";
        var (cmds, problem) = GetAutoCommands(sel, placed, "%BK%");
        if (cmds == null) { plan.Blockers.Add(problem ?? "Can't auto-flash this board."); return; }
        if (BypassScript(cmds.Flash, LibraryScanner.BoardCheckBypassScripts(placed.Package)) is { } hit)
        {
            plan.Blockers.Add($"{c.Board}: auto-flash would run {hit}, which calls AFU with /X and skips the board check.");
            return;
        }

        var title = $"{c.Vendor.Raw()} {c.DisplayName}  BIOS {e.Version}" + DateSuffix(e);
        var dirDOS = "\\" + placed.Dir.Replace('/', '\\');
        var vendor = StepsFor(sel);
        var steps = ScreenList(vendor.After, i => $"{i + 1}.");
        var before = new List<string>();
        if (vendor.Before.Count > 0) { before.Add(" BEFORE YOU START:"); before.AddRange(ScreenList(vendor.Before, _ => "-")); }
        // Supermicro's scripts restart once, and carry on from a start-up file of their own, if the flash layout changes.
        if (PackageNames(placed.Package).Where(n => LibraryScanner.ScriptNames.Contains(n.ToLowerInvariant()))
            .Any(n => (LibraryScanner.ScriptText(Fs.Join(placed.Package, n)) ?? "").ToLowerInvariant().Contains("-mauto")))
            before.InsertRange(0, new[] { " If the server restarts by itself, leave the stick in and boot it again:", " the flash carries on." });
        // Every run saves its own backup, so a second server never goes without one.
        var backups = Enumerable.Range(2, 8).Select(n => $"RO{n}").ToList();
        var resultLine = cmds.TrustsExitCode ? "FLASH OK" : "VENDOR SCRIPT FINISHED - read its messages on screen";

        if (placed.Boot == BootMode.Legacy)
        {
            var s = new List<string>
            {
                "@ECHO OFF",
                "SET PATH=.;\\;\\LOCALE;\\TOOLS",
                "IF EXIST \\DONE.TXT GOTO DONE",
                "IF NOT EXIST \\RESULT.TXT GOTO FIRST",
                "CLS",
                "ECHO  This stick has been run before:",
                "ECHO.",
                "TYPE \\RESULT.TXT",
                "ECHO.",
                "ECHO  If that flash finished, switch off and take the stick out now. Then:",
            };
            s.AddRange(steps.Select(x => $"ECHO {x}"));
            s.AddRange(new[]
            {
                "ECHO.",
                "ECHO  Only go on to flash the server this stick is in now.",
                "PAUSE",
                ":FIRST",
                "CLS",
                "ECHO ================ StickFlash AUTO-FLASH ================",
                $"ECHO  This stick flashes: {title}",
                "ECHO.",
                "ECHO  Check the board model (silkscreen or BMC) matches.",
                "ECHO  The flash tool also refuses a BIOS made for another board.",
                "ECHO  Do NOT power off once flashing starts.",
            });
            s.AddRange(before.Select(x => $"ECHO {x}"));
            s.AddRange(new[]
            {
                "ECHO.",
                "ECHO  Full wipe: the saved BIOS settings are erased. Note any you need first.",
                "ECHO  Press any key to back up and flash. Ctrl+C or power off cancels.",
                "PAUSE",
                $"CD {dirDOS}",
                $"ECHO STARTED {title} >> \\RESULT.TXT",
                $"SET BK={backupName}.ROM",
            });
            s.AddRange(backups.Select(x => $"IF EXIST %BK% SET BK={backupName}.{x}"));
            s.Add("IF EXIST %BK% GOTO BKFULL");
            s.Add("ECHO Backing up the current BIOS to %BK% ...");
            s.AddRange(cmds.Backup);
            s.AddRange(new[]
            {
                "IF NOT EXIST %BK% GOTO BKFAIL",
                "ECHO BACKUP OK %BK% >> \\RESULT.TXT",
                "ECHO FLASH STARTED >> \\RESULT.TXT",
                "ECHO Flashing ... do not power off.",
            });
            s.AddRange(cmds.Flash);
            if (cmds.TrustsExitCode) s.Add("IF ERRORLEVEL 1 GOTO FAIL");
            s.AddRange(new[]
            {
                $"ECHO {resultLine} >> \\RESULT.TXT",
                $"ECHO {title} > \\DONE.TXT",
            });
            if (!cmds.TrustsExitCode) s.AddRange(new[] { "ECHO.", "ECHO  Read the messages above. A key shows what to do next.", "PAUSE" });
            s.AddRange(new[]
            {
                ":DONE",
                "ECHO.",
                "ECHO ================ StickFlash: FINISHED ================",
                "TYPE \\RESULT.TXT",
                "ECHO.",
                "ECHO  If the messages above show an error, do NOT reboot: type \\MENU.BAT for the",
                "ECHO  menu and flash again. (Delete \\DONE.TXT to run auto-flash again.)",
                "ECHO  Otherwise remove the stick, then:",
            });
            s.AddRange(steps.Select(x => $"ECHO {x}"));
            s.AddRange(new[]
            {
                "GOTO END",
                ":BKFAIL",
                "ECHO BACKUP FAILED - nothing was flashed >> \\RESULT.TXT",
                "ECHO  BACKUP FAILED. Nothing was flashed. Check the stick is writable.",
                "GOTO END",
                ":BKFULL",
                "ECHO  The stick already holds 9 backups. Move them off it, then run this again.",
                "ECHO  Nothing was flashed.",
                "GOTO END",
                ":FAIL",
                "ECHO FLASH FAILED >> \\RESULT.TXT",
                "ECHO  FLASH FAILED. Do NOT reboot. Type \\MENU.BAT for the menu and flash again.",
                ":END",
            });
            plan.Generated.Add(new GeneratedFile("AUTOEXEC.BAT", string.Join("\n", s.Where(x => x.Length > 0))));
        }
        else
        {
            var marker = $"{dirDOS}\\MENU.TXT";
            var s = new List<string>
            {
                "@echo -off",
                "for %a run (0 63)",
                $"  if exist fs%a:{marker} then",
                "    fs%a:",
                "    goto GO",
                "  endif",
                "endfor",
                "echo \"StickFlash: stick not found.\"",
                "goto END",
                ":GO",
                "if exist \\DONE.TXT then",
                "  goto DONE",
                "endif",
                "if exist \\RESULT.TXT then",
                "  cls",
                "  echo \" This stick has been run before:\"",
                "  type \\RESULT.TXT",
                "  echo \" If that flash finished, switch off and take the stick out now. Then:\"",
            };
            s.AddRange(steps.Select(x => $"  echo \"{x}\""));
            s.AddRange(new[]
            {
                "  echo \" Only go on to flash the server this stick is in now.\"",
                "  pause",
                "endif",
                "cls",
                "smbiosview -t 2",
                // After smbiosview: its report is longer than the screen and would push this off the top.
                "echo \"================ StickFlash AUTO-FLASH ================\"",
                $"echo \" This stick flashes: {title}\"",
                "echo \" ProductName above is this server. If it's another board, press q.\"",
                "echo \" The flash tool also refuses a BIOS made for another board.\"",
                "echo \" Do NOT power off once flashing starts.\"",
            });
            s.AddRange(before.Select(x => $"echo \"{x}\""));
            s.AddRange(new[]
            {
                "echo \" Full wipe: the saved BIOS settings are erased. Note any you need first.\"",
                "echo \" Press q to cancel, any other key to back up and flash.\"",
                "pause",
                $"cd {dirDOS}",
                $"echo \"STARTED {title}\" >>a \\RESULT.TXT",
                $"set -v BK {backupName}.ROM",
            });
            s.AddRange(backups.SelectMany(x => new[] { "if exist %BK% then", $"  set -v BK {backupName}.{x}", "endif" }));
            s.AddRange(new[] { "if exist %BK% then", "  goto BKFULL", "endif", "echo \"Backing up the current BIOS to %BK% ...\"" });
            s.AddRange(cmds.Backup);
            s.AddRange(new[]
            {
                "if not exist %BK% then",
                "  goto BKFAIL",
                "endif",
                "echo \"BACKUP OK %BK%\" >>a \\RESULT.TXT",
                "echo \"FLASH STARTED\" >>a \\RESULT.TXT",
                "echo \"Flashing ... do not power off.\"",
            });
            s.AddRange(cmds.Flash);
            if (cmds.TrustsExitCode)
                s.AddRange(new[] { "if not %lasterror% == 0x0 then", "  if not %lasterror% == 0 then", "    goto FAIL", "  endif", "endif" });
            s.AddRange(new[]
            {
                $"echo \"{resultLine}\" >>a \\RESULT.TXT",
                $"echo \"{title}\" >a \\DONE.TXT",
            });
            if (!cmds.TrustsExitCode) s.AddRange(new[] { "echo \" Read the messages above. A key shows what to do next.\"", "pause" });
            s.AddRange(new[]
            {
                ":DONE",
                "echo \"================ StickFlash: FINISHED ================\"",
                "type \\RESULT.TXT",
                "echo \" If the messages above show an error, do NOT reboot: type \\MENU.NSH for the\"",
                "echo \" menu and flash again. (Delete \\DONE.TXT to run auto-flash again.)\"",
                "echo \" Otherwise remove the stick, then:\"",
            });
            s.AddRange(steps.Select(x => $"echo \"{x}\""));
            s.AddRange(new[]
            {
                "goto END",
                ":BKFAIL",
                "echo \"BACKUP FAILED - nothing was flashed\" >>a \\RESULT.TXT",
                "echo \" BACKUP FAILED. Nothing was flashed.\"",
                "goto END",
                ":BKFULL",
                "echo \" The stick already holds 9 backups. Move them off it, then run this again.\"",
                "echo \" Nothing was flashed.\"",
                "goto END",
                ":FAIL",
                "echo \"FLASH FAILED (%lasterror%)\" >>a \\RESULT.TXT",
                "echo \" FLASH FAILED. Do NOT reboot. Type \\MENU.NSH for the menu and flash again.\"",
                ":END",
            });
            // The menu stays reachable under another name.
            plan.Generated.Add(new GeneratedFile("MENU.NSH", MenuStartup));
            plan.Generated.Add(new GeneratedFile("STARTUP.NSH", string.Join("\n", s)));
        }

        if (!cmds.TrustsExitCode)
            plan.Warnings.Add($"{c.Board}: the vendor script doesn't report success reliably; RESULT.TXT says \"finished\" and the tech reads the screen.");

        var readme = new List<string>
        {
            "StickFlash AUTO-FLASH stick",
            title,
            "",
            BeforeText(vendor) + "1. Plug this stick into a rear USB port and power on.",
            $"2. Press {c.BootKey} for the boot menu and pick the stick: {(placed.Boot == BootMode.Legacy ? "the entry WITHOUT \"UEFI\" (legacy boot)" : "the \"UEFI:\" entry (Secure Boot off)")}.",
            $"3. {(placed.Boot == BootMode.Legacy ? $"Check that the label on the motherboard says {c.DisplayName}" : "Check the board shown on screen")}, then press a key. It backs up to {backupName}.ROM, then flashes.",
            "4. When it says FINISHED, remove the stick. RESULT.TXT on the stick records what happened.",
            string.Join("\n", vendor.After.Select((x, i) => $"{i + 5}. {x}")),
            "",
            "The stick only flashes once: DONE.TXT blocks a second run. Delete it to run again.",
            "Every run saves its own backup (.ROM, then .RO2 to .RO9). Copy them off the stick to keep them.",
            $"For the normal menu, cancel the flash and type {(placed.Boot == BootMode.Legacy ? "\\MENU.BAT" : "\\MENU.NSH")}.",
        };
        plan.Generated.Add(new GeneratedFile("README.TXT", string.Join("\n", readme)));
    }
}
