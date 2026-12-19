import Foundation

/// The choices in the Format panel, like the ones in Rufus.
public struct FormatOptions: Sendable, Equatable {
    public enum Boot: Sendable, Equatable {
        /// Just a place for files.
        case nothing
        case freedos
        case uefiShell
        /// An ISO or a disk image.
        case image(URL)
    }
    public enum Scheme: String, CaseIterable, Sendable { case mbr = "MBR", gpt = "GPT" }
    public enum FileSystem: String, CaseIterable, Sendable { case fat32 = "FAT32", exfat = "exFAT" }

    public var boot: Boot = .nothing
    public var scheme: Scheme = .mbr
    public var fileSystem: FileSystem = .fat32
    public var name = "USB STICK"

    public init(boot: Boot = .nothing, scheme: Scheme = .mbr, fileSystem: FileSystem = .fat32, name: String = "USB STICK") {
        (self.boot, self.scheme, self.fileSystem, self.name) = (boot, scheme, fileSystem, name)
    }

    /// DOS only starts from MBR, and servers start FAT32 sticks only.
    public var schemes: [Scheme] { boot == .freedos ? [.mbr] : Scheme.allCases }
    public var fileSystems: [FileSystem] { boot == .nothing ? FileSystem.allCases : [.fat32] }

    /// The same choices with the ones that don't go together put right, and a name every system can read.
    public var checked: FormatOptions {
        var o = self
        if !schemes.contains(scheme) { o.scheme = schemes[0] }
        if !fileSystems.contains(fileSystem) { o.fileSystem = fileSystems[0] }
        o.name = Self.cleanName(name)
        if o.name.isEmpty { o.name = "USB STICK" }
        return o
    }

    /// FAT32 names: up to 11 capitals, digits, spaces, - and _.
    public static func cleanName(_ s: String) -> String {
        String(s.uppercased().unicodeScalars.filter { ("A"..."Z").contains($0) || ("0"..."9").contains($0) || " -_".unicodeScalars.contains($0) }.map(Character.init).prefix(11))
            .trimmingCharacters(in: .whitespaces)
    }
}

/// How a picked ISO or disk image gets onto a stick.
public enum ImageKind: Equatable, Sendable {
    /// Written as it is: it already holds a partition table.
    case exact
    /// A CD-only ISO, like Windows setup: its files are copied to a FAT32 stick, which starts in UEFI mode.
    case files

    public static func inspect(_ url: URL) throws -> ImageKind {
        let h = try FileHandle(forReadingFrom: url)
        defer { try? h.close() }
        let first = try h.read(upToCount: 512) ?? Data()
        try h.seek(toOffset: 32769)
        let disc = try h.read(upToCount: 5) == Data("CD001".utf8)
        if first.count == 512, first[510] == 0x55, first[511] == 0xAA {
            let partitions = (0..<4).contains { i in first[450 + i * 16] != 0 && first[458 + i * 16..<462 + i * 16].contains { $0 != 0 } }
            if partitions || (!disc && first[0] == 0xEB) { return .exact }
        }
        guard disc else { throw StickError.blocked(["\(url.lastPathComponent) isn't a bootable ISO or disk image. If it's a zip or other archive, unpack it first."]) }
        return .files
    }
}

public struct FormatReport: Sendable {
    public var disk: DiskInfo
    public var options: FormatOptions
    /// Files copied and compared, for a CD-only ISO.
    public var files = 0
}

/// Erases a disk and sets it up as the options say. For FAT32 the start of the disk (partition table, tables, files) is
/// made as a small file and written raw, so it works the same for any size.
public struct StickFormatter: Sendable {
    /// FAT32 needs at least 65,525 clusters; nothing sold as a stick is this small.
    public static let minimumSize: Int64 = 64_000_000

    public var allowDiskImage = false
    public var template: URL = StickTemplate.defaultURL

    public init(allowDiskImage: Bool = false) { self.allowDiskImage = allowDiskImage }

