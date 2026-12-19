import Foundation

/// Board maker. Raw values are the folder names used in the firmware library.
public enum Vendor: String, Codable, CaseIterable, Sendable {
    case supermicro = "Supermicro"
    case asrockRack = "ASRock Rack"
    case asrock = "ASRock"
    case gigabyte = "Gigabyte"
    case msi = "MSI"
    case unknown = "Unknown"

    public init(folderName: String) {
        self = Vendor.allCases.first { $0.rawValue.caseInsensitiveCompare(folderName) == .orderedSame } ?? .unknown
    }

    /// Key that opens the one-time boot menu during POST.
    public var defaultBootKey: String {
        switch self {
        case .gigabyte: return "F12"
        default: return "F11"
        }
    }

    public var defaultSetupKey: String { "DEL" }
}

/// How the stick has to boot for this flash.
public enum BootMode: String, Codable, CaseIterable, Sendable {
    case legacy      // FreeDOS, Legacy/CSM boot
    case uefi        // UEFI shell, Secure Boot off
    case filesOnly = "files-only" // plain FAT32, flashed from inside BIOS setup

    public var displayName: String {
        switch self {
        case .legacy: return "Legacy (FreeDOS)"
        case .uefi: return "UEFI shell"
        case .filesOnly: return "Files only"
        }
    }
}

/// A known way to flash a board family. See STICKFLASH-DESIGN.md section 4.
public enum Recipe: String, Codable, CaseIterable, Sendable {
    case supermicroAfudos = "supermicro-afudos"
    case supermicroUefi = "supermicro-uefi"
    case asrockrackInstant = "asrockrack-instant"
    case asrockrackAfuefi = "asrockrack-afuefi"
    case asrockInstant = "asrock-instant"
    case gigabyteUefi = "gigabyte-uefi"
    case msiAfuefi = "msi-afuefi"
    case unknown

    public var bootMode: BootMode {
        switch self {
        case .supermicroAfudos: return .legacy
        case .asrockrackInstant, .asrockInstant: return .filesOnly
        case .supermicroUefi, .asrockrackAfuefi, .gigabyteUefi, .msiAfuefi, .unknown: return .uefi
        }
    }

    public var displayName: String {
        switch self {
        case .supermicroAfudos: return "Supermicro AFUDOS (FreeDOS)"
        case .supermicroUefi: return "Supermicro UEFI flash.nsh"
        case .asrockrackInstant: return "ASRock Rack Instant Flash"
        case .asrockrackAfuefi: return "ASRock AFUEFI (UEFI shell)"
        case .asrockInstant: return "ASRock Instant Flash"
        case .gigabyteUefi: return "Gigabyte UEFI script"
        case .msiAfuefi: return "MSI AFUEFI"
        case .unknown: return "Unknown, set by hand"
        }
    }

    /// Lower is easier for the person at the server: Instant Flash < UEFI script < DOS.
    public var easiestRank: Int {
        switch bootMode {
        case .filesOnly: return 0
        case .uefi: return 1
        case .legacy: return 2
        }
    }
}

public enum ReleaseStatus: String, Codable, CaseIterable, Sendable {
    case release, beta, final
}

// MARK: - Catalog (stickflash.json)

public struct BiosEntry: Codable, Equatable, Identifiable, Sendable {
    public var id: String { version }
    public var version: String
    public var date: String?
    public var status: ReleaseStatus
    /// Folder (relative to the board folder) that gets copied to the stick.
    public var path: String
    /// Image file, relative to `path`.
    public var image: String
    /// Extra images the recipe needs (e.g. Gigabyte flash_G.rom), relative to `path`.
    public var extraImages: [String]?
    public var sha256: String?
    /// Where the trusted hash came from. "self" means it was only recorded by StickFlash.
    public var sha256Source: String?
    /// Vendor 16-bit checksum (e.g. MSI checksum.txt), hex.
    public var vendorChecksum16: String?
    public var boot: BootMode
    public var recipe: Recipe
    /// Vendor script to run, relative to `path` (FLASH.BAT, ami.bat, flash.nsh, f.nsh).
    public var script: String?
    /// The full command the stick runs, for reference and auto-flash.
    public var command: String?
    public var vendorUrl: String?
    public var notes: String?

