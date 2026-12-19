import CryptoKit
import Foundation

/// Makes the ISO. Its boot image is a small FAT32 disk: servers booting the old way see it as a hard disk
/// (El Torito hard-disk emulation), UEFI ones open its partition directly. Nothing but temporary files and
/// the ISO itself is written.
public struct ISOWriter: Sendable {
    public init() {}

    /// "X11SSL-F BIOS 3.6 iKVM.iso"
    public static func fileName(_ sel: StickSelection) -> String {
        "\(sel.catalog.displayName) BIOS \(sel.entry.version) iKVM.iso".replacingOccurrences(of: "/", with: "-").replacingOccurrences(of: ":", with: "-")
    }

    static let sector = 512, partitionStart = 2048   // the partition begins at 1 MiB
    static let imageBlock = 512                      // the boot image begins at 1 MiB into the ISO (2048-byte blocks)

    public func write(_ plan: StickPlan, to iso: URL, events: @escaping @Sendable (WriteEvent) -> Void) throws -> WriteReport {
        guard plan.mode == .iso else { throw StickError.blocked(["Only an iKVM ISO plan can be saved as an ISO."]) }
        guard plan.blockers.isEmpty else { throw StickError.blocked(plan.blockers) }
        guard StickTemplate.exists else { throw StickError.template("No boot template yet: build it from the NY1 image first.") }
        let fm = FileManager.default
        let dir = fm.temporaryDirectory.appendingPathComponent("stickflash-iso-\(UUID().uuidString)")
        try fm.createDirectory(at: dir, withIntermediateDirectories: true)
        defer { try? fm.removeItem(at: dir) }

        events(WriteEvent(phase: .checking, message: "Making a small boot disk…", fraction: nil, isMilestone: true))
        let blank = dir.appendingPathComponent("boot.img"), image = dir.appendingPathComponent("disc.img")
        try Self.makeBootDisk(blank, room: plan.totalBytes, in: dir)
        fm.createFile(atPath: image.path, contents: nil)
        let h = try FileHandle(forWritingTo: image)
        try h.truncate(atOffset: UInt64(Self.size(blank)))
        try h.close()

        // The same writer as for sticks, so every file is read back and checked the same way.
        let disk = try DiskImage.attach(image, ["-nomount"]).disk
        var report: WriteReport
        do {
            defer { DiskImage.detach(disk) }
            var writer = StickWriter(allowDiskImage: true, eject: false)
            writer.template = blank
            report = try writer.write(plan, to: disk, events: events)
        }
        try Task.checkCancellation()
        events(WriteEvent(phase: .finishing, message: "Saving \(iso.lastPathComponent)…", fraction: nil, isMilestone: true))
        let draft = dir.appendingPathComponent("out.iso")
        try Self.wrap(image, into: draft, date: Date())
        guard try Self.imageHash(inISO: draft) == Hashing.sha256(of: image) else { throw StickError.verify(["The ISO doesn't match its boot disk."]) }
        if fm.fileExists(atPath: iso.path) { _ = try fm.replaceItemAt(iso, withItemAt: draft) } else { try fm.moveItem(at: draft, to: iso) }
        report.ejected = true
        events(WriteEvent(phase: .finishing, message: "Saved \(iso.path)", fraction: 1, isMilestone: true))
        return report
    }

    static func size(_ url: URL) -> Int { ((try? FileManager.default.attributesOfItem(atPath: url.path))?[.size] as? NSNumber)?.intValue ?? 0 }

    // MARK: The boot disk

    /// Scripts/isoboot.s, assembled by Scripts/isoboot.sh.
    static let bootCode = Data(base64Encoded: """
        61gAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA\
        AAAAAAAAAAAAAAAAAAAA+vwxwI7YvgB8uOAfjsCJ97kAAfOl6nR84B+O2I7QvOB7+4gWMX20CM0TchGD4T90DIkOGHzB6ghCiRYa\
        fA4fiz72fbhgAI7AvQUAZqHyfWYx0mYPtw4YfGb38UJSZjHSZg+3Dhp8ZvfxWYjWiMXA5AYI4YoWMX0x27gBAs0Tcx8xwIoWMX3N\
        E011wL4RfayEwHQJtA67BwDNEOvy9Ov9jMCDwCCOwGb/BvJ9T3Waih4xfeoAAGAAU3RpY2tGbGFzaDogY2FuJ3QgcmVhZCB0aGUg\
        SVNPLgAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA\
        AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA\
        AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAVao=
        """)!