    /// `expecting` is the disk the person confirmed, checked again right before erasing. The stick stays mounted.
    public func format(_ identifier: String, _ wanted: FormatOptions, expecting: DiskInfo? = nil,
                       events: @escaping @Sendable (WriteEvent) -> Void) throws -> FormatReport {
        func emit(_ phase: WritePhase, _ message: String, _ fraction: Double? = nil, milestone: Bool = false) {
            events(WriteEvent(phase: phase, message: message, fraction: fraction, isMilestone: milestone))
        }
        let fm = FileManager.default, options = wanted.checked
        let disk = try Disks.info(identifier)
        if let expecting { try StickWriter.requireSameDevice(disk, as: expecting) }
        try Disks.checkWritable(disk, minimumSize: Self.minimumSize, allowDiskImage: allowDiskImage)
        emit(.checking, "Getting ready…", milestone: true)
        let dir = fm.temporaryDirectory.appendingPathComponent("stickflash-format-\(UUID().uuidString)")
        try fm.createDirectory(at: dir, withIntermediateDirectories: true)
        defer { try? fm.removeItem(at: dir) }
        let dev = "/dev/\(identifier)", raw = "/dev/r\(identifier)"

        // 1. Everything that can be wrong with the choices comes out before anything is erased.
        var image: URL?, disc: (disk: String, mount: URL?)?, discFiles: [(path: String, size: Int64)] = []
        defer { if let disc { DiskImage.detach(disc.disk) } }
        if case .image(let url) = options.boot {
            let size = Int64(ISOWriter.size(url))
            switch try ImageKind.inspect(url) {
            case .exact:
                try Disks.checkWritable(disk, minimumSize: size, allowDiskImage: allowDiskImage)
                image = url
            case .files:
                disc = try DiskImage.attachDisc(url, under: dir)
                guard let root = disc?.mount else { throw StickError.disk("macOS could not open \(url.lastPathComponent).") }
                discFiles = try Self.listDisc(root)
                try Self.checkDisc(discFiles, url.lastPathComponent)
                try Disks.checkWritable(disk, minimumSize: discFiles.reduce(0) { $0 + $1.size + 32_768 } + 50_000_000, allowDiskImage: allowDiskImage)
            }
        }
        var files: [FatDisk.File] = [], end = Data(count: 1 << 20)
        let start = dir.appendingPathComponent("start.img")
        if image == nil, options.fileSystem == .fat32 {
            let boot = options.boot == .freedos || options.boot == .uefiShell ? try BootFiles.load(template, options.boot, in: dir) : nil
            files = boot?.files ?? []
            end = try FatDisk.make(start, sectors: Int(disk.size / 512), label: options.name, files: files, boot: boot?.code,
                                   gpt: options.scheme == .gpt ? FatDisk.newGUID() : nil, serial: .random(in: 1 ... .max), date: Date())
        }

        // 2. Erase. Look at the disk again first, in case the stick was swapped.
        try StickWriter.requireSameDevice(try Disks.info(identifier), as: disk)
        emit(.erasing, "Formatting \(disk.title)…", 0, milestone: true)
        if image == nil, options.fileSystem == .exfat {
            let r = try Shell.run("/usr/sbin/diskutil", ["eraseDisk", "ExFAT", options.name, options.scheme == .gpt ? "GPTFormat" : "MBRFormat", dev])
            guard r.status == 0 else { throw StickError.disk("macOS could not format the stick: \((r.err + r.out).trimmingCharacters(in: .whitespacesAndNewlines))") }
            emit(.finishing, "Formatted.", 1, milestone: true)
            return FormatReport(disk: try Disks.info(identifier), options: options)
        }
        _ = try Shell.run("/usr/sbin/diskutil", ["unmountDisk", "force", dev])
        if !fm.isWritableFile(atPath: raw) {
            emit(.erasing, "Waiting for your Mac password (macOS asks to open the stick)…", 0, milestone: true)
        }
        do {
            try RawDisk.write(image: image ?? start, to: raw, end: (end, disk.size), readBack: { done, total in
                // For a whole image this takes about as long as writing it.
                if image != nil { emit(.verifying, "Reading it back…", total > 0 ? Double(done) / Double(total) : nil) }
            }) { written, total in
                emit(.erasing, "Writing…", total > 0 ? Double(written) / Double(total) : nil)
            }
        } catch {
            _ = try? Shell.run("/usr/sbin/diskutil", ["mountDisk", dev])
            throw error
        }
        _ = try? Shell.run("/usr/sbin/diskutil", ["mountDisk", dev])
        // An image may hold no partition that macOS can open, so there's nothing more to look at.
        if image != nil {
            emit(.finishing, "Written.", 1, milestone: true)
            return FormatReport(disk: try Disks.info(identifier), options: options)
        }

        // 3. macOS has to be able to open the result.
        var root = try Disks.mountPoint(of: identifier)
        for f in files where (try? Data(contentsOf: root.appendingPathComponent(f.path), options: .uncached)) != f.data {
            throw StickError.verify(["\(f.path): content differs"])
        }
        if let from = disc?.mount { root = try copyDisc(discFiles, from: from, to: root, identifier, emit: { emit($0, $1, $2) }) }
        emit(.finishing, "Ready at \(root.path)", 1, milestone: true)
        return FormatReport(disk: try Disks.info(identifier), options: options, files: discFiles.count)
    }

