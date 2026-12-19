import Foundation

/// Auto-flash: replaces the template's boot script for the board's boot mode
/// (AUTOEXEC.BAT for legacy, STARTUP.NSH for UEFI) with: show → one key → backup once → flash → RESULT.TXT.
///
/// Board safety: AMI AFU refuses a BIOS built for another board unless forced with /X, which StickFlash
/// never passes. UEFI sticks also print the board the server reports (smbiosview -t 2) before the keypress.
/// DONE.TXT stops a second flash if the server reboots with the stick still in.
extension StickPlanner {
    struct AutoCommands {
        var backup: [String]
        var flash: [String]
        /// True when the flash command's exit code is meaningful (AFU direct), false for vendor scripts.
        var trustsExitCode: Bool
    }

    static func autoCommands(_ sel: StickSelection, placed: Placement, backupFile: String) -> (AutoCommands?, String?) {
        let e = sel.entry
        let img = placed.image.replacingOccurrences(of: "/", with: "\\")
        let names = (try? FileManager.default.contentsOfDirectory(atPath: placed.package.path)) ?? []
        let hasSMC = names.contains { $0.uppercased() == "AFUDOSU.SMC" }
        let uefiBackup = ["\(afuEFI) \(backupFile) /O"]

        switch e.recipe {
        case .supermicroAfudos:
            let bats = LibraryScanner.scriptNames.filter { $0.hasSuffix(".bat") }
                .compactMap { want in names.first { $0.lowercased() == want } }
            if bats.count > 1 {
                return (nil, "\(sel.catalog.board) ships \(bats.count) vendor scripts and the right one depends on the BIOS it has now. Use a menu or single-board stick.")
            }
            let backup = dosBackup(vendorTool: hasSMC, to: backupFile)
            if let bat = bats.first {
                return (AutoCommands(backup: backup, flash: ["CALL \(bat.uppercased()) \(img)"], trustsExitCode: false), nil)
            }
            return (AutoCommands(backup: backup, flash: ["\\TOOLS\\AFUDOS.EXE \(img) /P /B /N /K"], trustsExitCode: true), nil)
        case .supermicroUefi:
            if needsBMCLogin(placed.package) {
                return (nil, "\(sel.catalog.board)'s flash script needs the BMC username and password, so it can't auto-flash. Use a menu or single-board stick.")
            }
            return (AutoCommands(backup: uefiBackup, flash: ["flash.nsh \(img)"], trustsExitCode: false), nil)
        case .asrockrackAfuefi, .asrockrackInstant, .asrockInstant:
            return (AutoCommands(backup: uefiBackup, flash: ["\(afuEFI) \(img) /P /B /N /K"], trustsExitCode: true), nil)
        case .gigabyteUefi:
            if needsGigabyteTool(placed.package, script: e.script ?? "f.nsh") {
                return (nil, "\(sel.catalog.board) can't auto-flash: \(gigabyteToolText(e.script ?? "f.nsh"))")
            }
            return (AutoCommands(backup: uefiBackup, flash: [e.script ?? "f.nsh"], trustsExitCode: false), nil)
        case .msiAfuefi:
            return (AutoCommands(backup: uefiBackup, flash: ["\(afuEFI) \(img) /P /B /N /K /L"], trustsExitCode: true), nil)
        case .unknown:
            return (nil, "\(sel.catalog.board) has no flash recipe, so it can't auto-flash.")
        }
    }

