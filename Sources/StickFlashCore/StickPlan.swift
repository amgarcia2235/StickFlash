import Foundation

public enum StickMode: String, CaseIterable, Sendable {
    case menu = "Menu"                 // NY1-style menu stick, many boards
    case single = "Single board"       // same bootable stick and tools, one board, image also at the root
    case auto = "Auto-flash"           // one board; boots straight into backup + flash after one keypress
    case iso = "iKVM ISO"              // one board; a file to mount as virtual media, flashes without a backup

    public var summary: String {
        switch self {
        case .menu: return "Many boards on one stick. Pick the board at the server from the boot menu."
        case .single: return "One board with its tools and vendor scripts, plus the BIOS file at the root for Instant Flash."
        case .auto: return "One board. Boots, shows what it will flash, waits for one key, backs up, flashes and writes RESULT.TXT."
        case .iso: return "One board, as an ISO to mount in the BMC's remote console. Read-only, so it saves no BIOS backup."
        }
    }

    public var holdsOneBoard: Bool { self != .menu }
    /// Starts by itself, without the stick's menu.
    var startsItself: Bool { self == .auto || self == .iso }
}

/// Where a board landed on the stick.
public struct Placement: Sendable {
    public var dir: String      // FW/X11SSL/V36
    public var image: String    // name as written (DOS-safe for legacy)
    public var package: URL
    public var boot: BootMode
}

/// One board+version the user picked.
public struct StickSelection: Sendable {
    public var folder: URL
    public var catalog: BoardCatalog
    public var entry: BiosEntry
    public init(folder: URL, catalog: BoardCatalog, entry: BiosEntry) {
        self.folder = folder; self.catalog = catalog; self.entry = entry
    }
}

public struct CopyItem: Sendable, Equatable {
    public var source: URL
    /// Path on the stick, forward slashes, relative to the volume root.
    public var dest: String
    /// Source is a path already on the stick (from the template), relative to its root.
    public var fromStick: Bool = false
}

public struct GeneratedFile: Sendable, Equatable {
    public var dest: String
    public var text: String
    /// DOS and the UEFI shell both read CRLF fine; DOS tools need it.
    public var data: Data { Data(text.replacingOccurrences(of: "\r\n", with: "\n").replacingOccurrences(of: "\n", with: "\r\n").utf8) }
}

public struct StickPlan: Sendable {
    /// An empty plan.
    public init(mode: StickMode) { self.mode = mode }

    public var mode: StickMode
    public var copies: [CopyItem] = []
    public var generated: [GeneratedFile] = []
    public var warnings: [String] = []
    /// Reasons the plan must not be written (a missing image, …).
    public var blockers: [String] = []
    public var boards: [String] = []
    /// "X11DPi-NT BMC 1.74.26" for each board whose BMC update is on the stick.
    public var bmcIncluded: [String] = []

    public var totalBytes: Int64 {
        copies.reduce(0) { sum, c in
            sum + Int64((try? c.source.resourceValues(forKeys: [.fileSizeKey]).fileSize) ?? 0)
        }
    }
}

/// Turns selections into the exact files that go on the stick. Pure: reads the library, writes nothing.
public enum StickPlanner {
    static let skipExtensions: Set<String> = ["zip", "pdf", "gz", "tar"]
    static let afuEFI = "\\TOOLS\\AFUEFI\\AfuEfix64.efi"

    public static func plan(_ selections: [StickSelection], mode: StickMode) -> StickPlan {
        var plan = StickPlan(mode: mode)
        if selections.isEmpty { plan.blockers.append("Pick at least one board.") }
        if mode.holdsOneBoard && selections.count > 1 { plan.blockers.append(mode == .iso ? "An iKVM ISO holds one board." : "A \(mode.rawValue.lowercased()) stick holds one board.") }

        for sel in selections {
            let title = "\(sel.catalog.vendor.rawValue) \(sel.catalog.displayName) BIOS \(sel.entry.version)"
            plan.boards.append(title)
            if sel.entry.imageMissing(in: sel.folder) { plan.blockers.append("\(title): the BIOS image isn't in the folder.") }
            if sel.entry.status == .beta { plan.warnings.append("\(title) is a BETA BIOS.") }
            switch mode {
            case .single:
                _ = addMenuBoard(sel, to: &plan)
                addRootImage(sel, to: &plan)
            case .menu: addMenuBoard(sel, to: &plan)
            case .auto:
                if let placed = addMenuBoard(sel, to: &plan) { addAutoFlash(sel, placed: placed, to: &plan) }
            case .iso:
                if let placed = addMenuBoard(sel, to: &plan) { addISO(sel, placed: placed, to: &plan) }
            }
        }
        if mode != .iso, !selections.isEmpty, !plan.generated.contains(where: { $0.dest == "STARTUP.NSH" }) {
            plan.generated.append(GeneratedFile(dest: "STARTUP.NSH", text: menuStartup))
        }
        return plan
    }