    // MARK: CD-only ISOs

    private static func listDisc(_ root: URL) throws -> [(path: String, size: Int64)] {
        guard let walk = FileManager.default.enumerator(atPath: root.path) else { return [] }
        var out: [(path: String, size: Int64)] = []
        while let p = walk.nextObject() as? String {
            let a = walk.fileAttributes
            if a?[.type] as? FileAttributeType == .typeRegular { out.append((p, (a?[.size] as? NSNumber)?.int64Value ?? 0)) }
        }
        return out.sorted { $0.path < $1.path }
    }

    static func checkDisc(_ files: [(path: String, size: Int64)], _ name: String) throws {
        guard files.contains(where: { $0.path.lowercased() == "efi/boot/bootx64.efi" }) else {
            throw StickError.blocked(["\(name) only starts from a CD: it has no UEFI start file (EFI/BOOT/BOOTX64.EFI)."])
        }
        if let big = files.first(where: { $0.size >= 4_294_967_296 }) {
            let mb = ByteCountFormatter.string(fromByteCount: big.size, countStyle: .decimal)
            throw StickError.blocked(["\((big.path as NSString).lastPathComponent) on this ISO is \(mb), and FAT32 holds files up to 4 GB. StickFlash can't split it. For this ISO use Rufus or Microsoft's Media Creation Tool."])
        }
    }

    private func copyDisc(_ files: [(path: String, size: Int64)], from: URL, to first: URL, _ identifier: String,
                          emit: (WritePhase, String, Double?) -> Void) throws -> URL {
        let fm = FileManager.default, total = Double(max(1, files.reduce(0) { $0 + $1.size }))
        var done: Int64 = 0
        for f in files {
            let dest = first.appendingPathComponent(f.path)
            try fm.createDirectory(at: dest.deletingLastPathComponent(), withIntermediateDirectories: true)
            let r = try Shell.run("/bin/cp", ["-X", from.appendingPathComponent(f.path).path, dest.path])
            guard r.status == 0 else { throw StickError.disk("Copy failed for \(f.path): \(r.err)") }
            done += f.size
            emit(.copying, "Copied \(f.path)", Double(done) / total)
        }
        _ = try? Shell.run("/bin/sync", [])
        let root = try Disks.remount(identifier)
        done = 0
        for f in files {
            guard let got = try? Hashing.sha256(of: root.appendingPathComponent(f.path), uncached: true),
                  got == (try Hashing.sha256(of: from.appendingPathComponent(f.path))) else { throw StickError.verify(["\(f.path): content differs"]) }
            done += f.size
            emit(.verifying, "Checked \(f.path)", Double(done) / total)
        }
        StickWriter.cleanMacFiles(root)
        return root
    }
}

