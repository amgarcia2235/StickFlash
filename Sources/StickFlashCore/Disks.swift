import Foundation

public struct ShellResult: Sendable {
    public var status: Int32
    public var out: String
    public var err: String
}

public enum Shell {
    @discardableResult
    public static func run(_ exe: String, _ args: [String]) throws -> ShellResult {
        let p = Process()
        p.executableURL = URL(fileURLWithPath: exe)
        p.arguments = args
        let out = Pipe(), err = Pipe()
        p.standardOutput = out
        p.standardError = err
        try p.run()
        let o = out.fileHandleForReading.readDataToEndOfFile()
        let e = err.fileHandleForReading.readDataToEndOfFile()
        p.waitUntilExit()
        return ShellResult(status: p.terminationStatus, out: String(decoding: o, as: UTF8.self),
                           err: String(decoding: e, as: UTF8.self))
    }

    /// Runs a shell command line as root after the standard macOS admin password prompt.
    public static func runAsAdmin(_ commandLine: String) throws -> ShellResult {
        let escaped = commandLine.replacingOccurrences(of: "\\", with: "\\\\").replacingOccurrences(of: "\"", with: "\\\"")
        return try run("/usr/bin/osascript", ["-e", "do shell script \"\(escaped)\" with administrator privileges"])
    }
}

/// A whole disk that StickFlash might write to.
public struct DiskInfo: Identifiable, Sendable, Equatable {
    public var id: String { identifier }
    public var identifier: String      // disk4
    public var mediaName: String
    public var size: Int64
    public var isInternal: Bool
    public var isVirtual: Bool         // disk images
    public var busProtocol: String
    public var volumes: [String]
    /// False for read-only media (locked SD cards, system disk images).
    public var isWritableMedia: Bool = true
    /// The device node belongs to this user (true for disk images they attached, false for system ones).
    public var ownedByUser: Bool = false
    /// Where the disk hangs in the I/O registry (the USB port). With the name and size, it tells a
    /// swapped stick from the one that was picked.
    public var deviceTreePath: String = ""
    /// Names of the volumes on the disk ("DEBIAN 13_5"), mounted or not.
    public var volumeNames: [String] = []
    /// Bytes used on the mounted volumes; nil when nothing is mounted.
    public var usedBytes: Int64?

    public var sizeText: String { ByteCountFormatter.string(fromByteCount: size, countStyle: .decimal) }
    public var title: String { "\(mediaName.isEmpty ? identifier : mediaName) · \(sizeText) · /dev/\(identifier)" }
    public var displayName: String { mediaName.isEmpty ? identifier : mediaName }

    /// What is on the disk now, for the erase prompt: `holds "DEBIAN 13_5" (4.3 GB used)`.
    public var contentsText: String {
        let names = volumeNames.map { "“\($0)”" }.joined(separator: ", ")
        let used = usedBytes.map { " (\(ByteCountFormatter.string(fromByteCount: $0, countStyle: .decimal)) used)" } ?? ""
        if names.isEmpty { return usedBytes == nil ? "No volumes found on it." : "Holds data\(used)." }
        return "Holds \(names)\(used)."
    }

    /// Same physical device: what can't change between picking a stick and erasing it.
    /// Volumes and mount points are left out on purpose; they change when the stick is unmounted.
    public func isSameDevice(as other: DiskInfo) -> Bool {
        identifier == other.identifier && mediaName == other.mediaName && size == other.size
            && busProtocol == other.busProtocol && isVirtual == other.isVirtual
            && deviceTreePath == other.deviceTreePath
    }
}

public enum Disks {
    static func plist(_ args: [String]) throws -> [String: Any] {
        let res = try Shell.run("/usr/sbin/diskutil", args)
        guard res.status == 0,
              let obj = try PropertyListSerialization.propertyList(from: Data(res.out.utf8), format: nil) as? [String: Any]
        else { throw StickError.disk("diskutil \(args.joined(separator: " ")) failed: \(res.err)") }
        return obj
    }

    public static func info(_ identifier: String) throws -> DiskInfo {
        guard identifier.range(of: #"^disk\d+$"#, options: .regularExpression) != nil else {
            throw StickError.disk("\(identifier) is not a whole-disk identifier like disk4.")
        }
        let d = try plist(["info", "-plist", identifier])
        let listed = (try? plist(["list", "-plist", identifier]))?["AllDisksAndPartitions"] as? [[String: Any]]
        let parts = listed?.first
        let partitions = (parts?["Partitions"] as? [[String: Any]]) ?? []
        let vols = partitions.compactMap { $0["MountPoint"] as? String }
        let names = partitions.compactMap { ($0["VolumeName"] as? String).flatMap { $0.isEmpty ? nil : $0 } }
        var used: Int64?
        for mp in vols {
            let v = try? URL(fileURLWithPath: mp).resourceValues(forKeys: [.volumeTotalCapacityKey, .volumeAvailableCapacityKey])
            if let total = v?.volumeTotalCapacity, let free = v?.volumeAvailableCapacity {
                used = (used ?? 0) + Int64(max(total - free, 0))
            }
        }
        return DiskInfo(
            identifier: identifier,
            mediaName: (d["MediaName"] as? String) ?? (d["IORegistryEntryName"] as? String) ?? "",
            size: (d["TotalSize"] as? NSNumber)?.int64Value ?? (d["Size"] as? NSNumber)?.int64Value ?? 0,
            isInternal: (d["Internal"] as? Bool) ?? true,
            isVirtual: ((d["VirtualOrPhysical"] as? String) ?? "") == "Virtual",
            busProtocol: (d["BusProtocol"] as? String) ?? "",
            volumes: vols,
            isWritableMedia: (d["WritableMedia"] as? Bool) ?? true,
            ownedByUser: FileManager.default.isWritableFile(atPath: "/dev/r\(identifier)"),
            deviceTreePath: (d["DeviceTreePath"] as? String) ?? "",
            volumeNames: names,
            usedBytes: used
        )
    }