    static func addAutoFlash(_ sel: StickSelection, placed: Placement, to plan: inout StickPlan) {
        let c = sel.catalog, e = sel.entry
        let boardName = StickNames.boardFolder(vendor: c.vendor, board: c.board, boot: .legacy)
        let backupName = "\\BACKUP\\\(boardName)"
        let (cmds, problem) = autoCommands(sel, placed: placed, backupFile: "%BK%")
        guard let cmds else { plan.blockers.append(problem ?? "Can't auto-flash this board."); return }
        let bypass = LibraryScanner.boardCheckBypassScripts(in: placed.package)
        if let hit = bypassScript(in: cmds.flash, bypass: bypass) {
            plan.blockers.append("\(c.board): auto-flash would run \(hit), which calls AFU with /X and skips the board check.")
            return
        }

        let title = "\(c.vendor.rawValue) \(c.displayName)  BIOS \(e.version)" + (e.date.map { " (\($0))" } ?? "")
        let dirDOS = "\\" + placed.dir.replacingOccurrences(of: "/", with: "\\")
        let vendor = vendorSteps(sel)
        let steps = screenList(vendor.after) { "\($0 + 1)." }
        let before = vendor.before.isEmpty ? [] : [" BEFORE YOU START:"] + screenList(vendor.before) { _ in "-" }
        // Supermicro's scripts restart once, and carry on from a start-up file of their own, if the flash layout changes.
        let restarts = ((try? FileManager.default.contentsOfDirectory(atPath: placed.package.path)) ?? [])
            .filter { LibraryScanner.scriptNames.contains($0.lowercased()) }
            .contains { (LibraryScanner.scriptText(placed.package.appendingPathComponent($0)) ?? "").lowercased().contains("-mauto") }
        let restartText = [" If the server restarts by itself, leave the stick in and boot it again:", " the flash carries on."]
        // Every run saves its own backup, so a second server never goes without one.
        let backups = ["ROM"] + (2...9).map { "RO\($0)" }

        if placed.boot == .legacy {
            var s: [String] = [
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
            ] + steps.map { "ECHO \($0)" } + [
                "ECHO.",
                "ECHO  Only go on to flash the server this stick is in now.",
                "PAUSE",
                ":FIRST",
                "CLS",
                "ECHO ================ StickFlash AUTO-FLASH ================",
                "ECHO  This stick flashes: \(title)",
                "ECHO.",
                "ECHO  Check the board model (silkscreen or BMC) matches.",
                "ECHO  The flash tool also refuses a BIOS made for another board.",
                "ECHO  Do NOT power off once flashing starts.",
            ] + (restarts ? restartText.map { "ECHO \($0)" } : []) + before.map { "ECHO \($0)" } + [
                "ECHO.",
                "ECHO  Full wipe: the saved BIOS settings are erased. Note any you need first.",
                "ECHO  Press any key to back up and flash. Ctrl+C or power off cancels.",
                "PAUSE",
                "CD \(dirDOS)",
                "ECHO STARTED \(title) >> \\RESULT.TXT",
                "SET BK=\(backupName).ROM",
            ] + backups.dropFirst().map { "IF EXIST %BK% SET BK=\(backupName).\($0)" } + [
                "IF EXIST %BK% GOTO BKFULL",
                "ECHO Backing up the current BIOS to %BK% ...",
            ]
            s += cmds.backup
            s += [
                "IF NOT EXIST %BK% GOTO BKFAIL",
                "ECHO BACKUP OK %BK% >> \\RESULT.TXT",
                "ECHO FLASH STARTED >> \\RESULT.TXT",
                "ECHO Flashing ... do not power off.",
            ]
            s += cmds.flash
            if cmds.trustsExitCode { s += ["IF ERRORLEVEL 1 GOTO FAIL"] }
            s += [
                "ECHO \(cmds.trustsExitCode ? "FLASH OK" : "VENDOR SCRIPT FINISHED - read its messages on screen") >> \\RESULT.TXT",
                "ECHO \(title) > \\DONE.TXT",
            ] + (cmds.trustsExitCode ? [] : ["ECHO.", "ECHO  Read the messages above. A key shows what to do next.", "PAUSE"]) + [
                ":DONE",
                "ECHO.",
                "ECHO ================ StickFlash: FINISHED ================",
                "TYPE \\RESULT.TXT",
                "ECHO.",
                "ECHO  If the messages above show an error, do NOT reboot: type \\MENU.BAT for the",
                "ECHO  menu and flash again. (Delete \\DONE.TXT to run auto-flash again.)",
                "ECHO  Otherwise remove the stick, then:",
            ] + steps.map { "ECHO \($0)" } + [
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
            ]
            plan.generated.append(GeneratedFile(dest: "AUTOEXEC.BAT", text: s.filter { !$0.isEmpty }.joined(separator: "\n")))
        } else {
            let marker = "\(dirDOS)\\MENU.TXT"
            var s: [String] = [
                "@echo -off",
                "for %a run (0 63)",
                "  if exist fs%a:\(marker) then",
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
            ] + steps.map { "  echo \"\($0)\"" } + [
                "  echo \" Only go on to flash the server this stick is in now.\"",
                "  pause",
                "endif",
                "cls",
                "smbiosview -t 2",
                // After smbiosview: its report is longer than the screen and would push this off the top.
                "echo \"================ StickFlash AUTO-FLASH ================\"",
                "echo \" This stick flashes: \(title)\"",
                "echo \" ProductName above is this server. If it's another board, press q.\"",
                "echo \" The flash tool also refuses a BIOS made for another board.\"",
                "echo \" Do NOT power off once flashing starts.\"",
            ] + (restarts ? restartText.map { "echo \"\($0)\"" } : []) + before.map { "echo \"\($0)\"" } + [
                "echo \" Full wipe: the saved BIOS settings are erased. Note any you need first.\"",
                "echo \" Press q to cancel, any other key to back up and flash.\"",
                "pause",
                "cd \(dirDOS)",
                "echo \"STARTED \(title)\" >>a \\RESULT.TXT",
                "set -v BK \(backupName).ROM",
            ] + backups.dropFirst().flatMap { ["if exist %BK% then", "  set -v BK \(backupName).\($0)", "endif"] } + [
                "if exist %BK% then",
                "  goto BKFULL",
                "endif",
                "echo \"Backing up the current BIOS to %BK% ...\"",
            ]
            s += cmds.backup
            s += [
                "if not exist %BK% then",
                "  goto BKFAIL",
                "endif",
                "echo \"BACKUP OK %BK%\" >>a \\RESULT.TXT",
                "echo \"FLASH STARTED\" >>a \\RESULT.TXT",
                "echo \"Flashing ... do not power off.\"",
            ]
            s += cmds.flash
            if cmds.trustsExitCode {
                s += ["if not %lasterror% == 0x0 then", "  if not %lasterror% == 0 then", "    goto FAIL", "  endif", "endif"]
            }
            s += [
                "echo \"\(cmds.trustsExitCode ? "FLASH OK" : "VENDOR SCRIPT FINISHED - read its messages on screen")\" >>a \\RESULT.TXT",
                "echo \"\(title)\" >a \\DONE.TXT",
            ] + (cmds.trustsExitCode ? [] : ["echo \" Read the messages above. A key shows what to do next.\"", "pause"]) + [
                ":DONE",
                "echo \"================ StickFlash: FINISHED ================\"",
                "type \\RESULT.TXT",
                "echo \" If the messages above show an error, do NOT reboot: type \\MENU.NSH for the\"",
                "echo \" menu and flash again. (Delete \\DONE.TXT to run auto-flash again.)\"",
                "echo \" Otherwise remove the stick, then:\"",
            ] + steps.map { "echo \"\($0)\"" } + [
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
            ]
            // The menu stays reachable under another name.
            plan.generated.append(GeneratedFile(dest: "MENU.NSH", text: menuStartup))
            plan.generated.append(GeneratedFile(dest: "STARTUP.NSH", text: s.joined(separator: "\n")))
        }

        if !cmds.trustsExitCode {
            plan.warnings.append("\(c.board): the vendor script doesn't report success reliably; RESULT.TXT says \"finished\" and the tech reads the screen.")
        }
        plan.generated.append(GeneratedFile(dest: "README.TXT", text: """
        StickFlash AUTO-FLASH stick
        \(title)

        \(vendor.before.isEmpty ? "" : "Before you start:\n" + vendor.before.map { "- \($0)\n" }.joined() + "\n")1. Plug this stick into a rear USB port and power on.
        2. Press \(c.bootKey) for the boot menu and pick the stick: \(placed.boot == .legacy ? "the entry WITHOUT \"UEFI\" (legacy boot)" : "the \"UEFI:\" entry (Secure Boot off)").
        3. \(placed.boot == .legacy ? "Check that the label on the motherboard says \(c.displayName)" : "Check the board shown on screen"), then press a key. It backs up to \(backupName).ROM, then flashes.
        4. When it says FINISHED, remove the stick. RESULT.TXT on the stick records what happened.
        \(vendor.after.enumerated().map { "\($0 + 5). \($1)" }.joined(separator: "\n"))

        The stick only flashes once: DONE.TXT blocks a second run. Delete it to run again.
        Every run saves its own backup (.ROM, then .RO2 to .RO9). Copy them off the stick to keep them.
        For the normal menu, cancel the flash and type \(placed.boot == .legacy ? "\\MENU.BAT" : "\\MENU.NSH").
        """))
    }
}
