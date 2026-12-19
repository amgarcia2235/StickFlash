import Foundation

/// The iKVM ISO: one board, mounted as virtual media in the BMC's remote console. The disc is read-only,
/// so it saves no backup, and anything in a vendor script that writes to the disc is taken out first.
/// The stick's menu program can't run here either (it writes FWRUN.BAT), so the disc starts by itself.
extension StickPlanner {
    static func addISO(_ sel: StickSelection, placed: Placement, to plan: inout StickPlan) {
        let c = sel.catalog, e = sel.entry
        // The menu isn't on the disc.
        plan.generated.removeAll { ["LABEL.TXT", "MENU.TXT"].contains(($0.dest as NSString).lastPathComponent) }
        let login = e.recipe == .supermicroUefi && needsBMCLogin(placed.package)
        var flash: [String] = [], trustsExitCode = false
        if !login {
            let (cmds, problem) = autoCommands(sel, placed: placed, backupFile: "")
            guard let cmds else {
                plan.blockers.append((problem ?? "\(c.board) can't go on an ISO.").replacingOccurrences(of: "can't auto-flash", with: "can't go on an ISO"))
                return
            }
            let bypass = LibraryScanner.boardCheckBypassScripts(in: placed.package)
            if let hit = bypassScript(in: cmds.flash, bypass: bypass) {
                plan.blockers.append("\(c.board): the ISO would run \(hit), which calls AFU with /X and skips the board check.")
                return
            }
            (flash, trustsExitCode) = (cmds.flash, cmds.trustsExitCode)
        }

        // Scripts that rename their tools get them already renamed.
        var changed: [String] = []
        for item in plan.copies where ["bat", "nsh"].contains((item.dest as NSString).pathExtension.lowercased()) {
            guard let text = LibraryScanner.scriptText(item.source) else { continue }
            let fixed = readOnlyScript(text)
            let name = (item.dest as NSString).lastPathComponent
            if fixed.stillWrites, flash.contains(where: { $0.lowercased().contains(name.lowercased()) }) {
                plan.blockers.append("\(c.board): \(name) writes files while it runs, so it can't run from an ISO. Use a USB stick.")
            }
            guard fixed.text != text else { continue }
            changed.append(name)
            plan.copies.removeAll { $0.dest == item.dest }
            plan.generated.append(GeneratedFile(dest: item.dest, text: fixed.text))
            let dir = (item.dest as NSString).deletingLastPathComponent
            for (from, to) in fixed.renames {
                if let i = plan.copies.firstIndex(where: { $0.dest.lowercased() == "\(dir)/\(from)".lowercased() }) {
                    plan.copies[i].dest = "\(dir)/\(to)"
                }
            }
        }

        let title = "\(c.vendor.rawValue) \(c.displayName)  BIOS \(e.version)" + (e.date.map { " (\($0))" } ?? "")
        let dir = "\\" + placed.dir.replacingOccurrences(of: "/", with: "\\")
        let vendorScript = !trustsExitCode
        let vendor = vendorSteps(sel)
        let unmount = ["Unmount the ISO in the BMC's virtual media"]
        let after = login ? vendor.after + unmount : unmount + vendor.after
        let steps = screenList(after) { "\($0 + 1)." }
        let before = vendor.before.isEmpty ? [] : [" BEFORE YOU START:"] + screenList(vendor.before) { _ in "-" }
        let reboot = vendorScript && !changed.isEmpty
            ? "If it restarts and nothing was flashed yet, boot this ISO again and repeat." : nil

        if placed.boot == .legacy {
            let s = ["@ECHO OFF", "SET PATH=.;\\;\\TOOLS", "CLS",
                     "ECHO ================ StickFlash iKVM ISO ================",
                     "ECHO  This ISO flashes: \(title)",
                     "ECHO.",
                     "ECHO  Check the board model in the BMC matches.",
                     "ECHO  The flash tool also refuses a BIOS made for another board.",
                     "ECHO  NO BACKUP is saved: this ISO is read-only.",
                     "ECHO  Full wipe: the saved BIOS settings are erased. Note any you need first.",
                     "ECHO  Keep the iKVM window open and the power on until it finishes.",
                     reboot.map { "ECHO  \($0)" } ?? ""] + before.map { "ECHO \($0)" } + [
                     "ECHO.",
                     "ECHO  Press any key to continue. Ctrl+C or a reset cancels.", "PAUSE",
                     "ECHO.", "ECHO  Last chance: the next key starts the flash.", "PAUSE",
                     "CD \(dir)", "ECHO Flashing ... do not power off."]
                + flash + (trustsExitCode ? ["IF ERRORLEVEL 1 GOTO FAIL"] : [])
                + ["ECHO.", "ECHO ================ StickFlash: FINISHED ================",
                   "ECHO  If the messages above show an error, do NOT reboot. Otherwise:"]
                + steps.map { "ECHO \($0)" }
                + ["GOTO END", ":FAIL", "ECHO  FLASH FAILED. Do NOT reboot. Read the messages above.", ":END"]
            plan.generated.append(GeneratedFile(dest: "AUTOEXEC.BAT", text: s.filter { !$0.isEmpty }.joined(separator: "\n")))
            plan.generated.append(GeneratedFile(dest: "STARTUP.NSH", text: "@echo -off\necho \"\(c.displayName) is flashed from DOS.\"\necho \"Restart and pick the virtual CD entry WITHOUT UEFI in its name.\"\n"))
        } else {
            var s = ["@echo -off", "for %a run (0 63)", "  if exist fs%a:\\STICKISO.TXT then", "    fs%a:", "    goto GO", "  endif", "endfor",
                     "echo \"StickFlash: the ISO was not found.\"", "goto END", ":GO", "cls", "smbiosview -t 2",
                     "echo \"================ StickFlash iKVM ISO ================\"",
                     "echo \" This ISO flashes: \(title)\"",
                     "echo \" ProductName above is this server. If it's another board, \(login ? "stop here" : "press q").\"",
                     "echo \" The flash tool also refuses a BIOS made for another board.\""]
            if login {
                s += ["echo \" This board's script needs the BMC login, so you start it by hand. Type:\"",
                      "echo \"   saa_activate_RHI.nsh\"",
                      "echo \"   flash.nsh BMC-USER BMC-PASSWORD \(placed.image)\"",
                      "echo \" Use a BMC login with administrator rights.\"",
                      "echo \" NO BACKUP is saved, and it is a full wipe. Afterwards:\""] + steps.map { "echo \"\($0)\"" } + [
                      "cd \(dir)", ":END"]
            } else {
                s += ["echo \" NO BACKUP is saved: this ISO is read-only.\"",
                      "echo \" Full wipe: the saved BIOS settings are erased. Note any you need first.\"",
                      "echo \" Keep the iKVM window open and the power on until it finishes.\""]
                if let reboot { s += ["echo \" \(reboot)\""] }
                s += before.map { "echo \"\($0)\"" }
                s += ["echo \" Press q to cancel, any other key to continue.\"", "pause",
                      "echo \" Last chance: q cancels, any other key starts the flash.\"", "pause",
                      "cd \(dir)", "echo \"Flashing ... do not power off.\""] + flash
                if trustsExitCode {
                    s += ["if not %lasterror% == 0x0 then", "  if not %lasterror% == 0 then", "    goto FAIL", "  endif", "endif"]
                }
                s += ["echo \"================ StickFlash: FINISHED ================\"",
                      "echo \" If the messages above show an error, do NOT reboot. Otherwise:\""]
                    + steps.map { "echo \"\($0)\"" }
                    + ["goto END", ":FAIL", "echo \" FLASH FAILED (%lasterror%). Do NOT reboot. Read the messages above.\"", ":END"]
            }
            plan.generated.append(GeneratedFile(dest: "STARTUP.NSH", text: s.joined(separator: "\n")))
            plan.generated.append(GeneratedFile(dest: "AUTOEXEC.BAT", text: "@ECHO OFF\nECHO \(c.displayName) is flashed from UEFI.\nECHO Restart and pick the virtual CD entry that starts with UEFI.\n"))
        }
        plan.generated.append(GeneratedFile(dest: "STICKISO.TXT", text: "\(title)\nMade by StickFlash for virtual media. Read-only: no BIOS backup is saved.\n"))

        let boot = placed.boot == .legacy ? "the virtual CD entry WITHOUT \"UEFI\" (legacy boot)" : "the \"UEFI:\" virtual CD entry (Secure Boot off)"
        let start = login ? "The screen shows what to type: the script needs the BMC username and password."
            : "Check the board shown \(placed.boot == .legacy ? "in the BMC" : "on screen"), then press a key twice. It flashes without a backup."
        let todo = vendor.before + ["Open the BMC's remote console (iKVM) and mount this ISO as virtual media (CD-ROM).",
                    "Restart the server, press \(c.bootKey) for the boot menu and pick \(boot).", start,
                    "Keep the iKVM window open and the power on until it says FINISHED." + (reboot.map { " " + $0 } ?? "")] + after
        plan.generated.append(GeneratedFile(dest: "README.TXT", text: "StickFlash iKVM ISO\n\(title)\n\n"
            + todo.enumerated().map { "\($0 + 1). \($1)" }.joined(separator: "\n")
            + "\n\nNo BIOS backup is saved: the ISO is read-only.\n"))

        plan.warnings.append("\(c.board): no BIOS backup is saved from an ISO. Use a USB stick if you need one.")
        if !changed.isEmpty {
            plan.warnings.append("\(c.board): the vendor's \(changed.joined(separator: ", ")) renames its tools while it runs, which a read-only ISO can't do. The ISO has a copy without those steps; the flash commands are unchanged.")
        }
        if let b = c.bmc.first, b.onStick {
            plan.warnings.append("\(c.board): the BMC update isn't on the ISO, because updating the BMC would cut the ISO off.")
        }
    }