    /// External physical disks only: internal disks are never offered.
    /// `includeDiskImages` adds attached disk images, for testing the whole flow without a real stick.
    public static func listExternal(includeDiskImages: Bool = false) throws -> [DiskInfo] {
        let l = try plist(includeDiskImages ? ["list", "-plist", "external"] : ["list", "-plist", "external", "physical"])
        let ids = (l["WholeDisks"] as? [String]) ?? []
        return ids.compactMap { try? info($0) }.filter { d in
            guard !d.isInternal, d.isWritableMedia else { return false }
            // Only disk images this user attached; never system images (simulator runtimes and the like).
            return d.isVirtual ? (includeDiskImages && d.ownedByUser) : true
        }
    }

    /// Hard safety checks before anything is erased.
    public static func checkWritable(_ disk: DiskInfo, minimumSize: Int64, allowDiskImage: Bool) throws {
        if disk.isInternal { throw StickError.unsafe("/dev/\(disk.identifier) is an internal disk.") }
        if disk.isVirtual && !allowDiskImage { throw StickError.unsafe("/dev/\(disk.identifier) is a disk image, not a USB stick.") }
        if disk.isVirtual && !disk.ownedByUser { throw StickError.unsafe("/dev/\(disk.identifier) is a system disk image.") }
        if !disk.isWritableMedia { throw StickError.unsafe("/dev/\(disk.identifier) is read-only (is the stick's lock switch on?).") }
        if disk.volumes.contains("/") || disk.volumes.contains(where: { $0.hasPrefix("/System") }) {
            throw StickError.unsafe("/dev/\(disk.identifier) holds the running system.")
        }
        if disk.size < minimumSize {
            throw StickError.unsafe("/dev/\(disk.identifier) is \(disk.sizeText); this stick needs at least \(ByteCountFormatter.string(fromByteCount: minimumSize, countStyle: .decimal)).")
        }
        if disk.size > 512_000_000_000 && !disk.isVirtual {
            throw StickError.unsafe("/dev/\(disk.identifier) is \(disk.sizeText): too big for a USB stick, refusing in case it is a backup drive.")
        }
    }

    /// Mount point of the first partition, waiting for macOS to auto-mount it.
    public static func mountPoint(of identifier: String, timeout: TimeInterval = 20) throws -> URL {
        let deadline = Date().addingTimeInterval(timeout)
        var triedMount = false
        while Date() < deadline {
            if let d = try? plist(["info", "-plist", identifier + "s1"]),
               let mp = d["MountPoint"] as? String, !mp.isEmpty {
                return URL(fileURLWithPath: mp)
            }
            if !triedMount, Date().addingTimeInterval(timeout - 5) > deadline {
                triedMount = true
                _ = try? Shell.run("/usr/sbin/diskutil", ["mountDisk", identifier])
            }
            Thread.sleep(forTimeInterval: 0.5)
        }
        throw StickError.disk("The stick's partition (\(identifier)s1) did not mount.")
    }

    /// Unmounts and mounts the disk again, so reads after this come from the stick and not from
    /// what macOS still holds in memory from the writes.
    public static func remount(_ identifier: String) throws -> URL {
        let dev = "/dev/\(identifier)"
        var r = try Shell.run("/usr/sbin/diskutil", ["unmountDisk", dev])
        if r.status != 0 { r = try Shell.run("/usr/sbin/diskutil", ["unmountDisk", "force", dev]) }
        guard r.status == 0 else {
            throw StickError.verify(["Could not unmount the stick to read it back: \(r.err.trimmingCharacters(in: .whitespacesAndNewlines))"])
        }
        _ = try? Shell.run("/usr/sbin/diskutil", ["mountDisk", dev])
        return try mountPoint(of: identifier)
    }
}

public enum StickError: LocalizedError, Sendable {
    case disk(String), unsafe(String), blocked([String]), verify([String]), template(String)

    public var errorDescription: String? {
        switch self {
        case .disk(let m), .unsafe(let m), .template(let m): return m
        case .blocked(let list): return "Not written:\n" + list.joined(separator: "\n")
        case .verify(let list): return "VERIFY FAILED, do not use this stick:\n" + list.joined(separator: "\n")
        }
    }
}