    /// A FAT32 disk just big enough, with the stick template's DOS, UEFI shell and AMI tools.
    static func makeBootDisk(_ url: URL, room: Int64, in dir: URL) throws {
        let fm = FileManager.default
        // FAT32 needs at least 65,525 clusters, so never under 40 MB.
        let megabytes = max(40, Int(Double(room) * 1.03) / 1_048_576 + 12)
        let sectors = megabytes * 2048, partition = sectors - partitionStart
        var cluster = 1
        while cluster < 8, partition / (cluster * 2) > 70_000 { cluster *= 2 }

        let template = try FileHandle(forReadingFrom: StickTemplate.defaultURL)
        defer { try? template.close() }
        guard var mbr = try template.read(upToCount: sector), mbr.count == sector else { throw StickError.template("The boot template is damaged.") }
        mbr.replaceSubrange(446..<510, with: Data(count: 64))
        mbr.replaceSubrange(446..<462, with: partitionEntry(start: partitionStart, count: partition))

        fm.createFile(atPath: url.path, contents: nil)
        let h = try FileHandle(forUpdating: url)
        defer { try? h.close() }
        try h.truncate(atOffset: UInt64(sectors * sector))
        try h.seek(toOffset: 0)   // truncate leaves the position at the end
        try h.write(contentsOf: mbr)
        try h.synchronize()
        do {
            let disk = try DiskImage.attach(url, ["-nomount"]).disk
            defer { DiskImage.detach(disk) }
            let r = try Shell.run("/sbin/newfs_msdos", ["-F", "32", "-S", "512", "-c", "\(cluster)", "-h", "255", "-u", "63",
                                                        "-o", "\(partitionStart)", "-v", "STICKFLASH", "/dev/r\(disk)s1"])
            guard r.status == 0 else { throw StickError.disk("Could not format the ISO's boot disk: \(r.err)") }
        }
        // A copy of our own (instant on APFS): macOS refuses to attach one image twice.
        let templateCopy = dir.appendingPathComponent("template.img")
        try fm.copyItem(at: StickTemplate.defaultURL, to: templateCopy)
        let from = try DiskImage.attach(templateCopy, ["-readonly", "-nobrowse", "-mountrandom", dir.path])
        defer { DiskImage.detach(from.disk) }
        let to = try DiskImage.attach(url, ["-nobrowse", "-mountrandom", dir.path])
        var attached = true
        defer { if attached { DiskImage.detach(to.disk) } }
        guard let source = from.mount, let dest = to.mount else { throw StickError.disk("The ISO's boot disk did not mount.") }
        for item in ["KERNEL.SYS", "COMMAND.COM", "TOOLS/AFUDOS.EXE", "TOOLS/AFUEFI/AfuEfix64.efi", "EFI/BOOT/BOOTX64.EFI"] {
            let target = dest.appendingPathComponent(item)
            try fm.createDirectory(at: target.deletingLastPathComponent(), withIntermediateDirectories: true)
            let r = try Shell.run("/bin/cp", ["-X", source.appendingPathComponent(item).path, target.path])
            guard r.status == 0 else { throw StickError.template("The boot template has no \(item).") }
        }
        StickWriter.cleanMacFiles(dest)
        let kernel = try Data(contentsOf: dest.appendingPathComponent("KERNEL.SYS"))
        DiskImage.detach(to.disk)
        attached = false   // nothing cached: the boot sector goes straight into the file

        // Our boot code around the disk's own measurements (bytes 3-89), told where KERNEL.SYS is.
        let at = partitionStart * sector, disk = try Data(contentsOf: url, options: .alwaysMapped)
        var boot = bootCode
        boot.replaceSubrange(3..<90, with: disk[at + 3..<at + 90])
        let padded = kernel + Data(count: (sector - kernel.count % sector) % sector)
        guard let found = stride(from: at, to: disk.count - padded.count, by: sector).first(where: { disk[$0..<$0 + padded.count].starts(with: kernel) }) else {
            throw StickError.disk("KERNEL.SYS isn't in one piece on the ISO's boot disk.")
        }
        boot.replaceSubrange(498..<504, with: le32(found / sector) + le16(padded.count / sector))
        try h.seek(toOffset: UInt64(at))
        try h.write(contentsOf: boot)
        try h.synchronize()
    }

