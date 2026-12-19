import Foundation

/// The reusable boot image: the NY1 stick with its board folders emptied.
public enum StickTemplate {
    public static var defaultURL: URL {
        FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
            .appendingPathComponent("StickFlash/template.img")
    }

    /// What a stick has to hold at least; 0 until the template is built.
    public static var size: Int64 {
        ((try? FileManager.default.attributesOfItem(atPath: defaultURL.path))?[.size] as? NSNumber)?.int64Value ?? 0
    }

    public static var exists: Bool { FileManager.default.fileExists(atPath: defaultURL.path) }

    /// Copies the NY1 image (the original is never opened for writing), then empties FW, UEFI and BACKUP.
    public static func build(from source: URL, to dest: URL = defaultURL, log: (String) -> Void = { _ in }) throws {
        let fm = FileManager.default
        try fm.createDirectory(at: dest.deletingLastPathComponent(), withIntermediateDirectories: true)
        let tmp = dest.appendingPathExtension("tmp")
        try? fm.removeItem(at: tmp)
        log("Copying \(source.lastPathComponent)…")
        try fm.copyItem(at: source, to: tmp)

        let attach = try Shell.run("/usr/bin/hdiutil", ["attach", "-nobrowse", "-noverify", "-owners", "on",
                                                        "-imagekey", "diskimage-class=CRawDiskImage", tmp.path])
        guard attach.status == 0, let dev = attach.out.split(separator: "\n").first?.split(separator: "\t").first
            .map({ String($0).trimmingCharacters(in: .whitespaces) }) else {
            throw StickError.template("Could not attach the image copy: \(attach.err)")
        }
        defer { _ = try? Shell.run("/usr/bin/hdiutil", ["detach", dev, "-quiet"]) }
        let id = (dev as NSString).lastPathComponent
        let root = try Disks.mountPoint(of: id)

        for needed in ["EFI/BOOT/BOOTX64.EFI", "EFI/FWMENU/FWMENU.EFI", "FWMENU.EXE", "KERNEL.SYS",
                       "TOOLS/AFUEFI/AfuEfix64.efi", "TOOLS/AFUDOS.EXE", "STARTUP.NSH", "MENU.BAT"] {
            guard fm.fileExists(atPath: root.appendingPathComponent(needed).path) else {
                throw StickError.template("\(source.lastPathComponent) is not an NY1-style stick: \(needed) is missing.")
            }
        }
        for folder in ["FW", "UEFI", "BACKUP"] {
            let dir = root.appendingPathComponent(folder)
            for item in (try? fm.contentsOfDirectory(at: dir, includingPropertiesForKeys: nil)) ?? [] {
                try fm.removeItem(at: item)
            }
            log("Emptied \\\(folder)")
        }
        try? fm.removeItem(at: root.appendingPathComponent("README.TXT"))
        StickWriter.cleanMacFiles(root)
        _ = try Shell.run("/usr/bin/hdiutil", ["detach", dev, "-quiet"])
        try? fm.removeItem(at: dest)
        try fm.moveItem(at: tmp, to: dest)
        log("Template ready: \(dest.path)")
    }
}

public enum WritePhase: Int, CaseIterable, Sendable, Comparable {
    case checking, erasing, copying, verifying, finishing

    public static func < (a: Self, b: Self) -> Bool { a.rawValue < b.rawValue }

    public var title: String {
        switch self {
        case .checking: return "Check source files"
        case .erasing: return "Erase and write boot template"
        case .copying: return "Copy firmware and tools"
        case .verifying: return "Verify every file"
        case .finishing: return "Clean up and eject"
        }
    }
}

public struct WriteEvent: Sendable {
    public var phase: WritePhase
    public var message: String
    /// 0…1 within the phase; nil while a step can't report progress (the raw template write).
    public var fraction: Double?
    public var isMilestone: Bool
}

public struct WriteReport: Sendable {
    public var disk: DiskInfo
    public var filesVerified: Int
    public var bytesCopied: Int64
    public var ejected: Bool
}

/// Erases a disk and writes a planned stick. Every file is re-read and hash-checked before eject.
public struct StickWriter: Sendable {
    public var allowDiskImage = false
    public var eject = true
    public var template: URL = StickTemplate.defaultURL

    public init(allowDiskImage: Bool = false, eject: Bool = true) {
        self.allowDiskImage = allowDiskImage
        self.eject = eject
    }

    /// Convenience for the command line: plain log lines.
    public func write(_ plan: StickPlan, to identifier: String, expecting: DiskInfo? = nil,
                      log: @escaping @Sendable (String) -> Void) throws -> WriteReport {
        try write(plan, to: identifier, expecting: expecting, events: { event in
            if event.fraction == nil || event.isMilestone { log(event.message) }
        })
    }

