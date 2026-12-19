import Foundation

/// Parses library folder names like
/// `X11SSL-F (BIOS 3.6, BMC 1.74.11)`, `X10DRi-T + X10DRi (BIOS 3.4a)`, `MZ33-AR1 rev 3.x (BIOS R26)`.
public struct FolderName: Equatable, Sendable {
    public var board: String
    public var revision: String?
    public var aliases: [String]
    public var biosVersion: String?
    public var bmcVersion: String?

    public init(_ name: String) {
        var head = name.trimmingCharacters(in: .whitespaces)
        var bios: String?
        var bmc: String?

        if let open = head.lastIndex(of: "("), head.hasSuffix(")") {
            let inner = head[head.index(after: open)..<head.index(before: head.endIndex)]
            for part in inner.split(separator: ",") {
                let words = part.trimmingCharacters(in: .whitespaces).split(separator: " ", maxSplits: 1)
                guard words.count == 2 else { continue }
                let value = String(words[1]).trimmingCharacters(in: .whitespaces)
                switch words[0].uppercased() {
                case "BIOS": bios = value
                case "BMC", "IPMI": bmc = value
                default: break
                }
            }
            head = String(head[..<open]).trimmingCharacters(in: .whitespaces)
        }

        var revision: String?
        if let range = head.range(of: #"\s+rev\.?\s+(\S+)$"#, options: [.regularExpression, .caseInsensitive]) {
            let tail = head[range].split(separator: " ").last.map(String.init)
            revision = tail
            head = String(head[..<range.lowerBound])
        }

        self.board = head
        self.revision = revision
        self.aliases = head.components(separatedBy: "+")
            .map { $0.trimmingCharacters(in: .whitespaces) }
            .filter { !$0.isEmpty }
        self.biosVersion = bios
        self.bmcVersion = bmc
    }
}

/// 8.3-safe folder names for the stick, e.g. `\FW\X11SSL\V36`, `\UEFI\AR_E3C242\V250`.
public enum StickNames {
    /// Legacy (DOS) folders must stay 8 characters; UEFI folders get a vendor prefix like the NY1 stick.
    public static func boardFolder(vendor: Vendor, board: String, boot: BootMode = .legacy) -> String {
        let first = board.components(separatedBy: "+").first ?? board
        let base = first.components(separatedBy: "-").first ?? first
        let cleaned = base.uppercased().filter { $0.isLetter || $0.isNumber }
        if boot == .legacy { return String(cleaned.prefix(8)) }
        switch vendor {
        case .asrockRack, .asrock: return "AR_" + String(cleaned.prefix(8))
        case .gigabyte: return "GB_" + String(cleaned.prefix(8))
        case .msi: return "MS_" + String(cleaned.prefix(8))
        case .supermicro: return "SM_" + String(cleaned.prefix(8))
        case .unknown: return String(cleaned.prefix(8))
        }
    }

    /// DOS 8.3 name for an image: keeps it if already valid, else BOARD+VERSION like NY1 (X11SSL36.BIN).
    public static func dosImageName(_ name: String, board: String, version: String) -> String {
        let ns = name as NSString
        let stem = ns.deletingPathExtension, ext = ns.pathExtension
        let valid = !stem.isEmpty && stem.count <= 8 && ext.count <= 3
            && (stem + ext).allSatisfy { $0.isASCII && ($0.isLetter || $0.isNumber || $0 == "_" || $0 == "-") }
        if valid { return name.uppercased() }
        let v = version.uppercased().filter { $0.isLetter || $0.isNumber }
        let b = boardFolder(vendor: .supermicro, board: board, boot: .legacy)
        let head = String(b.prefix(max(1, 8 - min(v.count, 3))))
        return head + String(v.prefix(3)) + ".BIN"
    }

    public static func versionFolder(_ version: String) -> String {
        let cleaned = version.uppercased().filter { $0.isLetter || $0.isNumber }
        if cleaned.first?.isLetter == true { return String(cleaned.prefix(8)) }
        return "V" + String(cleaned.prefix(7))
    }
}