    /// One bootable FAT32 entry. The BIOS reads the disk's shape from the end position, so it has to be right.
    static func partitionEntry(start: Int, count: Int) -> Data {
        func chs(_ lba: Int) -> [UInt8] {
            let cylinder = min(lba / (255 * 63), 1023), head = lba / 63 % 255, sector = lba % 63 + 1
            return [UInt8(head), UInt8(sector | (cylinder >> 8) << 6), UInt8(cylinder & 0xFF)]
        }
        // End on head 254, sector 63: that is how a BIOS learns 255 heads, 63 sectors.
        let last = min((start + count - 1) / (255 * 63), 1023)
        return Data([0x80] + chs(start) + [0x0B, 254, UInt8(63 | (last >> 8) << 6), UInt8(last & 0xFF)] + le32(start) + le32(count))
    }

    // MARK: The ISO around it

    static func le16(_ v: Int) -> [UInt8] { [UInt8(v & 0xFF), UInt8(v >> 8 & 0xFF)] }
    static func le32(_ v: Int) -> [UInt8] { le16(v & 0xFFFF) + le16(v >> 16 & 0xFFFF) }
    private static func both16(_ v: Int) -> [UInt8] { le16(v) + le16(v).reversed() }
    private static func both32(_ v: Int) -> [UInt8] { le32(v) + le32(v).reversed() }
    private static func text(_ s: String, _ n: Int) -> [UInt8] { Array(s.utf8.prefix(n)) + [UInt8](repeating: 0x20, count: max(0, n - s.utf8.count)) }

    /// Everything before the boot image: one folder holding BOOT.IMG, and the boot catalog.
    static func header(imageBytes: Int, date: Date) -> Data {
        let imageBlocks = (imageBytes + 2047) / 2048
        var cal = Calendar(identifier: .gregorian)
        cal.timeZone = TimeZone(identifier: "UTC")!
        let d = cal.dateComponents([.year, .month, .day, .hour, .minute, .second], from: date)
        let stamp = [d.year! - 1900, d.month!, d.day!, d.hour!, d.minute!, d.second!, 0].map { UInt8($0) }
        let long = Array(String(format: "%04d%02d%02d%02d%02d%02d00", d.year!, d.month!, d.day!, d.hour!, d.minute!, d.second!).utf8) + [0]
        func record(_ block: Int, _ bytes: Int, folder: Bool, _ name: [UInt8]) -> [UInt8] {
            let pad = name.count % 2 == 0 ? 1 : 0
            return [UInt8(33 + name.count + pad), 0] + both32(block) + both32(bytes) + stamp + [folder ? 2 : 0, 0, 0] + both16(1)
                + [UInt8(name.count)] + name + [UInt8](repeating: 0, count: pad)
        }
        var out = [UInt8](repeating: 0, count: imageBlock * 2048)
        func put(_ bytes: [UInt8], _ block: Int, _ offset: Int = 0) { out.replaceSubrange(block * 2048 + offset..<block * 2048 + offset + bytes.count, with: bytes) }

        // 16: the disc's description.
        var pvd: [UInt8] = [1] + Array("CD001".utf8) + [1, 0] + text("", 32) + text("STICKFLASH", 32) + [UInt8](repeating: 0, count: 8)
        pvd += both32(imageBlock + imageBlocks) + [UInt8](repeating: 0, count: 32) + both16(1) + both16(1) + both16(2048) + both32(10)
        pvd += le32(19) + le32(0) + le32(20).reversed() + le32(0)
        pvd += record(21, 2048, folder: true, [0]) + text("", 128) + text("", 128) + text("", 128) + text("STICKFLASH", 128) + text("", 111)
        pvd += long + long + [UInt8](repeating: 0x30, count: 16) + [0] + [UInt8](repeating: 0x30, count: 16) + [0] + [1]
        put(pvd, 16)
        // 17: where the boot catalog is. 18: end of the list.
        put([0] + Array("CD001".utf8) + [1] + Array("EL TORITO SPECIFICATION".utf8), 17)
        put(le32(22), 17, 71)
        put([255] + Array("CD001".utf8) + [1], 18)
        // 19, 20: path tables. 21: the root folder.
        put([1, 0] + le32(21) + [1, 0, 0, 0], 19)
        put([1, 0] + le32(21).reversed() + [0, 1, 0, 0], 20)
        put(record(21, 2048, folder: true, [0]) + record(21, 2048, folder: true, [1])
            + record(imageBlock, imageBytes, folder: false, Array("BOOT.IMG;1".utf8)), 21)
        // 22: the boot catalog. First entry: BIOS, hard-disk emulation. Second: UEFI, the partition itself
        // (a count of 0 means "to the end of the disc").
        var check: [UInt8] = [1, 0, 0, 0] + text("StickFlash", 24).map { $0 == 0x20 ? 0 : $0 } + [0, 0, 0x55, 0xAA]
        let sum = stride(from: 0, to: 32, by: 2).reduce(0) { $0 + Int(check[$1]) + Int(check[$1 + 1]) << 8 }
        check.replaceSubrange(28..<30, with: le16((0x10000 - sum & 0xFFFF) & 0xFFFF))
        func entry(_ media: UInt8, _ type: UInt8, _ count: Int, _ block: Int) -> [UInt8] {
            [0x88, media, 0, 0, type, 0] + le16(count) + le32(block) + [UInt8](repeating: 0, count: 20)
        }
        put(check + entry(4, 0x0B, 1, imageBlock) + [0x91, 0xEF, 1, 0] + [UInt8](repeating: 0, count: 28)
            + entry(0, 0, 0, imageBlock + partitionStart * sector / 2048), 22)
        return Data(out)
    }