    // MARK: Single board: the bootable menu stick plus the image at the root for Instant Flash

    private static func addRootImage(_ sel: StickSelection, to plan: inout StickPlan) {
        let pkg = sel.folder.appendingPathComponent(sel.entry.path)
        let image = pkg.appendingPathComponent(sel.entry.image)
        let name = (sel.entry.image as NSString).lastPathComponent
        plan.copies.append(CopyItem(source: image, dest: name))
        let c = sel.catalog, vendor = vendorSteps(sel)
        plan.generated.append(GeneratedFile(dest: "README.TXT", text: """
        StickFlash single-board stick
        \(c.vendor.rawValue) \(c.displayName)  BIOS \(sel.entry.version)\(sel.entry.date.map { " (\($0))" } ?? "")
        Flash tools and vendor scripts are on this stick. The BIOS file is also at the root: \(name)

        \(vendor.before.isEmpty ? "" : "Before you start:\n" + vendor.before.map { "- \($0)\n" }.joined() + "\n")1. Plug this stick into a rear USB port and power on.
        2. Press \(c.bootKey) for the boot menu. Pick the stick: \(sel.entry.boot == .legacy ? "the entry WITHOUT \"UEFI\" (legacy)" : "the \"UEFI:\" entry (Secure Boot off)").
        3. In the menu pick the board, the version, then Back up, then Flash. Do not power off while it runs.
           Other way on boards with Instant Flash: press F6 at POST (or \(c.setupKey) > Tool > Instant Flash) and pick \(name).
        \(vendor.after.enumerated().map { "\($0 + 4). \($1)" }.joined(separator: "\n"))
        """))
    }

    // MARK: Menu (NY1 layout)

    /// The board's line in the stick's menu. The menu looks for the server's board name one word at a time,
    /// so a name with spaces in it ("WRX90 WS EVO") is only recognized when it's joined up.
    static func menuLabel(_ c: BoardCatalog) -> String {
        let board = c.board.components(separatedBy: " + ").map { $0.replacingOccurrences(of: " ", with: "-") }.joined(separator: " + ")
        return "\(c.vendor.rawValue) \(board)" + (c.revision.map { " rev \($0)" } ?? "")
    }

    /// Where a pick's MENU.TXT goes on the stick: FW/X11SSL/V36/MENU.TXT.
    static func menuPath(_ sel: StickSelection) -> String {
        let boot: BootMode = sel.entry.boot == .legacy ? .legacy : .uefi
        return "\(boot == .legacy ? "FW" : "UEFI")/\(StickNames.boardFolder(vendor: sel.catalog.vendor, board: sel.catalog.board, boot: boot))/\(StickNames.versionFolder(sel.entry.version))/MENU.TXT"
    }

