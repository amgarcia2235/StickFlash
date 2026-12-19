import Foundation

/// Boots a planned stick in an emulated server (QEMU) and walks it up to the point where it would touch
/// real flash hardware. The emulator has no BIOS chip AFU knows, so the backup and the flash both stop there:
/// that proves the stick boots, its screens and scripts work, both tools start with options they accept, and
/// auto-flash doesn't flash without a backup.
/// What it can't prove: that a real server boots the stick, or that the flash itself works.
public struct BootCheck: Sendable {
    public var name: String
    public var passed: Bool
    /// What was on screen, for a failed check.
    public var detail: String = ""
}

public struct BootTest {
    enum BackupVerdict { case reachedHardware, helpScreen, notFound }

    public struct Emulator: Sendable {
        var qemu: String
        var uefiFirmware: String
    }

    public static func findEmulator() throws -> Emulator {
        for prefix in ["/opt/homebrew", "/usr/local"] {
            let e = Emulator(qemu: prefix + "/bin/qemu-system-x86_64", uefiFirmware: prefix + "/share/qemu/edk2-x86_64-code.fd")
            if FileManager.default.isExecutableFile(atPath: e.qemu), FileManager.default.fileExists(atPath: e.uefiFirmware) { return e }
        }
        throw StickError.disk("The boot test needs QEMU. Install it with: brew install qemu")
    }

    /// Writes `plan` to a temporary disk image (never a real disk), then boots it once per board.
    /// `madeISO` is tried instead of making a new one, to check an ISO from the Windows app.
    public static func run(_ plan: StickPlan, _ selections: [StickSelection], madeISO: URL? = nil, log: @escaping @Sendable (String) -> Void,
                           result: (BootCheck) -> Void) throws {
        let emulator = try findEmulator()
        let fm = FileManager.default
        let dir = fm.temporaryDirectory.appendingPathComponent("stickflash-boot-\(UUID().uuidString)")
        try fm.createDirectory(at: dir, withIntermediateDirectories: true)
        defer { try? fm.removeItem(at: dir) }

        let stick = dir.appendingPathComponent("stick.img")
        if plan.mode == .iso {
            if let madeISO { try fm.copyItem(at: madeISO, to: stick) } else { _ = try ISOWriter().write(plan, to: stick, events: { _ in }) }
            log("Test ISO ready, \(ByteCountFormatter.string(fromByteCount: Int64(ISOWriter.size(stick)), countStyle: .decimal)).")
        } else {
            try write(plan, to: stick, log: log)
        }
        for sel in selections {
            try Task.checkCancellation()
            let work = dir.appendingPathComponent("work.img")
            try? fm.removeItem(at: work)
            try fm.copyItem(at: stick, to: work)
            let boot: BootMode = sel.entry.boot == .legacy ? .legacy : .uefi
            log("Booting as \(sel.catalog.displayName) (\(boot == .legacy ? "legacy" : "UEFI"))…")
            func start() throws -> Machine {
                try Machine(emulator, image: work, disc: plan.mode == .iso, boot: boot, board: sel.catalog.smbiosMatch.first ?? sel.catalog.board, dir: dir)
            }
            let machine = try start()
            defer { machine.stop() }
            if plan.mode == .auto {
                try checkAuto(machine, sel, image: work, result: result)
                try Task.checkCancellation()
                try pretendBackup(on: work, boot: boot)
                let second = try start()
                defer { second.stop() }
                try checkAutoFlash(second, sel, image: work, result: result)
            } else if plan.mode == .iso {
                checkISO(machine, sel, result: result)
            } else {
                checkMenu(machine, sel, plan: plan, result: result)
                machine.stop()
                // A restart for each flash entry: in UEFI the AMI tool leaves the emulator's keyboard dead.
                for (key, label) in flashKeys(inMenu: menu(of: sel, in: plan)) {
                    try Task.checkCancellation()
                    let next = try start()
                    defer { next.stop() }
                    checkMenuFlash(next, sel, key: key, label: label, result: result)
                }
            }
        }
    }

    // MARK: The walk-through