/// FreeDOS with the boot code that starts it, or the UEFI shell, taken from the boot template.
struct BootFiles {
    var files: [FatDisk.File]
    var code: (mbr: Data, sector: Data)?

    static let autoexec = ["@ECHO OFF", "SET PATH=.;\\;\\LOCALE", "ECHO.", "ECHO FreeDOS is ready. Type DIR to see the files on this stick.", "ECHO.", ""]
        .joined(separator: "\r\n")

    static func load(_ template: URL, _ boot: FormatOptions.Boot, in dir: URL) throws -> BootFiles {
        let fm = FileManager.default
        guard fm.fileExists(atPath: template.path) else { throw StickError.template("FreeDOS and the UEFI shell come from the boot template. Make the template from the NY1 image first.") }
        let h = try FileHandle(forReadingFrom: template)
        defer { try? h.close() }
        func read(_ lba: Int) throws -> Data {
            try h.seek(toOffset: UInt64(lba * 512))
            guard let d = try h.read(upToCount: 512), d.count == 512, d[510] == 0x55, d[511] == 0xAA else { throw StickError.template("The boot template is damaged.") }
            return d
        }
        let mbr = try read(0)
        let start = (0..<4).reduce(0) { $0 | Int(mbr[454 + $1]) << (8 * $1) }
        let sector = try read(start)

        // A copy of our own (instant on APFS): macOS refuses to attach one image twice.
        let copy = dir.appendingPathComponent("template.img")
        try fm.copyItem(at: template, to: copy)
        let from = try DiskImage.attach(copy, ["-readonly", "-nobrowse", "-mountrandom", dir.path])
        defer { DiskImage.detach(from.disk) }
        guard let root = from.mount else { throw StickError.disk("The boot template did not mount.") }
        if boot == .uefiShell {
            let shell = "EFI/BOOT/BOOTX64.EFI"
            guard let data = try? Data(contentsOf: root.appendingPathComponent(shell)) else { throw StickError.template("The boot template has no \(shell).") }
            return BootFiles(files: [.init(path: shell, data: data)], code: nil)
        }
        var files: [FatDisk.File] = []
        for name in ["KERNEL.SYS", "COMMAND.COM"] {
            guard let data = try? Data(contentsOf: root.appendingPathComponent(name)) else { throw StickError.template("The boot template has no \(name).") }
            files.append(.init(path: name, data: data))
        }
        files.append(.init(path: "AUTOEXEC.BAT", data: Data(autoexec.utf8)))
        // Keyboard and screen languages, as Rufus includes them.
        for name in ((try? fm.contentsOfDirectory(atPath: root.appendingPathComponent("LOCALE").path)) ?? []).sorted() where !name.hasPrefix(".") {
            files.append(.init(path: "LOCALE/" + name, data: try Data(contentsOf: root.appendingPathComponent("LOCALE/" + name))))
        }
        return BootFiles(files: files, code: (mbr, sector))
    }
}

/// The start of a disk holding one FAT32 partition, up to the last used cluster. Everything after it is free space.
/// Names are DOS ones (8.3, upper case). Windows/src/StickFlash.Core/FatDisk.cs makes the same bytes.
enum FatDisk {
    struct File: Equatable { var path: String; var data: Data }

    struct Layout: Equatable {
        var start = 2048, count = 0, cluster = 0, reserved = 0, fat = 0
        var data: Int { reserved + 2 * fat }
        var clusters: Int { (count - data) / cluster }
    }