    /// `expecting` is the disk the person confirmed. The write stops if `identifier` is no longer that
    /// device, at the start and again right before erasing.
    public func write(_ plan: StickPlan, to identifier: String, expecting: DiskInfo? = nil,
                      events: @escaping @Sendable (WriteEvent) -> Void) throws -> WriteReport {
        guard plan.blockers.isEmpty else { throw StickError.blocked(plan.blockers) }
        let fm = FileManager.default
        let disk = try Disks.info(identifier)
        if let expecting { try Self.requireSameDevice(disk, as: expecting) }
        func emit(_ phase: WritePhase, _ message: String, _ fraction: Double? = nil, milestone: Bool = false) {
            events(WriteEvent(phase: phase, message: message, fraction: fraction, isMilestone: milestone))
        }

        // 1. Hash every source before touching the disk.
        emit(.checking, "Checking \(plan.copies.count) source files…", milestone: true)
        var expected: [String: String] = [:]
        let sources = plan.copies.filter { !$0.fromStick }
        for (i, c) in sources.enumerated() {
            guard fm.fileExists(atPath: c.source.path) else { throw StickError.blocked(["Missing: \(c.source.path)"]) }
            expected[c.dest] = try Hashing.sha256(of: c.source)
            emit(.checking, "Checked \(c.source.lastPathComponent)", Double(i + 1) / Double(max(sources.count, 1)))
        }

        // 2. Erase and lay down the bootable template.
        let dev = "/dev/\(identifier)"
        guard fm.fileExists(atPath: template.path) else { throw StickError.template("No boot template yet: build it from the NY1 image first.") }
        let size = (try fm.attributesOfItem(atPath: template.path)[.size] as? NSNumber)?.int64Value ?? 0
        // Hashing the sources can take a while: look at the disk again now, in case the stick was swapped.
        let current = try Disks.info(identifier)
        try Self.requireSameDevice(current, as: disk)
        try Disks.checkWritable(current, minimumSize: max(size, plan.totalBytes), allowDiskImage: allowDiskImage)
        emit(.erasing, "Erasing \(disk.title) and writing the boot template (\(ByteCountFormatter.string(fromByteCount: size, countStyle: .decimal)))…", milestone: true)
        _ = try Shell.run("/usr/sbin/diskutil", ["unmountDisk", "force", dev])
        let raw = "/dev/r\(identifier)"
        let started = Date()
        if !fm.isWritableFile(atPath: raw) {
            emit(.erasing, "Waiting for your Mac password (macOS asks to open the stick)…", 0, milestone: true)
        }
        do {
            try RawDisk.write(image: template, to: raw) { written, total in
                let secs = max(Date().timeIntervalSince(started), 0.001)
                let rate = ByteCountFormatter.string(fromByteCount: Int64(Double(written) / secs), countStyle: .decimal)
                emit(.erasing, "Writing boot template: \(ByteCountFormatter.string(fromByteCount: written, countStyle: .decimal)) of \(ByteCountFormatter.string(fromByteCount: total, countStyle: .decimal)) (\(rate)/s)",
                     total > 0 ? Double(written) / Double(total) : nil)
            }
        } catch {
            // Put the stick back as it was: it was unmounted for the write.
            _ = try? Shell.run("/usr/sbin/diskutil", ["mountDisk", dev])
            throw error
        }
        let secs = Date().timeIntervalSince(started)
        emit(.erasing, "Boot template written in \(Int(secs.rounded())) s", 1, milestone: true)
        _ = try? Shell.run("/usr/sbin/diskutil", ["mountDisk", dev])
        var root = try Disks.mountPoint(of: identifier)
        emit(.erasing, "Template written, mounted at \(root.path)", 1, milestone: true)

        // 3. Copy files (no Mac metadata) and write generated files.
        emit(.copying, "Copying \(plan.copies.count) files…", 0, milestone: true)
        var bytes: Int64 = 0
        for (i, c) in plan.copies.enumerated() {
            let dest = root.appendingPathComponent(c.dest)
            try fm.createDirectory(at: dest.deletingLastPathComponent(), withIntermediateDirectories: true)
            let src = c.fromStick ? root.appendingPathComponent(c.source.path) : c.source
            if c.fromStick { expected[c.dest] = try Hashing.sha256(of: src) }
            // cp -X: no extended attributes, so FAT32 gets no ._ AppleDouble files; FAT can't take Mac metadata anyway.
            let r = try Shell.run("/bin/cp", ["-X", src.path, dest.path])
            guard r.status == 0 else { throw StickError.disk("Copy failed for \(c.dest): \(r.err)") }
            bytes += Int64((try? dest.resourceValues(forKeys: [.fileSizeKey]).fileSize) ?? 0)
            emit(.copying, "Copied \(c.dest)", Double(i + 1) / Double(max(plan.copies.count, 1)))
        }
        var generatedData: [String: Data] = [:]
        for g in plan.generated {
            let dest = root.appendingPathComponent(g.dest)
            try fm.createDirectory(at: dest.deletingLastPathComponent(), withIntermediateDirectories: true)
            try g.data.write(to: dest)
            generatedData[g.dest] = g.data
        }
        let manifest = Manifest(created: ISO8601DateFormatter().string(from: Date()), mode: plan.mode.rawValue,
                                boards: plan.boards, files: expected.sorted { $0.key < $1.key }.map { .init(path: $0.key, sha256: $0.value) })
        let enc = JSONEncoder()
        enc.outputFormatting = [.prettyPrinted, .sortedKeys, .withoutEscapingSlashes]
        let manifestData = try enc.encode(manifest)
        try manifestData.write(to: root.appendingPathComponent("STICKFLASH.JSON"))
        generatedData["STICKFLASH.JSON"] = manifestData
        _ = try? Shell.run("/bin/sync", [])

        // 4. Verify by reading everything back from the stick itself. Remounting drops what macOS
        //    cached while writing; without it the check would read the Mac's memory, not the stick.
        let total = expected.count + generatedData.count
        emit(.verifying, "Remounting the stick to read it back…", 0, milestone: true)
        root = try Disks.remount(identifier)
        emit(.verifying, "Verifying \(total) files on the stick…", 0, milestone: true)
        var failures: [String] = []
        for (i, (path, sha)) in expected.sorted(by: { $0.key < $1.key }).enumerated() {
            let got = try? Hashing.sha256(of: root.appendingPathComponent(path), uncached: true)
            if got != sha { failures.append("\(path): expected \(sha.prefix(12))…, got \(got.map { String($0.prefix(12)) } ?? "nothing")") }
            emit(.verifying, "Verified \(path)", Double(i + 1) / Double(max(total, 1)))
        }
        for (path, data) in generatedData.sorted(by: { $0.key < $1.key })
        where (try? Data(contentsOf: root.appendingPathComponent(path), options: .uncached)) != data {
            failures.append("\(path): content differs")
        }
        if !failures.isEmpty { throw StickError.verify(failures) }
        emit(.verifying, "All \(total) files verified ✔", 1, milestone: true)

        // macOS's FAT driver adds ._ files as it goes; clear them last, after every write.
        emit(.finishing, "Cleaning up and ejecting…", milestone: true)
        _ = try? Shell.run("/usr/sbin/dot_clean", ["-m", root.path])
        Self.cleanMacFiles(root)
        _ = try? Shell.run("/bin/sync", [])

        var ejected = false
        if eject {
            ejected = (try? Shell.run("/usr/sbin/diskutil", ["eject", dev]))?.status == 0
            emit(.finishing, ejected ? "Ejected. Safe to unplug." : "Could not eject: eject it in Finder before unplugging.", milestone: true)
        }
        return WriteReport(disk: disk, filesVerified: total, bytesCopied: bytes, ejected: ejected)
    }

    static func requireSameDevice(_ now: DiskInfo, as picked: DiskInfo) throws {
        guard now.isSameDevice(as: picked) else {
            throw StickError.unsafe("/dev/\(now.identifier) is now \(now.displayName) (\(now.sizeText)), not the \(picked.displayName) (\(picked.sizeText)) you picked. Was the stick swapped? Nothing was erased.")
        }
    }

    /// Removes Finder/Spotlight litter that DOS and the UEFI menu would otherwise list.
    static func cleanMacFiles(_ root: URL) {
        let fm = FileManager.default
        for name in [".fseventsd", ".Spotlight-V100", ".Trashes", ".TemporaryItems"] {
            try? fm.removeItem(at: root.appendingPathComponent(name))
        }
        if let walker = fm.enumerator(at: root, includingPropertiesForKeys: nil) {
            for case let url as URL in walker where url.lastPathComponent.hasPrefix("._") || url.lastPathComponent == ".DS_Store" {
                try? fm.removeItem(at: url)
            }
        }
    }

    struct Manifest: Codable {
        struct File: Codable { var path: String; var sha256: String }
        var created: String
        var mode: String
        var boards: [String]
        var files: [File]
    }
}