    /// A vendor script without its file changes. `renames` are the tools it would have renamed first.
    static func readOnlyScript(_ text: String) -> (text: String, renames: [String: String], stillWrites: Bool) {
        var renames: [String: String] = [:], stillWrites = false
        let lines = text.replacingOccurrences(of: "\r\n", with: "\n").components(separatedBy: "\n")
        let kept = lines.compactMap { line -> String? in
            var words = line.split(whereSeparator: \.isWhitespace).map(String.init)
            if let first = words.first, first.hasPrefix("@") { words[0] = String(first.dropFirst()) }
            if words.count > 3, words[0].lowercased() == "if", words[1].lowercased() == "exist" { words.removeFirst(3) }
            let command = words.first?.lowercased() ?? ""
            if ["rem", "::", "#"].contains(command) { return line }
            if ["ren", "rename", "mv"].contains(command) {
                if words.count > 2, words[1].lowercased().hasSuffix(".smc"), renames[words[1].lowercased()] == nil {
                    renames[words[1].lowercased()] = words[2]
                }
                return nil
            }
            if ["del", "erase", "rm"].contains(command) { return nil }
            if command.hasPrefix("fdt"), words.contains(where: { $0.lowercased() == "-mauto" }) {
                // It only writes a boot script that continues after the restart; here a person boots the ISO again.
                return "echo After the restart, boot this ISO again and start the flash again. It continues."
            }
            if ["copy", "cp", "md", "mkdir", "xcopy"].contains(command)
                || line.range(of: #">\s*[\w\\]+\.(bat|nsh|txt|log)"#, options: [.regularExpression, .caseInsensitive]) != nil { stillWrites = true }
            return line
        }
        guard kept != lines else { return (text, [:], stillWrites) }
        return (kept.joined(separator: "\n"), renames, stillWrites)
    }
}