    static func wrap(_ image: URL, into iso: URL, date: Date) throws {
        FileManager.default.createFile(atPath: iso.path, contents: nil)
        let out = try FileHandle(forWritingTo: iso), input = try FileHandle(forReadingFrom: image)
        defer { try? out.close(); try? input.close() }
        try out.write(contentsOf: header(imageBytes: size(image), date: date))
        while let chunk = try input.read(upToCount: 4 << 20), !chunk.isEmpty { try out.write(contentsOf: chunk) }
    }

    private static func imageHash(inISO iso: URL) throws -> String {
        let h = try FileHandle(forReadingFrom: iso)
        defer { try? h.close() }
        try h.seek(toOffset: UInt64(imageBlock * 2048))
        var sha = SHA256()
        while let chunk = try h.read(upToCount: 4 << 20), !chunk.isEmpty { sha.update(data: chunk) }
        return sha.finalize().map { String(format: "%02x", $0) }.joined()
    }
}

/// Attaches raw disk images for the ISO maker and the boot test.
enum DiskImage {
    /// Opens a CD image read-only in a folder of ours.
    static func attachDisc(_ iso: URL, under dir: URL) throws -> (disk: String, mount: URL?) {
        let r = try Shell.run("/usr/bin/hdiutil", ["attach", "-plist", "-readonly", "-nobrowse", "-noverify", "-mountrandom", dir.path, iso.path])
        let d = try? PropertyListSerialization.propertyList(from: Data(r.out.utf8), format: nil) as? [String: Any]
        let entities = (d?["system-entities"] as? [[String: Any]]) ?? []
        guard r.status == 0, let dev = entities.compactMap({ $0["dev-entry"] as? String }).min(by: { $0.count < $1.count }) else {
            throw StickError.disk("macOS could not open \(iso.lastPathComponent): \(r.err)")
        }
        return ((dev as NSString).lastPathComponent, entities.compactMap { $0["mount-point"] as? String }.first.map { URL(fileURLWithPath: $0) })
    }

    static func attach(_ image: URL, _ options: [String]) throws -> (disk: String, mount: URL?) {
        let r = try Shell.run("/usr/bin/hdiutil", ["attach", "-plist", "-imagekey", "diskimage-class=CRawDiskImage"] + options + [image.path])
        let d = try? PropertyListSerialization.propertyList(from: Data(r.out.utf8), format: nil) as? [String: Any]
        let entities = (d?["system-entities"] as? [[String: Any]]) ?? []
        guard r.status == 0, let dev = entities.compactMap({ $0["dev-entry"] as? String }).min(by: { $0.count < $1.count }) else {
            throw StickError.disk("Could not attach the disk image: \(r.err)")
        }
        let mount = entities.compactMap { $0["mount-point"] as? String }.first
        return ((dev as NSString).lastPathComponent, mount.map { URL(fileURLWithPath: $0) })
    }

    static func detach(_ disk: String) { _ = try? Shell.run("/usr/bin/hdiutil", ["detach", "/dev/\(disk)", "-force", "-quiet"]) }
}