    private static func checkAuto(_ m: Machine, _ sel: StickSelection, image: URL, result: (BootCheck) -> Void) throws {
        let board = sel.catalog.displayName
        func check(_ name: String, _ ok: Bool) { result(BootCheck(name: "\(board): \(name)", passed: ok, detail: ok ? "" : m.screen())) }

        let ready = m.wait { $0.contains("key to back up and flash") }
        check("boots to the auto-flash screen", ready)
        guard ready else { return }
        check("says what it flashes next to the prompt", m.screen().contains("This stick flashes: \(sel.catalog.vendor.rawValue) \(board)"))

        m.mark()
        m.press("spc")
        _ = m.wait { backupVerdict($0) != nil }
        check("backup tool runs", backupVerdict(m.textSinceMark()) == .reachedHardware)
        let stopped = m.wait { $0.contains("BACKUP FAILED") }
        check("stops when the backup fails", stopped)
        m.stop()

        let files = try readStick(image, ["RESULT.TXT", "DONE.TXT"])
        let log = files["RESULT.TXT"] ?? ""
        result(BootCheck(name: "\(board): RESULT.TXT says nothing was flashed",
                         passed: log.contains("BACKUP FAILED - nothing was flashed") && files["DONE.TXT"] == nil,
                         detail: "RESULT.TXT: \(log.isEmpty ? "missing" : log)"))
    }

    /// The second start of the same stick, with the backup step faked, so the flash step runs for real.
    private static func checkAutoFlash(_ m: Machine, _ sel: StickSelection, image: URL, result: (BootCheck) -> Void) throws {
        let board = sel.catalog.displayName
        func step(_ name: String, _ ok: Bool) -> Bool {
            result(BootCheck(name: "\(board): \(name)", passed: ok, detail: ok ? "" : m.screen()))
            return ok
        }
        guard step("says it has been run before", m.wait { $0.contains("This stick has been run before") && $0.contains("Only go on to flash") }) else { return }
        m.mark(); m.press("spc")
        guard step("asks again before flashing", m.wait { $0.contains("key to back up and flash") }) else { return }
        m.mark(); m.press("spc")
        _ = step("flash tool runs after a backup", flashStarts(m))
        m.stop()
        let log = try readStick(image, ["RESULT.TXT"])["RESULT.TXT"] ?? ""
        _ = step("RESULT.TXT records the backup, then the flash", log.contains("BACKUP OK \\BACKUP\\") && log.contains("FLASH STARTED"))
    }

    /// Waits for the flash tool, then for the rest of the script, since some scripts call it more than once.
    private static func flashStarts(_ m: Machine) -> Bool {
        guard m.wait(timeout: 150, { flashVerdict($0) != nil }) else { return false }
        _ = m.wait(timeout: 12) { $0.contains("===== Done") || $0.contains("Read the messages above.") || $0.contains("FINISHED ====") || $0.contains("FLASH FAILED") }
        return flashVerdict(m.textSinceMark()) == .reachedHardware
    }

    /// Swaps the backup command in the auto-flash script for one that just makes a file.
    private static func pretendBackup(on image: URL, boot: BootMode) throws {
        let at = try DiskImage.attach(image, ["-nobrowse", "-mountrandom", image.deletingLastPathComponent().path])
        defer { DiskImage.detach(at.disk) }
        guard let file = at.mount?.appendingPathComponent(boot == .legacy ? "AUTOEXEC.BAT" : "STARTUP.NSH") else {
            throw StickError.disk("The test stick did not mount between runs.")
        }
        let text = try String(contentsOf: file, encoding: .utf8)
        let lines = text.components(separatedBy: "\r\n").map { $0.hasSuffix(" %BK% /O") ? (boot == .legacy ? "ECHO TEST > %BK%" : "echo TEST >a %BK%") : $0 }
        let changed = lines.joined(separator: "\r\n")
        guard changed != text else { throw StickError.disk("The auto-flash script has no backup step.") }
        try Data(changed.utf8).write(to: file)
    }

