import Foundation
import StickFlashCore

// stickflash-cli scan [--json] [--library DIR]
// stickflash-cli disks
// stickflash-cli template NY1-IMAGE
// stickflash-cli format --device diskN [--boot none|freedos|shell|FILE] [--fs fat32|exfat] [--gpt] [--name NAME] [--allow-disk-image]
// stickflash-cli plan  [--mode menu|single|auto] BOARD[@VERSION]...
// stickflash-cli write --device diskN [--mode menu|single|auto] [--allow-disk-image] [--no-eject] BOARD[@VERSION]...
// stickflash-cli boottest [--mode menu|single|auto] BOARD[@VERSION]...
// stickflash-cli iso --out FOLDER BOARD[@VERSION]...
// scan, disks, plan are read-only. boottest uses a temporary disk image and an emulator (QEMU). template writes only its own copy. write and format ERASE the device.

let usage = """
usage:
  stickflash-cli scan [--json] [--library DIR]
  stickflash-cli disks
  stickflash-cli template NY1-IMAGE
  stickflash-cli format --device diskN [--boot none|freedos|shell|FILE.iso] [--fs fat32|exfat] [--gpt] [--name NAME]
  stickflash-cli plan  [--mode menu|single|auto|iso] [--show FILE] BOARD[@VERSION]...
  stickflash-cli write --device diskN [--mode menu|single|auto] [--allow-disk-image] [--no-eject] BOARD[@VERSION]...
  stickflash-cli boottest [--mode menu|single|auto|iso] [--file ISO] BOARD[@VERSION]...
  stickflash-cli iso --out FOLDER BOARD[@VERSION]...      (one iKVM ISO per board)
"""

var args = Array(CommandLine.arguments.dropFirst())
guard !args.isEmpty else { print(usage); exit(2) }
let command = args.removeFirst()

func option(_ name: String) -> String? {
    guard let i = args.firstIndex(of: name), i + 1 < args.count else { return nil }
    let v = args[i + 1]
    args.removeSubrange(i...i + 1)
    return v
}
func flag(_ name: String) -> Bool {
    guard let i = args.firstIndex(of: name) else { return false }
    args.remove(at: i)
    return true
}
func fail(_ message: String) -> Never {
    FileHandle.standardError.write(Data((message + "\n").utf8))
    exit(1)
}

let libraryPath = option("--library") ?? (NSHomeDirectory() + "/Documents/Work/Firmware")
let root = URL(fileURLWithPath: (libraryPath as NSString).expandingTildeInPath)

func selections(_ names: [String]) throws -> [StickSelection] {
    let results = try LibraryScanner(root: root).scan()
    return try names.map { spec in
        let parts = spec.split(separator: "@", maxSplits: 1).map(String.init)
        let want = parts[0].lowercased()
        // A board can have several folders, one per BIOS version.
        let boards = results.filter { r in ([r.catalog.board] + r.catalog.aliases).contains { $0.lowercased() == want } }
        guard !boards.isEmpty else { throw StickError.disk("No board named \(parts[0]) in \(root.path)") }
        let version = parts.count > 1 ? parts[1].lowercased() : nil
        let found = boards.lazy.compactMap { r in
            r.catalog.bios.first { version == nil || $0.version.lowercased() == version }.map { (r, $0) }
        }.first
        guard let (r, e) = found else { throw StickError.disk("\(parts[0]) has no BIOS \(parts.count > 1 ? parts[1] : "")") }
        return StickSelection(folder: r.folder, catalog: r.catalog, entry: e)
    }
}

func printPlan(_ plan: StickPlan) {
    print("Mode: \(plan.mode.rawValue) · \(plan.copies.count) files · \(ByteCountFormatter.string(fromByteCount: plan.totalBytes, countStyle: .decimal))")
    plan.boards.forEach { print("  board: \($0)") }
    plan.copies.forEach { print("  copy  \($0.dest)\($0.fromStick ? "  (from template)" : "")") }
    plan.generated.forEach { g in
        print("  make  \(g.dest)")
        if g.dest.hasSuffix("MENU.TXT") { g.text.split(separator: "\n").forEach { print("          \($0)") } }
    }
    plan.warnings.forEach { print("  ! \($0)") }
    plan.blockers.forEach { print("  ✖ \($0)") }
}

