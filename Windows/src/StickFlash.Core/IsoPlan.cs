using System.Text.RegularExpressions;

namespace StickFlash.Core;

/// <summary>The iKVM ISO: one board, mounted as virtual media in the BMC's remote console (Mac: ISOPlan). The disc is read-only,
/// so it saves no backup, and anything in a vendor script that writes to the disc is taken out first.
/// The stick's menu program can't run here either (it writes FWRUN.BAT), so the disc starts by itself.</summary>
public static partial class StickPlanner
{
    static void AddIso(StickSelection sel, Placement placed, StickPlan plan)
    {
        var c = sel.Catalog;
        var e = sel.Entry;
        // The menu isn't on the disc.
        plan.Generated.RemoveAll(g => Fs.LastComponent(g.Dest) is "LABEL.TXT" or "MENU.TXT");
        var login = e.Recipe == Recipe.SupermicroUefi && NeedsBmcLogin(placed.Package);
        var flash = new List<string>();
        var trustsExitCode = false;
        if (!login)
        {
            var (cmds, problem) = GetAutoCommands(sel, placed, "");
            if (cmds == null)
            {
                plan.Blockers.Add((problem ?? $"{c.Board} can't go on an ISO.").Replace("can't auto-flash", "can't go on an ISO"));
                return;
            }
            if (BypassScript(cmds.Flash, LibraryScanner.BoardCheckBypassScripts(placed.Package)) is { } hit)
            {
                plan.Blockers.Add($"{c.Board}: the ISO would run {hit}, which calls AFU with /X and skips the board check.");
                return;
            }
            (flash, trustsExitCode) = (cmds.Flash, cmds.TrustsExitCode);
        }

        // Scripts that rename their tools get them already renamed.
        var changed = new List<string>();
        foreach (var item in plan.Copies.Where(x => Fs.Extension(x.Dest).ToLowerInvariant() is "bat" or "nsh").ToList())
        {
            if (LibraryScanner.ScriptText(item.Source) is not { } text) continue;
            var (fixedText, renames, stillWrites) = ReadOnlyScript(text);
            var name = Fs.LastComponent(item.Dest);
            if (stillWrites && flash.Any(f => f.Contains(name, StringComparison.OrdinalIgnoreCase)))
                plan.Blockers.Add($"{c.Board}: {name} writes files while it runs, so it can't run from an ISO. Use a USB stick.");
            if (fixedText == text) continue;
            changed.Add(name);
            plan.Copies.RemoveAll(x => x.Dest == item.Dest);
            plan.Generated.Add(new GeneratedFile(item.Dest, fixedText));
            var folder = item.Dest[..item.Dest.LastIndexOf('/')];
            foreach (var (from, to) in renames)
            {
                var i = plan.Copies.FindIndex(x => x.Dest.Equals($"{folder}/{from}", StringComparison.OrdinalIgnoreCase));
                if (i >= 0) plan.Copies[i] = plan.Copies[i] with { Dest = $"{folder}/{to}" };
            }
        }

        var title = $"{c.Vendor.Raw()} {c.DisplayName}  BIOS {e.Version}{DateSuffix(e)}";
        var dir = "\\" + placed.Dir.Replace('/', '\\');
        var vendor = StepsFor(sel);
        var unmount = new[] { "Unmount the ISO in the BMC's virtual media" };
        var after = (login ? vendor.After.Concat(unmount) : unmount.Concat(vendor.After)).ToList();
        var steps = ScreenList(after, i => $"{i + 1}.");
        var before = vendor.Before.Count == 0 ? new List<string>() : new[] { " BEFORE YOU START:" }.Concat(ScreenList(vendor.Before, _ => "-")).ToList();
        var reboot = !trustsExitCode && changed.Count > 0 ? "If it restarts and nothing was flashed yet, boot this ISO again and repeat." : null;
        var s = new List<string>();

        if (placed.Boot == BootMode.Legacy)
        {
            s.AddRange(new[]
            {
                "@ECHO OFF", "SET PATH=.;\\;\\TOOLS", "CLS",
                "ECHO ================ StickFlash iKVM ISO ================",
                $"ECHO  This ISO flashes: {title}",
                "ECHO.",
                "ECHO  Check the board model in the BMC matches.",
                "ECHO  The flash tool also refuses a BIOS made for another board.",
                "ECHO  NO BACKUP is saved: this ISO is read-only.",
                "ECHO  Full wipe: the saved BIOS settings are erased. Note any you need first.",
                "ECHO  Keep the iKVM window open and the power on until it finishes.",
            });
            if (reboot != null) s.Add($"ECHO  {reboot}");
            s.AddRange(before.Select(x => $"ECHO {x}"));
            s.AddRange(new[]
            {
                "ECHO.", "ECHO  Press any key to continue. Ctrl+C or a reset cancels.", "PAUSE",
                "ECHO.", "ECHO  Last chance: the next key starts the flash.", "PAUSE",
                $"CD {dir}", "ECHO Flashing ... do not power off.",
            });
            s.AddRange(flash);
            if (trustsExitCode) s.Add("IF ERRORLEVEL 1 GOTO FAIL");
            s.AddRange(new[] { "ECHO.", "ECHO ================ StickFlash: FINISHED ================", "ECHO  If the messages above show an error, do NOT reboot. Otherwise:" });
            s.AddRange(steps.Select(x => $"ECHO {x}"));
            s.AddRange(new[] { "GOTO END", ":FAIL", "ECHO  FLASH FAILED. Do NOT reboot. Read the messages above.", ":END" });
            plan.Generated.Add(new GeneratedFile("AUTOEXEC.BAT", string.Join("\n", s)));
            plan.Generated.Add(new GeneratedFile("STARTUP.NSH", $"@echo -off\necho \"{c.DisplayName} is flashed from DOS.\"\necho \"Restart and pick the virtual CD entry WITHOUT UEFI in its name.\"\n"));
        }
        else
        {
            s.AddRange(new[]
            {
                "@echo -off", "for %a run (0 63)", "  if exist fs%a:\\STICKISO.TXT then", "    fs%a:", "    goto GO", "  endif", "endfor",
                "echo \"StickFlash: the ISO was not found.\"", "goto END", ":GO", "cls", "smbiosview -t 2",
                "echo \"================ StickFlash iKVM ISO ================\"",
                $"echo \" This ISO flashes: {title}\"",
                $"echo \" ProductName above is this server. If it's another board, {(login ? "stop here" : "press q")}.\"",
                "echo \" The flash tool also refuses a BIOS made for another board.\"",
            });
            if (login)
            {
                s.AddRange(new[]
                {
                    "echo \" This board's script needs the BMC login, so you start it by hand. Type:\"",
                    "echo \"   saa_activate_RHI.nsh\"",
                    $"echo \"   flash.nsh BMC-USER BMC-PASSWORD {placed.Image}\"",
                    "echo \" Use a BMC login with administrator rights.\"",
                    "echo \" NO BACKUP is saved, and it is a full wipe. Afterwards:\"",
                });
                s.AddRange(steps.Select(x => $"echo \"{x}\""));
                s.AddRange(new[] { $"cd {dir}", ":END" });
            }
            else
            {
                s.AddRange(new[]
                {
                    "echo \" NO BACKUP is saved: this ISO is read-only.\"",
                    "echo \" Full wipe: the saved BIOS settings are erased. Note any you need first.\"",
                    "echo \" Keep the iKVM window open and the power on until it finishes.\"",
                });
                if (reboot != null) s.Add($"echo \" {reboot}\"");
                s.AddRange(before.Select(x => $"echo \"{x}\""));
                s.AddRange(new[]
                {
                    "echo \" Press q to cancel, any other key to continue.\"", "pause",
                    "echo \" Last chance: q cancels, any other key starts the flash.\"", "pause",
                    $"cd {dir}", "echo \"Flashing ... do not power off.\"",
                });
                s.AddRange(flash);
                if (trustsExitCode) s.AddRange(new[] { "if not %lasterror% == 0x0 then", "  if not %lasterror% == 0 then", "    goto FAIL", "  endif", "endif" });
                s.AddRange(new[] { "echo \"================ StickFlash: FINISHED ================\"", "echo \" If the messages above show an error, do NOT reboot. Otherwise:\"" });
                s.AddRange(steps.Select(x => $"echo \"{x}\""));
                s.AddRange(new[] { "goto END", ":FAIL", "echo \" FLASH FAILED (%lasterror%). Do NOT reboot. Read the messages above.\"", ":END" });
            }
            plan.Generated.Add(new GeneratedFile("STARTUP.NSH", string.Join("\n", s)));
            plan.Generated.Add(new GeneratedFile("AUTOEXEC.BAT", $"@ECHO OFF\nECHO {c.DisplayName} is flashed from UEFI.\nECHO Restart and pick the virtual CD entry that starts with UEFI.\n"));
        }
        plan.Generated.Add(new GeneratedFile("STICKISO.TXT", $"{title}\nMade by StickFlash for virtual media. Read-only: no BIOS backup is saved.\n"));

        var boot = placed.Boot == BootMode.Legacy ? "the virtual CD entry WITHOUT \"UEFI\" (legacy boot)" : "the \"UEFI:\" virtual CD entry (Secure Boot off)";
        var start = login ? "The screen shows what to type: the script needs the BMC username and password."
            : $"Check the board shown {(placed.Boot == BootMode.Legacy ? "in the BMC" : "on screen")}, then press a key twice. It flashes without a backup.";
        var todo = vendor.Before.Concat(new[]
        {
            "Open the BMC's remote console (iKVM) and mount this ISO as virtual media (CD-ROM).",
            $"Restart the server, press {c.BootKey} for the boot menu and pick {boot}.", start,
            "Keep the iKVM window open and the power on until it says FINISHED." + (reboot == null ? "" : " " + reboot),
        }).Concat(after);
        plan.Generated.Add(new GeneratedFile("README.TXT", $"StickFlash iKVM ISO\n{title}\n\n" + string.Join("\n", todo.Select((x, i) => $"{i + 1}. {x}"))
            + "\n\nNo BIOS backup is saved: the ISO is read-only.\n"));

        plan.Warnings.Add($"{c.Board}: no BIOS backup is saved from an ISO. Use a USB stick if you need one.");
        if (changed.Count > 0)
            plan.Warnings.Add($"{c.Board}: the vendor's {string.Join(", ", changed)} renames its tools while it runs, which a read-only ISO can't do. The ISO has a copy without those steps; the flash commands are unchanged.");
    }