    public init(version: String, date: String? = nil, status: ReleaseStatus = .release, path: String, image: String,
                extraImages: [String]? = nil, sha256: String? = nil, sha256Source: String? = nil,
                vendorChecksum16: String? = nil, boot: BootMode, recipe: Recipe, script: String? = nil,
                command: String? = nil, vendorUrl: String? = nil, notes: String? = nil) {
        self.version = version; self.date = date; self.status = status; self.path = path; self.image = image
        self.extraImages = extraImages; self.sha256 = sha256; self.sha256Source = sha256Source
        self.vendorChecksum16 = vendorChecksum16; self.boot = boot; self.recipe = recipe; self.script = script
        self.command = command; self.vendorUrl = vendorUrl; self.notes = notes
    }
}

public struct BmcEntry: Codable, Equatable, Identifiable, Sendable {
    public var id: String { version }
    public var version: String
    public var path: String?
    /// "stick" when the package has everything to flash from a stick, else "bmc-web".
    public var method: String
    /// Set only when method == "stick": the folder (relative to the board folder) holding the vendor
    /// script, the tool it calls and the image, all three checked by the scanner.
    public var folder: String?
    public var image: String?
    public var script: String?
    public var tool: String?
    /// Why it can't go on a stick (method "bmc-web").
    public var note: String?

    public init(version: String, path: String?, method: String = "bmc-web") {
        self.version = version; self.path = path; self.method = method
    }

    public var onStick: Bool { method == "stick" && folder != nil && image != nil && script != nil && tool != nil }
    /// The scanner found that the image is for another BMC chip.
    public var isWrongFile: Bool { note?.hasPrefix("Don't use") ?? false }
    /// "uefi" for an .efi tool, "legacy" for a DOS .exe.
    public var toolBoot: BootMode { (tool ?? "").lowercased().hasSuffix(".efi") ? .uefi : .legacy }
}

public struct BoardCatalog: Codable, Equatable, Sendable {
    public var schema: Int
    public var vendor: Vendor
    public var board: String
    public var revision: String?
    public var aliases: [String]
    public var smbiosMatch: [String]
    public var bios: [BiosEntry]
    public var bmc: [BmcEntry]
    public var bootKey: String
    public var setupKey: String
    public var postFlash: [String]
    public var recovery: String?

    public static let currentSchema = 1
    public static let fileName = "stickflash.json"

    public init(vendor: Vendor, board: String, revision: String? = nil, aliases: [String], smbiosMatch: [String],
                bios: [BiosEntry], bmc: [BmcEntry] = [], bootKey: String, setupKey: String,
                postFlash: [String], recovery: String? = nil) {
        self.schema = Self.currentSchema
        self.vendor = vendor; self.board = board; self.revision = revision; self.aliases = aliases
        self.smbiosMatch = smbiosMatch; self.bios = bios; self.bmc = bmc; self.bootKey = bootKey
        self.setupKey = setupKey; self.postFlash = postFlash; self.recovery = recovery
    }

    public var displayName: String {
        revision.map { "\(board) rev \($0)" } ?? board
    }

    public static func defaultPostFlash(for vendor: Vendor) -> [String] {
        [
            "AC power-cycle: pull both power cords for 30 seconds, then plug back in",
            "Enter setup (\(vendor.defaultSetupKey)) and load optimized defaults, then save",
            "Check the BIOS version on the setup main page",
            "Set date and time",
        ]
    }
}

extension BiosEntry {
    /// The one file check there is: no image, nothing to put on a stick. Hashes aren't compared with anything.
    public func imageMissing(in boardFolder: URL) -> Bool {
        !FileManager.default.fileExists(atPath: boardFolder.appendingPathComponent(path).appendingPathComponent(image).path)
    }
}