    @discardableResult
    static func addMenuBoard(_ sel: StickSelection, to plan: inout StickPlan) -> Placement? {
        let e = sel.entry, c = sel.catalog
        // Instant-Flash boards go in the UEFI menu with AFUEFI, like NY1 did.
        let boot: BootMode = e.boot == .legacy ? .legacy : .uefi
        let top = boot == .legacy ? "FW" : "UEFI"
        let boardDir = "\(top)/\(StickNames.boardFolder(vendor: c.vendor, board: c.board, boot: boot))"
        let dir = "\(boardDir)/\(StickNames.versionFolder(e.version))"
        if plan.copies.contains(where: { $0.dest.hasPrefix(dir + "/") }) {
            plan.blockers.append("Two picks map to \(dir); pick one version per board.")
            return nil
        }

        let pkg = sel.folder.appendingPathComponent(e.path).standardizedFileURL
        var image = e.image
        if boot == .legacy {
            image = StickNames.dosImageName((e.image as NSString).lastPathComponent, board: c.board, version: e.version)
        }

        // Copy the vendor package as-is (minus archives and PDFs); the image may get a DOS-safe name.
        // Scripts that run AFU with /X (no board check) stay off auto-flash sticks: nobody chooses there.
        let bypass = LibraryScanner.boardCheckBypassScripts(in: pkg)
        let bypassLower = Set(bypass.map { $0.lowercased() })
        let imageSource = pkg.appendingPathComponent(e.image).standardizedFileURL
        for file in listPackage(pkg) {
            let rel = String(file.path.dropFirst(pkg.path.count + 1))
            if plan.mode.startsItself && bypassLower.contains(rel.lowercased()) { continue }
            let dest = file == imageSource ? image : rel
            plan.copies.append(CopyItem(source: file, dest: "\(dir)/\(dest)"))
        }
        if !bypass.isEmpty {
            plan.warnings.append(plan.mode.startsItself
                ? "\(c.board): left off \(plan.mode == .iso ? "the ISO" : "this stick") because they run AFU with /X (no board check): \(bypass.joined(separator: ", "))."
                : "\(c.board): \(bypass.joined(separator: ", ")) run AFU with /X (no board check). They're on the stick with the vendor package; the menu never runs them.")
        }
        if !FileManager.default.fileExists(atPath: imageSource.path) {
            plan.blockers.append("\(c.board): image \(e.image) is missing.")
        }
        if image != e.image {
            plan.warnings.append("\(c.board): image renamed to \(image) for DOS (8.3 names).")
        }

        plan.generated.append(GeneratedFile(dest: "\(boardDir)/LABEL.TXT", text: menuLabel(c)))
        let vlabel = "BIOS \(e.version)" + (e.date.map { " (\($0))" } ?? "") + (e.status == .beta ? " (beta)" : "")
        plan.generated.append(GeneratedFile(dest: "\(dir)/LABEL.TXT", text: vlabel))
        var menu = menuText(sel, image: image, pkg: pkg, dir: dir, plan: &plan)
        menu = vendorNotes(sel).map { $0 + "\n" }.joined() + menu
        for step in vendorSteps(sel).before { plan.warnings.append("\(c.board): before the flash: \(step)") }
        let menuCommands = menu.split(separator: "\n").filter { $0.hasPrefix("ACT=") }
            .compactMap { $0.split(separator: "|", maxSplits: 2).dropFirst(2).first.map(String.init) }
        if let hit = bypassScript(in: menuCommands, bypass: bypass) {
            plan.blockers.append("\(c.board): the flash entry runs \(hit), which calls AFU with /X and skips the board check. Pick another script for this board (Edit ⌘E) or flash it by hand.")
        }
        if !bypass.isEmpty && !plan.mode.startsItself {
            menu = "NOTE=\(bypass.map { ($0 as NSString).lastPathComponent }.joined(separator: ", ")) skip the board check (/X). Only run one if the maker says to for this server.\n" + menu
        }
        menu = withNotesEntry(menu)
        if !plan.mode.startsItself { menu += addBMC(sel, dir: dir, boot: boot, plan: &plan) }
        plan.generated.append(GeneratedFile(dest: "\(dir)/MENU.TXT", text: menu))
        return Placement(dir: dir, image: image, package: pkg, boot: boot)
    }