    /// There is no backup step to stop at, so this starts the flash itself: the emulator has no BIOS chip to write to.
    private static func checkISO(_ m: Machine, _ sel: StickSelection, result: (BootCheck) -> Void) {
        let board = sel.catalog.displayName
        func step(_ name: String, _ ok: Bool) -> Bool {
            result(BootCheck(name: "\(board): \(name)", passed: ok, detail: ok ? "" : m.screen()))
            return ok
        }
        let package = sel.folder.appendingPathComponent(sel.entry.path)
        if sel.entry.recipe == .supermicroUefi, StickPlanner.needsBMCLogin(package) {
            guard step("boots and shows what to type", m.wait { $0.contains("BMC-PASSWORD") }) else { return }
            m.mark()
            m.type("flash.nsh")
            _ = step("the vendor script runs from the ISO", m.wait { $0.contains("Usage: flash.nsh") })
            return
        }
        guard step("boots from a virtual CD", m.wait { $0.contains("Press any key to continue. Ctrl+C") || $0.contains("Press q to cancel") }) else { return }
        _ = step("says what it flashes and that there's no backup", m.screen().contains("This ISO flashes: \(sel.catalog.vendor.rawValue) \(board)") && m.screen().contains("NO BACKUP"))
        m.mark(); m.press("spc")
        guard step("asks a second time", m.wait { $0.contains("Last chance") && ($0.contains("Press any key") || $0.contains("'q' to quit")) }) else { return }
        m.mark(); m.press("spc")
        _ = step("flash tool runs and nothing needs to write to the ISO", flashStarts(m))
    }

    static func flashVerdict(_ text: String) -> BackupVerdict? {
        let t = text.lowercased()
        if ["write protect", "write-protect", "(a)bort", "abort,", "file not found", "access denied"].contains(where: t.contains) { return .notFound }
        return backupVerdict(text)
    }

    private static func menu(of sel: StickSelection, in plan: StickPlan) -> String {
        let place = StickPlanner.menuPath(sel)
        return plan.generated.first { $0.dest == place }?.text ?? ""
    }

    private static func checkMenuFlash(_ m: Machine, _ sel: StickSelection, key: String, label: String, result: (BootCheck) -> Void) {
        func report(_ ok: Bool) { result(BootCheck(name: "\(sel.catalog.displayName): “\(label)” starts", passed: ok, detail: ok ? "" : m.screen())) }
        guard m.wait({ $0.contains("<< this board") }) else { return report(false) }
        m.mark(); m.press("ret")
        guard m.wait({ $0.contains("SELECT BIOS VERSION") }) else { return report(false) }
        m.mark(); m.press("ret")
        guard m.wait({ $0.contains("SELECT ACTION") }) else { return report(false) }
        m.mark(); m.press(key)
        guard m.wait({ $0.contains("Press Y to start") }) else { return report(false) }
        m.press("y")
        guard m.wait({ $0.contains("Press Y again") }) else { return report(false) }
        m.mark(); m.press("y")
        report(flashStarts(m))
    }

    private static func checkMenu(_ m: Machine, _ sel: StickSelection, plan: StickPlan, result: (BootCheck) -> Void) {
        let board = sel.catalog.displayName
        func step(_ name: String, _ ok: Bool) -> Bool {
            result(BootCheck(name: "\(board): \(name)", passed: ok, detail: ok ? "" : m.screen()))
            return ok
        }
        guard step("boots to the menu", m.wait { $0.contains("SELECT MOTHERBOARD") }) else { return }
        // The menu starts on the board the server reports, so Enter picks it.
        guard step("menu recognizes the board", m.wait(timeout: 5) { $0.contains("<< this board") }) else { return }
        m.mark(); m.press("ret")
        guard step("opens the board", m.wait { $0.contains("SELECT BIOS VERSION") && $0.contains("BIOS \(sel.entry.version)") }) else { return }
        m.mark(); m.press("ret")
        guard step("lists the actions", m.wait { $0.contains("SELECT ACTION") }) else { return }

        let menu = menu(of: sel, in: plan)
        if let info = actionKeys(inMenu: menu, level: "9").first, menu.contains("NOTE=") {
            // The menu program drops notes it has no room for, without saying so.
            func words(_ s: String) -> String { s.split(whereSeparator: \.isWhitespace).joined() }
            m.mark(); m.press(info)
            _ = m.wait(timeout: 10) { $0.contains("Any key = back") }
            let shown = words(m.textSinceMark())
            _ = step("shows every note", menu.split(separator: "\n").filter { $0.hasPrefix("NOTE=") }.allSatisfy { shown.contains(words(String($0.dropFirst(5)))) })
            m.mark(); m.press("spc")
            guard step("goes back to the actions", m.wait { $0.contains("SELECT ACTION") }) else { return }
        }
        guard let key = backupKey(inMenu: menu) else {
            _ = step("has a backup entry", false)
            return
        }
        m.mark(); m.press(key)
        guard step("backup asks first", m.wait { $0.contains("Back up current BIOS") && $0.contains("Press Y to start") }) else { return }
        m.mark(); m.press("y")
        _ = m.wait { backupVerdict($0) != nil }
        _ = step("backup tool runs", backupVerdict(m.textSinceMark()) == .reachedHardware)
    }