do {
    switch command {
    case "scan":
        let json = flag("--json")
        let results = try LibraryScanner(root: root).scan()
        for r in results {
            if json {
                print("== \(r.folder.lastPathComponent)")
                print(String(decoding: try CatalogStore.encode(r.catalog), as: UTF8.self))
                continue
            }
            print("\n\(r.catalog.vendor.rawValue) · \(r.catalog.displayName)  [\(r.isSaved ? "saved" : "draft")]")
            for b in r.catalog.bios {
                var line = "  BIOS \(b.version)  \(b.recipe.displayName)  boot=\(b.boot.rawValue)  \(b.path)/\(b.image)"
                if let extra = b.extraImages { line += " +\(extra.joined(separator: ","))" }
                print(line)
                if let cmd = b.command { print("    cmd: \(cmd)") }
                if b.imageMissing(in: r.folder) { print("    the BIOS image isn't in the folder") }
            }
            for b in r.catalog.bmc {
                print("  BMC \(b.version): " + (b.onStick ? "on the stick (\(b.script ?? "") + \(b.tool ?? ""))" : (b.note ?? "BMC web UI")))
            }
            for w in r.warnings { print("  ! \(w)") }
        }
        if !json { print("\n\(results.count) boards") }

    case "disks":
        let disks = try Disks.listExternal()
        if disks.isEmpty { print("No external USB disks found.") }
        disks.forEach { print("\($0.identifier)  \($0.title)  bus=\($0.busProtocol)  \($0.contentsText)") }

    case "format":
        guard let device = option("--device") else { fail("format needs --device diskN (see: stickflash-cli disks)") }
        var options = FormatOptions(scheme: flag("--gpt") ? .gpt : .mbr, name: option("--name") ?? "USB STICK")
        switch option("--boot") ?? "none" {
        case "none": break
        case "freedos": options.boot = .freedos
        case "shell": options.boot = .uefiShell
        case let file: options.boot = .image(URL(fileURLWithPath: (file as NSString).expandingTildeInPath))
        }
        if let fs = option("--fs") {
            guard let f = FormatOptions.FileSystem.allCases.first(where: { $0.rawValue.lowercased() == fs.lowercased() }) else { fail("--fs is fat32 or exfat") }
            options.fileSystem = f
        }
        guard options == options.checked else { fail("These choices don't go together, or the name isn't 1-11 capitals and digits.") }
        let target = try Disks.info(device)
        print("Erasing /dev/\(device): \(target.displayName), \(target.sizeText). \(target.contentsText)")
        let report = try StickFormatter(allowDiskImage: flag("--allow-disk-image"))
            .format(device, options, expecting: target) { if $0.isMilestone { print("» \($0.message)") } }
        print("Done: \(report.disk.displayName). \(report.disk.contentsText)")

    case "template":
        guard let src = args.first else { fail(usage) }
        try StickTemplate.build(from: URL(fileURLWithPath: (src as NSString).expandingTildeInPath)) { print($0) }

    case "plan", "write":
        let modeName = option("--mode") ?? "menu"
        let mode: StickMode = modeName == "auto" ? .auto : modeName == "iso" && command == "plan" ? .iso : ["single", "files"].contains(modeName) ? .single : .menu
        let device = option("--device")
        let show = command == "plan" ? option("--show") : nil
        let allowImage = flag("--allow-disk-image"), noEject = flag("--no-eject")
        let plan = StickPlanner.plan(try selections(args), mode: mode)
        if let show {
            // Print generated files in full, to review exactly what a stick would run.
            for g in plan.generated where g.dest.lowercased().hasSuffix(show.lowercased()) { print("=== \(g.dest)\n\(g.text)") }
            break
        }
        printPlan(plan)
        guard command == "write" else { break }
        guard let device else { fail("write needs --device diskN (see: stickflash-cli disks)") }
        let target = try Disks.info(device)
        print("Erasing /dev/\(device): \(target.displayName), \(target.sizeText). \(target.contentsText)")
        let report = try StickWriter(allowDiskImage: allowImage, eject: !noEject)
            .write(plan, to: device, expecting: target) { print("» \($0)") }
        print("Done: \(report.filesVerified) files verified on /dev/\(report.disk.identifier).")

    case "boottest":
        let modeName = option("--mode") ?? "menu"
        let mode: StickMode = modeName == "auto" ? .auto : modeName == "iso" ? .iso : modeName == "single" ? .single : .menu
        let madeISO = option("--file").map { URL(fileURLWithPath: $0) }
        let picks = try selections(args)
        let plan = StickPlanner.plan(picks, mode: mode)
        plan.warnings.forEach { print("  ! \($0)") }
        guard plan.blockers.isEmpty else { throw StickError.blocked(plan.blockers) }
        var failed = 0, total = 0
        try BootTest.run(plan, picks, madeISO: madeISO, log: { print("» \($0)") }) { check in
            total += 1
            if !check.passed { failed += 1 }
            print("  \(check.passed ? "✔" : "✖") \(check.name)")
            if !check.passed { check.detail.split(separator: "\n").forEach { print("      | \($0)") } }
            fflush(stdout)
        }
        print(failed == 0 ? "Boot test passed: \(total) checks." : "BOOT TEST FAILED: \(failed) of \(total) checks.")
        print("The emulator has no real BIOS chip, so nothing was flashed. Try one server of each kind before relying on the stick.")
        if failed > 0 { exit(1) }

    case "iso":
        guard let out = option("--out"), !args.isEmpty else { fail(usage) }
        let folder = URL(fileURLWithPath: (out as NSString).expandingTildeInPath)
        var failed = 0
        for pick in try selections(args) {
            let plan = StickPlanner.plan([pick], mode: .iso)
            print(plan.boards.joined())
            plan.warnings.forEach { print("  ! \($0)") }
            do {
                let file = folder.appendingPathComponent(ISOWriter.fileName(pick))
                guard !FileManager.default.fileExists(atPath: file.path) else { throw StickError.disk("\(file.path) already exists.") }
                let report = try ISOWriter().write(plan, to: file, events: { _ in })
                print("  ✔ \(file.path): \(report.filesVerified) files verified")
            } catch { failed += 1; print("  ✖ \(error.localizedDescription)") }
        }
        if failed > 0 { exit(1) }

    default:
        print(usage); exit(2)
    }
} catch {
    fail("✖ \(error.localizedDescription)")
}