    /// Copies a complete BMC package into <dir>/BMC and adds a "Flash BMC" menu entry that runs the
    /// vendor's own script from that folder, exactly as the vendor documents it. Auto-flash sticks never
    /// carry BMC: it stays a deliberate menu choice.
    static func addBMC(_ sel: StickSelection, dir: String, boot: BootMode, plan: inout StickPlan) -> String {
        guard let b = sel.catalog.bmc.first, b.onStick, b.toolBoot == boot,
              let folder = b.folder, let image = b.image, let script = b.script, let tool = b.tool else { return "" }
        let src = sel.folder.appendingPathComponent(folder).standardizedFileURL
        let names = ((try? FileManager.default.contentsOfDirectory(atPath: src.path)) ?? []).filter {
            !$0.hasPrefix(".") && !skipExtensions.contains(($0 as NSString).pathExtension.lowercased())
        }
        for need in [image, script, tool] where !names.contains(need) {
            plan.blockers.append("\(sel.catalog.board): BMC file \(need) is missing.")
            return ""
        }
        for n in names { plan.copies.append(CopyItem(source: src.appendingPathComponent(n), dest: "\(dir)/BMC/\(n)")) }
        let runner: String
        if boot == .uefi {
            runner = "BMC.NSH"
            plan.generated.append(GeneratedFile(dest: "\(dir)/\(runner)",
                text: "@echo -off\ncd BMC\n\(script) \(image)\ncd ..\n"))
        } else {
            runner = "BMC.BAT"
            plan.generated.append(GeneratedFile(dest: "\(dir)/\(runner)",
                text: "@ECHO OFF\nCD BMC\nCALL \(script.uppercased()) \(image.uppercased())\nCD ..\n"))
        }
        plan.bmcIncluded.append("\(sel.catalog.displayName) BMC \(b.version)")
        return """
        NOTE=BMC \(b.version): runs the vendor's \(script) (\(tool)). Don't power off until it finishes and the BMC restarts.
        ACT=1|Flash BMC \(b.version)  (\(sel.catalog.vendor.rawValue) \(script))|\(runner)

        """
    }

    /// DOS commands that save the server's current BIOS. Every AFUDOS takes the file first, then /O;
    /// "/O<file>" only opens its help screen and saves nothing.
    /// `vendorTool` uses the AFU in the Supermicro package (shipped renamed to .SMC).
    static func dosBackup(vendorTool: Bool, to file: String) -> [String] {
        vendorTool
            ? ["REN AFUDOSU.SMC AFUDOSU.EXE", "AFUDOSU.EXE \(file) /O", "REN AFUDOSU.EXE AFUDOSU.SMC"]
            : ["\\TOOLS\\AFUDOS.EXE \(file) /O"]
    }

    /// The menu program shows NOTE lines only inside an info entry (ACT=9). Boards without one get
    /// "Read first" at the top, so the entry selected by default is also never a flash.
    static func withNotesEntry(_ menu: String) -> String {
        guard menu.contains("NOTE="), !menu.contains("ACT=9|"), let first = menu.range(of: "ACT=") else { return menu }
        return menu.replacingCharacters(in: first.lowerBound..<first.lowerBound, with: "ACT=9|Read first: notes for this board|\n")
    }