    /// What the AMI tool did: "reached hardware" is the pass, it got as far as reading the BIOS chip.
    static func backupVerdict(_ text: String) -> BackupVerdict? {
        if text.contains("Usage: AFU") || text.contains("Usage: Afu") { return .helpScreen }
        if text.contains("Bad command or filename") || text.contains("is not recognized as an") { return .notFound }
        if text.contains("Error: Problem getting flash information") || text.contains("Error: Get block size error") { return .reachedHardware }
        return nil
    }

    /// The menu numbers its actions from 1 in file order; backup is the level 0 one.
    static func backupKey(inMenu menu: String) -> String? { actionKeys(inMenu: menu, level: "0").first }

    static func actionKeys(inMenu menu: String, level: String) -> [String] {
        menu.split(separator: "\n").filter { $0.hasPrefix("ACT=") }.enumerated()
            .filter { $1.hasPrefix("ACT=\(level)|") && $0 < 9 }.map { String($0.offset + 1) }
    }

    /// The BIOS flash entries (level 2 and 3) with their labels.
    static func flashKeys(inMenu menu: String) -> [(key: String, label: String)] {
        menu.split(separator: "\n").filter { $0.hasPrefix("ACT=") }.enumerated().compactMap { i, line in
            let parts = line.split(separator: "|", omittingEmptySubsequences: false)
            guard ["ACT=2", "ACT=3"].contains(parts[0]), parts.count > 1, i < 9 else { return nil }
            return (String(i + 1), String(parts[1]))
        }
    }

    // MARK: Disk images

    private static func write(_ plan: StickPlan, to image: URL, log: @escaping @Sendable (String) -> Void) throws {
        let fm = FileManager.default
        let template = (try fm.attributesOfItem(atPath: StickTemplate.defaultURL.path)[.size] as? NSNumber)?.uint64Value ?? 0
        fm.createFile(atPath: image.path, contents: nil)
        let h = try FileHandle(forWritingTo: image)
        try h.truncate(atOffset: template + (64 << 20))
        try h.close()
        let disk = try DiskImage.attach(image, ["-nomount"]).disk
        defer { DiskImage.detach(disk) }
        let report = try StickWriter(allowDiskImage: true, eject: false).write(plan, to: disk, log: { _ in })
        log("Test stick written to a temporary image, \(report.filesVerified) files verified.")
    }

    private static func readStick(_ image: URL, _ names: [String]) throws -> [String: String] {
        let at = try DiskImage.attach(image, ["-readonly", "-nobrowse", "-mountrandom", image.deletingLastPathComponent().path])
        defer { DiskImage.detach(at.disk) }
        guard let root = at.mount else { throw StickError.disk("The test stick did not mount after the run.") }
        var out: [String: String] = [:]
        for n in names {
            if let d = try? Data(contentsOf: root.appendingPathComponent(n)) { out[n] = String(decoding: d, as: UTF8.self) }
        }
        return out
    }

    // MARK: The emulated server

    /// One QEMU run. It has no network and only sees the temporary image.
    private final class Machine {
        private let process = Process()
        private let monitor = Pipe()
        private let boot: BootMode
        private let serial: URL
        private let memory: URL
        private var markOffset = 0