    /// <summary>A vendor script without its file changes. Renames are the tools it would have renamed first.</summary>
    internal static (string Text, Dictionary<string, string> Renames, bool StillWrites) ReadOnlyScript(string text)
    {
        var renames = new Dictionary<string, string>();
        var stillWrites = false;
        var lines = text.Replace("\r\n", "\n").Split('\n');
        var kept = new List<string>();
        foreach (var line in lines)
        {
            var words = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).ToList();
            if (words.Count > 0 && words[0].StartsWith('@')) words[0] = words[0][1..];
            if (words.Count > 3 && words[0].ToLowerInvariant() == "if" && words[1].ToLowerInvariant() == "exist") words.RemoveRange(0, 3);
            var command = words.Count > 0 ? words[0].ToLowerInvariant() : "";
            if (command is "rem" or "::" or "#") { kept.Add(line); continue; }
            if (command is "ren" or "rename" or "mv")
            {
                if (words.Count > 2 && words[1].ToLowerInvariant().EndsWith(".smc")) renames.TryAdd(words[1].ToLowerInvariant(), words[2]);
                continue;
            }
            if (command is "del" or "erase" or "rm") continue;
            if (command.StartsWith("fdt") && words.Any(w => w.ToLowerInvariant() == "-mauto"))
            {
                // It only writes a boot script that continues after the restart; here a person boots the ISO again.
                kept.Add("echo After the restart, boot this ISO again and start the flash again. It continues.");
                continue;
            }
            if (command is "copy" or "cp" or "md" or "mkdir" or "xcopy"
                || Regex.IsMatch(line, @">\s*[\w\\]+\.(bat|nsh|txt|log)", RegexOptions.IgnoreCase)) stillWrites = true;
            kept.Add(line);
        }
        return kept.SequenceEqual(lines) ? (text, new(), stillWrites) : (string.Join("\n", kept), renames, stillWrites);
    }
}