    /// MENU.TXT lines: NOTE=text, ACT=<level>|<label>|<cmd^cmd>. Levels: 0 safe, 1 flash, 2 wipe, 3 wipe+ME, 9 info.
    static func menuText(_ sel: StickSelection, image: String, pkg: URL, dir: String, plan: inout StickPlan) -> String {
        let e = sel.entry
        var lines: [String] = []
        let has = { (name: String) in FileManager.default.fileExists(atPath: pkg.appendingPathComponent(name).path) }
        let dosImage = image.replacingOccurrences(of: "/", with: "\\")

        switch e.recipe {
        case .supermicroAfudos:
            let scripts = (try? FileManager.default.contentsOfDirectory(atPath: pkg.path)) ?? []
            let bats = LibraryScanner.scriptNames.filter { $0.hasSuffix(".bat") }
                .compactMap { want in scripts.first { $0.lowercased() == want } }
            let texts = bats.map { LibraryScanner.scriptText(pkg.appendingPathComponent($0))?.lowercased() ?? "" }
            if texts.contains(where: { $0.contains("fdt -mauto") }) {
                lines.append("NOTE=If the script says the flash descriptor (FDT) is different, the server restarts once. Boot this stick again (Legacy) and it carries on by itself.")
            }
            if bats.count > 1 { lines.append("NOTE=This board has \(bats.count) flash scripts. Check the BIOS version it has NOW in setup, then pick the entry for that version.") }
            for (bat, text) in zip(bats, texts) where text.contains("run ami2.bat") {
                lines.append("NOTE=If \(bat.uppercased()) tells you to run AMI2.BAT: restart from this stick, press Q for DOS, then type CD \\\(dir.replacingOccurrences(of: "/", with: "\\")) and AMI2.BAT")
            }
            let hasSMC = scripts.contains { $0.uppercased() == "AFUDOSU.SMC" }
            lines.append("ACT=0|Back up current BIOS to \\BACKUP|" + dosBackup(vendorTool: hasSMC, to: "{BACKUP}").joined(separator: "^"))
            for bat in bats {
                let what = VendorSteps.scriptUse(bat, package: pkg).map { "Full wipe, \($0)  (\(bat.uppercased()))" } 
                    ?? (vendorSteps(sel).before.isEmpty ? "Flash BIOS, full wipe  (\(bat.uppercased()) \(dosImage))" : "Full wipe, AFTER the steps in Read first  (\(bat.uppercased()))")
                lines.append("ACT=\(wipeLevel(pkg.appendingPathComponent(bat)))|\(what)|CALL \(bat.uppercased()) \(dosImage)")
            }
            if bats.isEmpty { lines.append("ACT=2|Flash BIOS, full wipe  (AFUDOS /P /B /N /K)|\\TOOLS\\AFUDOS.EXE \(dosImage) /P /B /N /K") }
        case .supermicroUefi:
            let backup = "ACT=0|Back up current BIOS to \\BACKUP  (AFUEFI /O)|\(afuEFI) {BACKUP} /O"
            if needsBMCLogin(pkg) {
                lines.append("NOTE=The backup may fail: Supermicro says the AFU tool doesn't work on this board.")
                lines.append("NOTE=The flash script needs the BMC login (an administrator), so start it by hand. Press Esc until you can press Q for the shell, then type:")
                lines.append("NOTE=cd \\\(dir.replacingOccurrences(of: "/", with: "\\"))")
                lines.append("NOTE=saa_activate_RHI.nsh")
                lines.append("NOTE=flash.nsh <BMC user> <BMC password> \(dosImage)")
                lines.append(backup)
                plan.warnings.append("\(sel.catalog.board): its flash script needs the BMC username and password, so you start it by hand at the server. The \(plan.mode == .iso ? "screen" : "menu") shows what to type.")
            } else {
                lines.append("NOTE=Supermicro flash.nsh: compares the flash descriptor, flashes BIOS + ME.")
                lines.append("NOTE=If the flash descriptor is different, the server restarts once. Boot this stick again (UEFI) and it carries on by itself.")
                lines.append(backup)
                lines.append("ACT=\(wipeLevel(pkg.appendingPathComponent("flash.nsh")))|Flash BIOS + ME, full wipe  (Supermicro flash.nsh)|flash.nsh \(dosImage)")
            }
        case .asrockrackInstant, .asrockrackAfuefi, .asrockInstant:
            lines.append("NOTE=ASRock method: AfuEfix64 <rom> /P /B /N /K from the EFI shell. /K makes it a full wipe.")
            lines.append("NOTE=Other way, no menu needed: press F6 at POST (Instant Flash) and pick the ROM on this stick.")
            lines.append("ACT=0|Back up current BIOS to \\BACKUP  (AFUEFI /O)|\(afuEFI) {BACKUP} /O")
            lines.append("ACT=2|Flash BIOS, full wipe  (AFUEFI /P /B /N /K)|\(afuEFI) \(dosImage) /P /B /N /K")
            lines.append("ACT=9|Other way: Instant Flash (F6 at POST)|")
        case .gigabyteUefi:
            let script = e.script ?? "f.nsh"
            let tool = "SPI_UPD\\AfuEfix64.efi"
            if !has("SPI_UPD/AfuEfix64.efi"), !needsGigabyteTool(pkg, script: script) {
                plan.warnings.append("\(sel.catalog.board): \(script) needs \(tool); StickFlash copies the template's AMI AfuEfix64 there. Gigabyte's own AFU is preferred if you have it.")
                plan.copies.append(CopyItem(source: URL(fileURLWithPath: "/TOOLS/AFUEFI/AfuEfix64.efi"),
                                            dest: "\(dir)/SPI_UPD/AfuEfix64.efi", fromStick: true))
            }
            let noTool = needsGigabyteTool(pkg, script: script)
            lines.append(noTool ? "NOTE=Can't flash from here: \(script) needs Gigabyte's own AfuEfix64 tool."
                                : "NOTE=Gigabyte \(script) runs the vendor flash. If it errors, use the BMC web UI instead.")
            if noTool { lines.append("NOTE=Update the BIOS from the BMC web UI instead (RBU/image.RBU).") }
            lines.append("ACT=0|Back up current BIOS to \\BACKUP  (AFU /O)|\(afuEFI) {BACKUP} /O")
            if noTool {
                plan.warnings.append("\(sel.catalog.board): \(gigabyteToolText(script)) The menu only offers the backup.")
                break
            }
            let cpu = has("f_GtoT.nsh") && script.lowercased() == "f.nsh" ? "Full wipe, EPYC 9005 only" : "Flash BIOS, full wipe"
            lines.append("ACT=2|\(cpu)  (Gigabyte \(script))|\(script)")
        case .msiAfuefi:
            lines.append("NOTE=MSI ships no flash script, so this menu uses AMI's tool with StickFlash's own options. MSI's own way is the BMC web UI.")
            if let notes = e.notes { lines.append("NOTE=\(notes)") }
            lines.append("ACT=0|Back up current BIOS to \\BACKUP  (AFUEFI /O)|\(afuEFI) {BACKUP} /O")
            lines.append("ACT=2|Flash BIOS, full wipe  (AFUEFI /P /B /N /K /L)|\(afuEFI) \(dosImage) /P /B /N /K /L")
        case .unknown:
            lines.append("NOTE=No flash recipe set for this board in StickFlash.")
            lines.append("ACT=9|Flash by hand: see the vendor readme in this folder|")
            plan.warnings.append("\(sel.catalog.board): no recipe, the menu only shows an info entry.")
        }
        return lines.joined(separator: "\n") + "\n"
    }