        init(_ e: Emulator, image: URL, disc: Bool, boot: BootMode, board: String, dir: URL) throws {
            self.boot = boot
            serial = dir.appendingPathComponent("serial.txt")
            memory = dir.appendingPathComponent("screen.bin")
            try? FileManager.default.removeItem(at: serial)
            // QEMU reads a comma as the next option; doubled commas are literal.
            let name = board.replacingOccurrences(of: ",", with: ",,")
            var args = ["-M", "q35", "-cpu", "max", "-m", "1024", "-display", "none", "-nic", "none",
                        "-monitor", "stdio", "-serial", "file:\(serial.path)",
                        "-drive", "if=none,id=stick,format=raw,file=\(image.path)" + (disc ? ",media=cdrom,readonly=on" : ""),
                        "-device", "qemu-xhci", "-device", "usb-storage,drive=stick,removable=on,bootindex=0",
                        "-smbios", "type=2,manufacturer=StickFlash test,product=\(name)"]
            if boot == .uefi { args += ["-drive", "if=pflash,format=raw,readonly=on,file=\(e.uefiFirmware)"] }
            process.executableURL = URL(fileURLWithPath: e.qemu)
            process.arguments = args
            process.standardInput = monitor
            process.standardOutput = FileHandle.nullDevice
            process.standardError = FileHandle.nullDevice
            try process.run()
        }

        func stop() {
            guard process.isRunning else { return }
            process.terminate()
            process.waitUntilExit()
        }

        private func send(_ command: String) {
            guard process.isRunning else { return }
            try? monitor.fileHandleForWriting.write(contentsOf: Data((command + "\n").utf8))
        }

        func press(_ key: String) { send("sendkey \(key)") }

        func type(_ text: String) {
            for c in text { press(c == "." ? "dot" : String(c)); Thread.sleep(forTimeInterval: 0.1) }
            press("ret")
        }

        /// Text printed after this point is what `textSinceMark` returns (UEFI; DOS always shows the live screen).
        func mark() { markOffset = serialData().count }

        private func serialData() -> Data { (try? Data(contentsOf: serial)) ?? Data() }

        func textSinceMark() -> String {
            boot == .legacy ? screen() : BootScreen.consoleText(serialData().dropFirst(markOffset))
        }

        /// What a person would see now. For UEFI, the last screenful the console printed.
        func screen() -> String {
            if boot == .uefi {
                return BootScreen.consoleText(serialData()).components(separatedBy: "\n").suffix(25).joined(separator: "\n")
            }
            try? FileManager.default.removeItem(at: memory)
            send("pmemsave 0xb8000 4000 \"\(memory.path)\"")
            for _ in 0..<20 {
                Thread.sleep(forTimeInterval: 0.05)
                if let d = try? Data(contentsOf: memory), d.count == 4000 { return BootScreen.dosText(d) }
            }
            return ""
        }

        func wait(timeout: TimeInterval = 90, _ done: (String) -> Bool) -> Bool {
            let deadline = Date().addingTimeInterval(timeout)
            while Date() < deadline, process.isRunning, !Task.isCancelled {
                if done(textSinceMark()) {
                    Thread.sleep(forTimeInterval: 0.5)   // let the program get to its key prompt
                    return true
                }
                Thread.sleep(forTimeInterval: 0.3)
            }
            return false
        }
    }
}

/// Turns what the emulator shows into plain text.
enum BootScreen {
    /// DOS text mode: 80x25 cells, each a character byte and a color byte.
    static func dosText(_ memory: Data) -> String {
        let bytes = [UInt8](memory)
        return stride(from: 0, to: min(bytes.count, 4000), by: 160).map { row in
            let line = stride(from: row, to: min(row + 160, bytes.count), by: 2).map { i -> Character in
                (32...126).contains(bytes[i]) ? Character(UnicodeScalar(bytes[i])) : " "
            }
            return String(String(line).reversed().drop { $0 == " " }.reversed())
        }.joined(separator: "\n")
    }

    /// The UEFI console as sent to the serial port: cursor moves become line breaks, colors are dropped.
    static func consoleText(_ data: Data) -> String {
        String(decoding: data, as: UTF8.self)
            .replacingOccurrences(of: "\r", with: "")
            .replacingOccurrences(of: "\u{1B}\\[[0-9;]*H", with: "\n", options: .regularExpression)
            .replacingOccurrences(of: "\u{1B}\\[[0-9;?=]*[A-Za-z]", with: "", options: .regularExpression)
    }
}