    /// Prints a line and restarts when a key is pressed. The message follows the 29 bytes of code.
    static func notBootable(at origin: Int) -> Data {
        let text = origin + 29
        var code: [UInt8] = [0x0E, 0x1F, 0xBE, UInt8(text & 0xFF), UInt8(text >> 8), 0xAC, 0x22, 0xC0, 0x74, 0x0B, 0x56, 0xB4, 0x0E, 0xBB, 0x07, 0x00]
        code += [0xCD, 0x10, 0x5E, 0xEB, 0xF0, 0x32, 0xE4, 0xCD, 0x16, 0xCD, 0x19, 0xEB, 0xFE]
        code += Array("This USB stick can't start a computer. Take it out and press a key.\r\n\0".utf8)
        return Data(code)
    }

    static func newGUID() -> [UInt8] {
        var g = (0..<16).map { _ in UInt8.random(in: 0...255) }
        g[7] = g[7] & 0x0F | 0x40; g[8] = g[8] & 0x3F | 0x80
        return g
    }

    static func crc32(_ bytes: [UInt8]) -> Int {
        var c: UInt32 = 0xFFFF_FFFF
        for b in bytes { c ^= UInt32(b); for _ in 0..<8 { c = c & 1 == 1 ? c >> 1 ^ 0xEDB8_8320 : c >> 1 } }
        return Int(~c)
    }

    /// A GPT with one data partition: what goes after the first sector, and the spare copy at the disk's end.
    static func gpt(_ guid: [UInt8], sectors: Int, start: Int, count: Int) -> (first: [UInt8], last: [UInt8]) {
        let le32 = ISOWriter.le32
        func le64(_ v: Int) -> [UInt8] { le32(v & 0xFFFF_FFFF) + le32(v >> 32) }
        var part = guid
        part[0] ^= 1
        let name: [UInt8] = Array("Main Data Partition".utf8).flatMap { (b: UInt8) -> [UInt8] in [b, 0] }
        var table: [UInt8] = [0xA2, 0xA0, 0xD0, 0xEB, 0xE5, 0xB9, 0x33, 0x44, 0x87, 0xC0, 0x68, 0xB6, 0xB7, 0x26, 0x99, 0xC7]
        table += part
        table += le64(start)
        table += le64(start + count - 1)
        table += le64(0)
        table += name
        let spare = 128 * 128 - table.count
        table += [UInt8](repeating: 0, count: spare)
        func header(at: Int, other: Int, table lba: Int) -> [UInt8] {
            func make(_ crc: Int) -> [UInt8] {
                var h: [UInt8] = Array("EFI PART".utf8) + [0, 0, 1, 0]
                h += le32(92); h += le32(crc); h += le32(0)
                h += le64(at); h += le64(other); h += le64(34); h += le64(sectors - 34)
                h += guid; h += le64(lba); h += le32(128); h += le32(128); h += le32(crc32(table))
                return h
            }
            let blank: [UInt8] = make(0)
            return make(crc32(blank)) + [UInt8](repeating: 0, count: 420)
        }
        return (header(at: 1, other: sectors - 1, table: 2) + table, table + header(at: sectors - 1, other: 1, table: sectors - 33))
    }

    /// Cluster sizes as Windows picks them; the files start on a 1 MiB boundary, which flash drives like.
    static func layout(sectors: Int) throws -> Layout {
        var l = Layout()
        l.count = min((sectors - l.start - 2048) / 2048 * 2048,   // the last 1 MiB stays free, for the spare GPT
                      Int(UInt32.max) / 2048 * 2048)
        let gb = 2_097_152
        l.cluster = l.count <= 8 * gb ? 8 : l.count <= 16 * gb ? 16 : l.count <= 32 * gb ? 32 : 64
        while l.cluster > 1, l.count / l.cluster < 70_000 { l.cluster /= 2 }
        l.fat = ((l.count / l.cluster + 2) * 4 + 511) / 512
        l.reserved = 32 + (2048 - (32 + 2 * l.fat) % 2048) % 2048
        guard l.count > 0, l.clusters >= 65_525 else { throw StickError.unsafe("This drive is too small for FAT32.") }
        return l
    }