    /// The menu's warning for a vendor script: 3 when it also rewrites the Intel ME, otherwise 2, a full wipe.
    static func wipeLevel(_ script: URL) -> Int {
        let text = (LibraryScanner.scriptText(script) ?? "").uppercased()
        return text.range(of: #"AFU\S*\s.*\s/MER?\b"#, options: .regularExpression) != nil ? 3 : 2
    }

    /// Supermicro's newer script hands the BIOS to the BMC and wants its login. StickFlash never puts a password on a stick.
    public static func needsBMCLogin(_ package: URL) -> Bool {
        (LibraryScanner.scriptText(package.appendingPathComponent("flash.nsh")) ?? "").lowercased().contains("<bmc username>")
    }

    /// Gigabyte's /FAB option only exists in its own AfuEfix64; AMI's, which StickFlash would put in its place,
    /// just prints its help screen. True when the script needs it and the package doesn't have it.
    public static func needsGigabyteTool(_ package: URL, script: String) -> Bool {
        !FileManager.default.fileExists(atPath: package.appendingPathComponent("SPI_UPD/AfuEfix64.efi").path)
            && (LibraryScanner.scriptText(package.appendingPathComponent(script)) ?? "").uppercased().contains(" /FAB")
    }

    static func gigabyteToolText(_ script: String) -> String {
        "\(script) needs Gigabyte's own AfuEfix64.efi, and the download doesn't include it. Update the BIOS from the BMC web UI (RBU/image.RBU), or put Gigabyte's tool in SPI_UPD."
    }

    /// The first bypass script that any of `commands` runs, matched by file name as a whole token.
    static func bypassScript(in commands: [String], bypass: [String]) -> String? {
        let names = Set(bypass.map { ($0 as NSString).lastPathComponent.lowercased() })
        guard !names.isEmpty else { return nil }
        for command in commands {
            let tokens = command.lowercased().split(whereSeparator: { " \t^\\/\"".contains($0) })
            if let t = tokens.first(where: { names.contains(String($0)) }) { return String(t) }
        }
        return nil
    }

    static func listPackage(_ pkg: URL) -> [URL] {
        guard let walker = FileManager.default.enumerator(at: pkg, includingPropertiesForKeys: [.isDirectoryKey],
                                                          options: [.skipsHiddenFiles]) else { return [] }
        var out: [URL] = []
        for case let url as URL in walker {
            let lower = url.lastPathComponent.lowercased()
            if (try? url.resourceValues(forKeys: [.isDirectoryKey]).isDirectory) == true {
                if LibraryScanner.skipNames.contains(lower) || LibraryScanner.isSkippedFolder(url.lastPathComponent) {
                    walker.skipDescendants()
                }
                continue
            }
            if LibraryScanner.skipNames.contains(lower) || skipExtensions.contains(url.pathExtension.lowercased())
                || lower == BoardCatalog.fileName { continue }
            out.append(url.standardizedFileURL)
        }
        return out.sorted { $0.path < $1.path }
    }
}
