import AppKit
import Observation
import StickFlashCore

@Observable @MainActor
final class LibraryModel {
    var root: URL {
        didSet { UserDefaults.standard.set(root.path, forKey: "libraryPath") }
    }
    var results: [ScanResult] = []
    /// The board shown in the middle, or `overview`.
    var selection: ScanResult.ID? = LibraryModel.overview
    static let overview = "overview"
    /// Goes up on every scan, so anything worked out from the files is worked out again.
    var scanCount = 0
    var searchText = ""
    var editingBoard = false
    var isScanning = false
    var hasScanned = false
    var errorMessage: String?
    /// Boards edited in the app but not yet saved to stickflash.json.
    var dirty: Set<ScanResult.ID> = []
    /// Versions whose BIOS image isn't in the folder, as of the last scan or edit.
    private var missingImages: Set<String> = []
    /// Boards with a step to do before the flash, or a BMC file that isn't theirs.
    private(set) var readFirst: Set<ScanResult.ID> = []

    var allowDiskImages: Bool {
        get { UserDefaults.standard.bool(forKey: "AllowDiskImages") }
        set { UserDefaults.standard.set(newValue, forKey: "AllowDiskImages") }
    }

    init() {
        let saved = UserDefaults.standard.string(forKey: "libraryPath")
        root = URL(fileURLWithPath: saved ?? NSHomeDirectory() + "/Documents/Work/Firmware")
    }

    static func key(_ result: ScanResult, _ version: String) -> String { result.id + "#" + version }

    var libraryExists: Bool {
        var dir: ObjCBool = false
        return FileManager.default.fileExists(atPath: root.path, isDirectory: &dir) && dir.boolValue
    }

    var filtered: [ScanResult] {
        let q = searchText.trimmingCharacters(in: .whitespaces).lowercased()
        guard !q.isEmpty else { return results }
        return results.filter { r in
            ([r.catalog.board, r.catalog.vendor.rawValue] + r.catalog.aliases + r.catalog.bios.map(\.version))
                .contains { $0.lowercased().contains(q) }
        }
    }

    var grouped: [(Vendor, [ScanResult])] {
        let groups = Dictionary(grouping: filtered, by: \.catalog.vendor)
        return Vendor.allCases.compactMap { v in groups[v].map { (v, $0) } }
    }

    var selected: ScanResult? { results.first { $0.id == selection } }

    // MARK: Scanning

    func scan() {
        guard !isScanning else { return }
        isScanning = true
        errorMessage = nil
        let root = self.root
        Task {
            do {
                let found = try await Task.detached { try LibraryScanner(root: root).scan() }.value
                results = found
                dirty = []
                missingImages = []
                readFirst = []
                found.forEach(checkFiles)
                if let s = selection, !found.contains(where: { $0.id == s }) { selection = Self.overview }
                scanCount += 1
            } catch {
                results = []
                if libraryExists { errorMessage = "Could not read \(root.path): \(error.localizedDescription)" }
            }
            isScanning = false
            hasScanned = true
        }
    }

    func chooseLibrary() {
        let panel = NSOpenPanel()
        panel.canChooseDirectories = true
        panel.canChooseFiles = false
        panel.directoryURL = libraryExists ? root : URL(fileURLWithPath: NSHomeDirectory())
        panel.prompt = "Use This Folder"
        panel.message = "Choose the folder that holds the vendor folders (Supermicro, ASRock Rack, Gigabyte, MSI…)."
        if panel.runModal() == .OK, let url = panel.url {
            root = url
            selection = Self.overview
            scan()
        }
    }

    func checkFiles(_ result: ScanResult) {
        let steps = result.catalog.bios.contains { !VendorSteps.read(package: result.folder.appendingPathComponent($0.path), postFlash: []).before.isEmpty }
        if steps || result.catalog.bmc.contains(where: \.isWrongFile) { readFirst.insert(result.id) } else { readFirst.remove(result.id) }
        for entry in result.catalog.bios {
            let key = Self.key(result, entry.version)
            if entry.imageMissing(in: result.folder) { missingImages.insert(key) } else { missingImages.remove(key) }
        }
    }

    func isMissing(_ result: ScanResult, _ entry: BiosEntry) -> Bool { missingImages.contains(Self.key(result, entry.version)) }

    /// No BIOS here at all, or an image that has gone.
    func cantUse(_ result: ScanResult) -> Bool {
        result.catalog.bios.isEmpty || result.catalog.bios.contains { isMissing(result, $0) }
    }

    // MARK: Editing

    func update(_ id: ScanResult.ID, catalog: BoardCatalog) {
        guard let i = results.firstIndex(where: { $0.id == id }), results[i].catalog != catalog else { return }
        results[i].catalog = catalog
        dirty.insert(id)
        checkFiles(results[i])
    }

    func save(_ id: ScanResult.ID) {
        guard let i = results.firstIndex(where: { $0.id == id }) else { return }
        do {
            try CatalogStore.save(results[i].catalog, inBoardFolder: results[i].folder)
            results[i].isSaved = true
            results[i].newVersions = []
            dirty.remove(id)
        } catch {
            errorMessage = "Could not save stickflash.json: \(error.localizedDescription)"
        }
    }

    func reveal(_ result: ScanResult) {
        NSWorkspace.shared.activateFileViewerSelecting([result.folder])
    }
}