    /// Returns what goes in the disk's last 1 MiB: zeros, or the spare GPT.
    static func make(_ url: URL, sectors: Int, label: String, files: [File], boot: (mbr: Data, sector: Data)?, gpt guid: [UInt8]? = nil,
                     serial: UInt32, date: Date) throws -> Data {
        let l = try layout(sectors: sectors), clusterBytes = l.cluster * 512
        let le16 = ISOWriter.le16, le32 = ISOWriter.le32

        // Give every folder and file a run of clusters: folders first, files in the order given (KERNEL.SYS early).
        func parent(_ p: String) -> String { (p as NSString).deletingLastPathComponent }
        var named: Set<String> = [""]
        for f in files { var p = parent(f.path); while named.insert(p).inserted { p = parent(p) } }
        let folders = named.sorted()
        func children(_ f: String) -> (folders: [String], files: [File]) {
            (folders.filter { !$0.isEmpty && parent($0) == f }, files.filter { parent($0.path) == f })
        }
        var next = 2
        func take(_ bytes: Int) -> (first: Int, count: Int) {
            let n = (bytes + clusterBytes - 1) / clusterBytes
            defer { next += n }
            return (n == 0 ? 0 : next, n)
        }
        var folderRuns: [String: (first: Int, count: Int)] = [:], fileRuns: [String: (first: Int, count: Int)] = [:]
        for f in folders { let c = children(f); folderRuns[f] = take(max(1, 2 + c.folders.count + c.files.count) * 32) }
        for f in files { fileRuns[f.path] = take(f.data.count) }
        guard next - 2 <= l.clusters else { throw StickError.unsafe("The files don't fit on this drive.") }

        // Directory entries.
        var cal = Calendar(identifier: .gregorian)
        cal.timeZone = .current
        let d = cal.dateComponents([.year, .month, .day, .hour, .minute, .second], from: date)
        let day = (max(0, d.year! - 1980) << 9) | (d.month! << 5) | d.day!, time = (d.hour! << 11) | (d.minute! << 5) | (d.second! / 2)
        func entry(_ name: [UInt8], _ attributes: UInt8, _ first: Int, _ size: Int) -> [UInt8] {
            name + [attributes, 0, 0] + le16(time) + le16(day) + le16(day) + le16(first >> 16) + le16(time) + le16(day) + le16(first & 0xFFFF) + le32(size)
        }
        func padded(_ s: String, _ n: Int) -> [UInt8] { Array(s.utf8.prefix(n)) + [UInt8](repeating: 0x20, count: max(0, n - s.utf8.count)) }
        func dosName(_ path: String) throws -> [UInt8] {
            let name = (path as NSString).lastPathComponent, parts = name.split(separator: ".", omittingEmptySubsequences: false)
            guard name == name.uppercased(), parts.count <= 2, (1...8).contains(parts[0].utf8.count), parts.count < 2 || (1...3).contains(parts[1].utf8.count) else {
                throw StickError.disk("\(name) isn't a DOS file name.")
            }
            return padded(String(parts[0]), 8) + padded(parts.count > 1 ? String(parts[1]) : "", 3)
        }

        // Boot sector: our measurements inside the boot code.
        let volume = padded(label, 11)
        var sector = boot?.sector ?? Data(count: 512)
        var bpb: [UInt8] = [0xEB, 0x58, 0x90] + Array("MSDOS5.0".utf8) + le16(512) + [UInt8(l.cluster)] + le16(l.reserved) + [2, 0, 0, 0, 0, 0xF8, 0, 0]
        bpb += le16(63) + le16(255) + le32(l.start) + le32(l.count) + le32(l.fat) + [0, 0, 0, 0] + le32(2) + le16(1) + le16(6)
        bpb += [UInt8](repeating: 0, count: 12) + [0x80, 0, 0x29] + le32(Int(serial)) + volume + Array("FAT32   ".utf8)
        sector.replaceSubrange(0..<90, with: bpb)
        if boot == nil { let stub = notBootable(at: 0x7C00 + 90); sector.replaceSubrange(90..<90 + stub.count, with: stub) }
        sector.replaceSubrange(510..<512, with: [0x55, 0xAA])
        var mbr = boot?.mbr ?? Data(count: 512)
        if boot == nil { let stub = notBootable(at: 0x7C00); mbr.replaceSubrange(0..<stub.count, with: stub) }
        mbr.replaceSubrange(440..<446, with: le32(Int(serial)) + [0, 0])
        var partition = [UInt8](ISOWriter.partitionEntry(start: l.start, count: l.count))
        partition[0] = boot == nil ? 0 : 0x80
        partition[4] = 0x0C
        if guid != nil { partition = [0, 0, 2, 0, 0xEE, 0xFF, 0xFF, 0xFF] + le32(1) + le32(min(sectors - 1, 0xFFFF_FFFF)) }
        mbr.replaceSubrange(446..<512, with: partition + [UInt8](repeating: 0, count: 48) + [0x55, 0xAA])
        var info = Data(count: 512)
        info.replaceSubrange(0..<4, with: le32(0x4161_5252))
        info.replaceSubrange(484..<496, with: le32(0x6141_7272) + le32(l.clusters - (next - 2)) + le32(next))
        info.replaceSubrange(508..<512, with: [0, 0, 0x55, 0xAA])

        // The table of cluster runs.
        var table = [UInt8](repeating: 0, count: next * 4)
        func set(_ c: Int, _ v: Int) { table.replaceSubrange(c * 4..<c * 4 + 4, with: le32(v)) }
        set(0, 0x0FFF_FFF8); set(1, 0x0FFF_FFFF)
        for run in Array(folderRuns.values) + Array(fileRuns.values) where run.count > 0 {
            for c in run.first..<run.first + run.count { set(c, c == run.first + run.count - 1 ? 0x0FFF_FFFF : c + 1) }
        }

        FileManager.default.createFile(atPath: url.path, contents: nil)
        let h = try FileHandle(forWritingTo: url)
        defer { try? h.close() }
        let end = l.start + l.data + (next - 2) * l.cluster
        try h.truncate(atOffset: UInt64(end) * 512)
        func put(_ data: Data, _ lba: Int) throws { try h.seek(toOffset: UInt64(lba) * 512); try h.write(contentsOf: data) }
        func lba(_ cluster: Int) -> Int { l.start + l.data + (cluster - 2) * l.cluster }
        try put(mbr, 0)
        var last = Data(count: 1 << 20)
        if let guid {
            let g = gpt(guid, sectors: sectors, start: l.start, count: l.count)
            try put(Data(g.first), 1)
            last.replaceSubrange(last.count - g.last.count..<last.count, with: g.last)
        }
        for copy in [0, 6] { try put(sector, l.start + copy); try put(info, l.start + copy + 1) }
        for copy in 0..<2 { try put(Data(table), l.start + l.reserved + copy * l.fat) }
        for f in folders {
            let c = children(f), run = folderRuns[f]!
            var list: [UInt8] = f.isEmpty ? entry(volume, 0x08, 0, 0)
                : entry(padded(".", 11), 0x10, run.first, 0) + entry(padded("..", 11), 0x10, parent(f).isEmpty ? 0 : folderRuns[parent(f)]!.first, 0)
            for x in c.folders { list += entry(try dosName(x), 0x10, folderRuns[x]!.first, 0) }
            for x in c.files { list += entry(try dosName(x.path), 0x20, fileRuns[x.path]!.first, x.data.count) }
            try put(Data(list), lba(run.first))
        }
        for f in files where !f.data.isEmpty { try put(f.data, lba(fileRuns[f.path]!.first)) }
        return last
    }
}
