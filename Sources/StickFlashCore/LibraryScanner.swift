import Foundation

/// One board folder after scanning: the catalog to use (saved or drafted) plus what the scanner noticed.
public struct ScanResult: Identifiable, Sendable {
    public var id: String { folder.path }
    public var folder: URL
    public var catalog: BoardCatalog
    /// True when the catalog came from a saved stickflash.json (your edits), false for a fresh draft.
    public var isSaved: Bool
    /// Versions the scanner found that the saved catalog does not list yet.
    public var newVersions: [String]
    public var warnings: [String]
    public var imageCandidates: [String]
    public var scripts: [String]
}

public struct LibraryScanner: Sendable {
    public var root: URL

    public init(root: URL) { self.root = root }

    static let skipNames: Set<String> = [".ds_store", "thumbs.db", "__macosx"]
    static let imageExtensions: Set<String> = ["bin", "rom", "ima"]
    static let scriptNames = ["flash.bat", "ami.bat", "ami_2.bat", "ami_1.bat", "flash.nsh", "f.nsh"]
    static let minImageSize = 1 << 20

    public func scan() throws -> [ScanResult] {
        let fm = FileManager.default
        var results: [ScanResult] = []
        for vendorURL in try subfolders(of: root) {
            let vendor = Vendor(folderName: vendorURL.lastPathComponent)
            for boardURL in try subfolders(of: vendorURL) {
                var result = scanBoard(folder: boardURL, vendor: vendor)
                let saved = boardURL.appendingPathComponent(BoardCatalog.fileName)
                if fm.fileExists(atPath: saved.path) {
                    do {
                        let existing = try CatalogStore.load(from: saved)
                        let known = Set(existing.bios.map(\.version))
                        let added = result.catalog.bios.filter { !known.contains($0.version) }
                        var merged = existing
                        merged.bios.append(contentsOf: added)
                        // BMC readiness is always re-checked from the files, never taken from a saved catalog.
                        merged.bmc = result.catalog.bmc
                        result.catalog = merged
                        result.isSaved = true
                        result.newVersions = added.map(\.version)
                    } catch {
                        result.warnings.insert("stickflash.json could not be read (\(error.localizedDescription)); showing a fresh draft.", at: 0)
                    }
                }
                results.append(result)
            }
        }
        return results.sorted {
            ($0.catalog.vendor.rawValue, $0.catalog.board) < ($1.catalog.vendor.rawValue, $1.catalog.board)
        }
    }

    // MARK: - One board

    public func scanBoard(folder: URL, vendor: Vendor) -> ScanResult {
        let name = FolderName(folder.lastPathComponent)
        let files = listFiles(in: folder)
        var warnings: [String] = []

        let images = files.filter { f in
            Self.imageExtensions.contains(f.url.pathExtension.lowercased())
                && f.size >= Self.minImageSize
                && !Self.isBMCName(f.url.lastPathComponent)
        }
        let scripts = files.filter { Self.scriptNames.contains($0.url.lastPathComponent.lowercased()) }
        let bmcFiles = files.filter { Self.isBMCName($0.url.lastPathComponent) && $0.url.pathExtension.lowercased() == "bin" }

        let version = name.biosVersion ?? "unknown"
        if name.biosVersion == nil { warnings.append("Folder name has no \"(BIOS x.y)\": version set to \"unknown\".") }

        var entry: BiosEntry?
        switch vendor {
        case .supermicro:
            entry = supermicroEntry(version: version, folder: folder, images: images, scripts: scripts, warnings: &warnings)
        case .gigabyte:
            entry = gigabyteEntry(version: version, folder: folder, images: images, scripts: scripts, warnings: &warnings)
        case .msi:
            entry = msiEntry(version: version, folder: folder, images: images, files: files, warnings: &warnings)
        case .asrockRack, .asrock:
            entry = asrockEntry(version: version, vendor: vendor, folder: folder, images: images, warnings: &warnings)
        case .unknown:
            warnings.append("Unknown vendor folder: set the recipe by hand.")
            if let image = images.first {
                entry = BiosEntry(version: version, path: relative(image.url.deletingLastPathComponent(), to: folder),
                                  image: image.url.lastPathComponent, boot: .uefi, recipe: .unknown)
            }
        }

        if var e = entry {
            if e.date == nil { e.date = Self.dateFromFileName(e.image) }
            if (vendor == .asrockRack || vendor == .asrock),
               version.range(of: #"^\d+\.\d+[A-Z]$"#, options: .regularExpression) != nil {
                e.status = .beta
                warnings.append("BIOS \(version) is a beta release.")
            }
            entry = e
        } else {
            warnings.append("No BIOS image found (looked for .bin/.rom/.ima over 1 MB).")
        }

        let package = entry.map { folder.appendingPathComponent($0.path).standardizedFileURL } ?? folder
        let bypass = Self.boardCheckBypassScripts(in: package)
        if !bypass.isEmpty {
            warnings.append("\(bypass.joined(separator: ", ")) \(bypass.count == 1 ? "runs" : "run") AFU with /X, which skips its check that the BIOS fits this board. StickFlash never runs \(bypass.count == 1 ? "it" : "them") and leaves \(bypass.count == 1 ? "it" : "them") off auto-flash sticks.")
        }

        var bmc: [BmcEntry] = []
        if let bmcVersion = name.bmcVersion {
            bmc.append(bmcEntry(version: bmcVersion, folder: folder, biosBoot: entry?.boot))
        }
        _ = bmcFiles

        let catalog = BoardCatalog(
            vendor: vendor,
            board: name.board,
            revision: name.revision,
            aliases: name.aliases,
            smbiosMatch: name.aliases,
            bios: entry.map { [$0] } ?? [],
            bmc: bmc,
            bootKey: vendor.defaultBootKey,
            setupKey: vendor.defaultSetupKey,
            postFlash: BoardCatalog.defaultPostFlash(for: vendor)
        )
        return ScanResult(folder: folder, catalog: catalog, isSaved: false, newVersions: [], warnings: warnings,
                          imageCandidates: images.map { relative($0.url, to: folder) },
                          scripts: scripts.map { relative($0.url, to: folder) })
    }

    // MARK: - Vendor rules

    private func supermicroEntry(version: String, folder: URL, images: [FileInfo], scripts: [FileInfo],
                                 warnings: inout [String]) -> BiosEntry? {
        let bats = scripts.filter { $0.url.pathExtension.lowercased() == "bat" }
        let nshs = scripts.filter { $0.url.pathExtension.lowercased() == "nsh" }

        let useDOS = !bats.isEmpty
        let pool = useDOS ? bats : nshs
        guard let script = Self.pickScript(pool) else {
            guard let image = images.first else { return nil }
            warnings.append("No vendor flash script found: set the command by hand.")
            return BiosEntry(version: version, path: relative(image.url.deletingLastPathComponent(), to: folder),
                             image: image.url.lastPathComponent, boot: .uefi, recipe: .unknown)
        }
        if pool.count > 1 {
            let names = pool.map(\.url.lastPathComponent).joined(separator: ", ")
            warnings.append("Several vendor scripts (\(names)); using \(script.url.lastPathComponent). Check the package readme for which one fits the board's current BIOS.")
        }
        if useDOS && !nshs.isEmpty {
            warnings.append("Package has DOS and UEFI flavors; using DOS (legacy) to match the NY1 stick.")
        }

        let packageDir = script.url.deletingLastPathComponent()
        let local = images.filter { $0.url.deletingLastPathComponent() == packageDir }
        guard let image = local.first ?? images.first else {
            warnings.append("Found \(script.url.lastPathComponent) but no BIOS image next to it.")
            return nil
        }
        if local.isEmpty {
            warnings.append("BIOS image is not in the same folder as \(script.url.lastPathComponent).")
        }
        let scriptName = script.url.lastPathComponent
        return BiosEntry(
            version: version,
            path: relative(packageDir, to: folder),
            image: image.url.lastPathComponent,
            boot: useDOS ? .legacy : .uefi,
            recipe: useDOS ? .supermicroAfudos : .supermicroUefi,
            script: scriptName,
            command: "\(scriptName) \(image.url.lastPathComponent)"
        )
    }

    private func gigabyteEntry(version: String, folder: URL, images: [FileInfo], scripts: [FileInfo],
                               warnings: inout [String]) -> BiosEntry? {
        // The top-level f.nsh is Gigabyte's entry point; it calls the AFU tool under SPI_UPD.
        let entryScripts = scripts.filter { $0.url.lastPathComponent.lowercased() == "f.nsh" }
            .sorted { $0.url.pathComponents.count < $1.url.pathComponents.count }
        guard let script = entryScripts.first ?? scripts.first else {
            warnings.append("No f.nsh found: set the command by hand.")
            return images.first.map {
                BiosEntry(version: version, path: relative($0.url.deletingLastPathComponent(), to: folder),
                          image: $0.url.lastPathComponent, boot: .uefi, recipe: .gigabyteUefi)
            }
        }
        let packageDir = script.url.deletingLastPathComponent()
        let refs = Self.referencedPaths(inScript: script.url)
        var found: [String] = []
        for ref in refs {
            let target = packageDir.appendingPathComponent(ref)
            if FileManager.default.fileExists(atPath: target.path) {
                if Self.imageExtensions.contains(target.pathExtension.lowercased()) { found.append(ref) }
            } else if !ref.lowercased().hasSuffix(".rom") || !ref.contains("_G") {
                // flash_G.rom is optional (guarded by "if exist" in the script).
                warnings.append("\(script.url.lastPathComponent) calls \(ref.replacingOccurrences(of: "/", with: "\\")), which is not in this folder (check the vendor zip, or the stick template must supply it).")
            }
        }
        let primary = found.first ?? images.first.map { relative($0.url, to: packageDir) }
        guard let image = primary else { return nil }
        return BiosEntry(
            version: version,
            path: relative(packageDir, to: folder),
            image: image,
            extraImages: found.count > 1 ? Array(found.dropFirst()) : nil,
            boot: .uefi,
            recipe: .gigabyteUefi,
            script: script.url.lastPathComponent,
            command: script.url.lastPathComponent
        )
    }

    private func msiEntry(version: String, folder: URL, images: [FileInfo], files: [FileInfo],
                          warnings: inout [String]) -> BiosEntry? {
        guard let image = images.first else { return nil }
        let dir = image.url.deletingLastPathComponent()
        warnings.append("MSI package has no flash script: the AFUEFI flags are StickFlash defaults; confirm them against the release notes.")
        warnings.append("Flash tool (AFUEFI64) is not in the package: the stick template must supply it.")
        var notes: String?
        if files.contains(where: { $0.url.pathExtension.lowercased() == "hpm" }) {
            notes = "An .hpm file is included: this BIOS can also be updated from the BMC web UI."
        }
        let name = image.url.lastPathComponent
        return BiosEntry(version: version, path: relative(dir, to: folder), image: name,
                         boot: .uefi, recipe: .msiAfuefi,
                         command: "AFUEFI64.EFI \(name) /P /B /N /K /L", notes: notes)
    }

    private func asrockEntry(version: String, vendor: Vendor, folder: URL, images: [FileInfo],
                             warnings: inout [String]) -> BiosEntry? {
        guard let image = images.first else { return nil }
        if images.count > 1 {
            warnings.append("Several images found; using \(image.url.lastPathComponent).")
        }
        return BiosEntry(
            version: version,
            path: relative(image.url.deletingLastPathComponent(), to: folder),
            image: image.url.lastPathComponent,
            boot: .uefi,
            recipe: .asrockrackAfuefi,
            command: "AfuEfix64.efi \(image.url.lastPathComponent) /P /B /N /K",
            notes: "Flashes from the UEFI shell with AFUEFI. Instant Flash (F6 at POST) also works with the file at the stick root."
        )
    }

    // MARK: - Helpers

    struct FileInfo: Sendable {
        var url: URL
        var size: Int
    }

    private func subfolders(of url: URL) throws -> [URL] {
        try FileManager.default.contentsOfDirectory(at: url, includingPropertiesForKeys: [.isDirectoryKey],
                                                    options: [.skipsHiddenFiles])
            .filter { (try? $0.resourceValues(forKeys: [.isDirectoryKey]).isDirectory) == true }
            .sorted { $0.lastPathComponent < $1.lastPathComponent }
    }

    /// All files under a board folder, skipping tool bundles and BMC trees that never go on a BIOS stick.
    private func listFiles(in folder: URL) -> [FileInfo] {
        let keys: [URLResourceKey] = [.isDirectoryKey, .fileSizeKey]
        guard let walker = FileManager.default.enumerator(at: folder, includingPropertiesForKeys: keys,
                                                          options: [.skipsHiddenFiles, .skipsPackageDescendants]) else {
            return []
        }
        var out: [FileInfo] = []
        for case let url as URL in walker {
            let name = url.lastPathComponent
            let lower = name.lowercased()
            let values = try? url.resourceValues(forKeys: Set(keys))
            if values?.isDirectory == true {
                if Self.skipNames.contains(lower) || Self.isSkippedFolder(name) { walker.skipDescendants() }
                continue
            }
            if Self.skipNames.contains(lower) { continue }
            out.append(FileInfo(url: url, size: values?.fileSize ?? 0))
        }
        return out.sorted { $0.url.path < $1.url.path }
    }

    static func isSkippedFolder(_ name: String) -> Bool {
        let lower = name.lowercased()
        return lower.hasPrefix("sum_") || lower == "tool" || lower == "biosubu" || lower == "rbu"
            || lower == "bmc" || lower.hasPrefix("bmc_")
    }

    static func isBMCName(_ name: String) -> Bool {
        let upper = name.uppercased()
        return upper.hasPrefix("BMC_") || upper.hasPrefix("REDFISH") || upper.hasPrefix("IPMI")
    }

    static func pickScript(_ scripts: [FileInfo]) -> FileInfo? {
        for wanted in scriptNames {
            if let hit = scripts.first(where: { $0.url.lastPathComponent.lowercased() == wanted }) { return hit }
        }
        return scripts.first
    }

    /// Paths a UEFI script points at: backslash paths and .rom/.bin/.efi tokens, as forward-slash relative paths.
    // MARK: - Board-check bypass (/X)

    static let scriptExtensions: Set<String> = ["bat", "nsh", "cmd"]

    /// Scripts in a vendor package (paths relative to `package`) that run AFU with /X. /X turns off AFU's
    /// check that the BIOS was built for this board, so StickFlash never runs these scripts itself.
    /// Comment lines and plain `echo` lines are ignored; skipped folders (Tool, RBU, BMC…) aren't read.
    public static func boardCheckBypassScripts(in package: URL) -> [String] {
        let fm = FileManager.default
        guard let walker = fm.enumerator(at: package, includingPropertiesForKeys: [.isDirectoryKey],
                                         options: [.skipsHiddenFiles]) else { return [] }
        var hits: [String] = []
        for case let url as URL in walker {
            if (try? url.resourceValues(forKeys: [.isDirectoryKey]).isDirectory) == true {
                if skipNames.contains(url.lastPathComponent.lowercased()) || isSkippedFolder(url.lastPathComponent) {
                    walker.skipDescendants()
                }
                continue
            }
            guard scriptExtensions.contains(url.pathExtension.lowercased()),
                  let text = scriptText(url), runsAfuWithX(text) else { continue }
            hits.append(String(url.standardizedFileURL.path.dropFirst(package.standardizedFileURL.path.count + 1)))
        }
        return hits.sorted()
    }

    /// Vendor scripts come as plain text or, like Supermicro's H13 ones, as UTF-16 with a byte order mark.
    static func scriptText(_ url: URL) -> String? {
        guard let d = try? Data(contentsOf: url) else { return nil }
        if d.starts(with: [0xFF, 0xFE]) || d.starts(with: [0xFE, 0xFF]) { return String(data: d, encoding: .utf16) }
        return String(data: d, encoding: .utf8) ?? String(data: d, encoding: .isoLatin1)
    }

    /// True when a script line that actually runs calls an AFU tool with a bare /X switch.
    static func runsAfuWithX(_ script: String) -> Bool {
        for raw in script.split(whereSeparator: \.isNewline) {
            let line = raw.trimmingCharacters(in: .whitespaces).lowercased()
            if line.hasPrefix("#") || line.hasPrefix("::") || line == "rem" || line.hasPrefix("rem ") || line.hasPrefix("rem\t") {
                continue
            }
            // `echo afudos … /x` only prints; `echo … >> AMI2.BAT` writes a script that will run.
            if (line.hasPrefix("echo") || line.hasPrefix("@echo")) && !line.contains(">") { continue }
            guard line.contains("afu") else { continue }
            if line.range(of: #"(^|[\s"])/x($|[\s"])"#, options: .regularExpression) != nil { return true }
        }
        return false
    }

    static func referencedPaths(inScript url: URL) -> [String] {
        guard let text = (try? String(contentsOf: url, encoding: .utf8))
                ?? (try? String(contentsOf: url, encoding: .isoLatin1)) else {
            return []
        }
        var refs: [String] = []
        for line in text.split(whereSeparator: \.isNewline) {
            let trimmed = line.trimmingCharacters(in: .whitespaces)
            if trimmed.hasPrefix("#") { continue }
            for raw in trimmed.split(whereSeparator: { $0 == " " || $0 == "\t" }) {
                let token = raw.trimmingCharacters(in: CharacterSet(charactersIn: "\"'"))
                let ext = (token as NSString).pathExtension.lowercased()
                guard token.contains("\\") || ["rom", "bin"].contains(ext) else { continue }
                guard ["rom", "bin", "efi"].contains(ext), !token.contains("%") else { continue }
                let path = token.replacingOccurrences(of: "\\", with: "/")
                if !refs.contains(path) { refs.append(path) }
            }
        }
        return refs
    }

    /// Supermicro names carry the build date: BIOS_X11SSLF-089A_20250425_3.6_STD.bin
    static func dateFromFileName(_ name: String) -> String? {
        guard let range = name.range(of: #"_(20\d{2})(\d{2})(\d{2})_"#, options: .regularExpression) else { return nil }
        let digits = name[range].filter(\.isNumber)
        let s = String(digits)
        return "\(s.prefix(4))-\(s.dropFirst(4).prefix(2))-\(s.suffix(2))"
    }

    // MARK: - BMC

    /// A BMC update goes on a stick only when one folder holds all of: the BMC image, the vendor's script
    /// that passes the image in (%1), and the tool that script calls; and the board's stick boots the mode
    /// that tool needs. Anything short of that stays a BMC web UI update, with the reason in `note`.
    func bmcEntry(version: String, folder: URL, biosBoot: BootMode?) -> BmcEntry {
        let fm = FileManager.default
        var images: [URL] = [], tools: [URL] = []
        if let walker = fm.enumerator(at: folder, includingPropertiesForKeys: [.fileSizeKey, .isDirectoryKey],
                                      options: [.skipsHiddenFiles, .skipsPackageDescendants]) {
            for case let u as URL in walker {
                let name = u.lastPathComponent, ext = u.pathExtension.lowercased()
                if (try? u.resourceValues(forKeys: [.isDirectoryKey]).isDirectory) == true {
                    if name.lowercased().hasPrefix("sum_") { walker.skipDescendants() }
                    continue
                }
                let size = (try? u.resourceValues(forKeys: [.fileSizeKey]).fileSize) ?? 0
                if Self.isBMCName(name) && ext == "bin" && size >= Self.minImageSize { images.append(u) }
                if Self.isBMCToolName(name) { tools.append(u) }
            }
        }
        var e = BmcEntry(version: version, path: images.first.map { relative($0, to: folder) })
        guard !images.isEmpty else {
            e.note = "No BMC image in the folder. Update it from the BMC web UI."
            return e
        }

        if let wrong = Self.wrongBMCChip(images[0], in: folder) {
            e.note = wrong
            return e
        }

        // Look for a complete set next to each image.
        var complete: [(dir: URL, image: String, script: String, tool: String)] = []
        for img in images {
            let dir = img.deletingLastPathComponent()
            let names = (try? fm.contentsOfDirectory(atPath: dir.path)) ?? []
            for script in names where ["nsh", "bat"].contains((script as NSString).pathExtension.lowercased()) {
                guard let text = try? String(contentsOf: dir.appendingPathComponent(script), encoding: .isoLatin1),
                      text.contains("%1") else { continue }
                let tokens = text.components(separatedBy: CharacterSet.whitespacesAndNewlines)
                if let tool = tokens.first(where: { t in
                    let l = t.lowercased()
                    return (l.hasSuffix(".efi") || l.hasSuffix(".exe")) && names.contains { $0.lowercased() == l }
                }), let real = names.first(where: { $0.lowercased() == tool.lowercased() }) {
                    complete.append((dir, img.lastPathComponent, script, real))
                }
            }
        }

        guard complete.count == 1, let c = complete.first else {
            if complete.count > 1 {
                e.note = "Several BMC scripts or images: StickFlash won't guess. Update it from the BMC web UI."
            } else if let t = tools.first {
                e.note = "Has \(t.lastPathComponent) but no vendor script next to the image that gives the command. Update it from the BMC web UI."
            } else {
                e.note = "No BMC flash tool in the package. Update it from the BMC web UI."
            }
            return e
        }
        var probe = e
        probe.tool = c.tool
        let needed = probe.toolBoot
        let stickBoot: BootMode = biosBoot == .legacy ? .legacy : .uefi
        if needed != stickBoot {
            e.note = "The BMC tool \(c.tool) needs \(needed == .uefi ? "the UEFI shell" : "DOS"), but this board's stick boots \(stickBoot == .uefi ? "UEFI" : "Legacy"). Update it from the BMC web UI."
            return e
        }
        if needed == .legacy, ![c.image, c.script, c.tool].allSatisfy(Self.isDOSName) {
            e.note = "BMC file names are too long for DOS. Update it from the BMC web UI."
            return e
        }
        e.method = "stick"
        e.folder = relative(c.dir, to: folder)
        e.image = c.image; e.script = c.script; e.tool = c.tool
        e.path = relative(c.dir.appendingPathComponent(c.image), to: folder)
        return e
    }

    /// A BMC image for one chip (AST2500) next to the maker's readme that lists another (AST2400) is the wrong download.
    static func wrongBMCChip(_ image: URL, in folder: URL) -> String? {
        func chips(_ s: String) -> Set<String> {
            var out: Set<String> = [], rest = Substring(s.uppercased())
            while let r = rest.range(of: #"AST2\d00"#, options: .regularExpression) { out.insert(String(rest[r])); rest = rest[r.upperBound...] }
            return out
        }
        guard let mine = chips(image.lastPathComponent).first,
              let walker = FileManager.default.enumerator(at: folder, includingPropertiesForKeys: nil, options: [.skipsHiddenFiles]) else { return nil }
        for case let u as URL in walker where u.lastPathComponent.lowercased().hasSuffix("software_package_readme.txt") {
            let listed = chips(scriptText(u) ?? "")
            if !listed.isEmpty, !listed.contains(mine) {
                return "Don't use this BMC file: it's for an \(mine) chip, but the maker's readme lists an \(listed.sorted().joined(separator: " or ")) one. Download the BMC firmware for this board again."
            }
        }
        return nil
    }

    static func isBMCToolName(_ name: String) -> Bool {
        let l = name.lowercased()
        guard l.hasSuffix(".efi") || l.hasSuffix(".exe") || !l.contains(".") else { return false }
        return ["auupdate", "adupdate", "alupdate", "awupdate", "socflash", "yafuflash", "fwupdate"].contains { l.hasPrefix($0) }
    }

    static func isDOSName(_ name: String) -> Bool {
        let parts = name.split(separator: ".", omittingEmptySubsequences: false)
        return parts.count <= 2 && (parts.first?.count ?? 9) <= 8 && (parts.count == 1 || parts[1].count <= 3)
    }

    private func relative(_ url: URL, to base: URL) -> String {
        let basePath = base.standardizedFileURL.path
        let path = url.standardizedFileURL.path
        guard path.hasPrefix(basePath) else { return path }
        let rest = path.dropFirst(basePath.count).drop { $0 == "/" }
        return rest.isEmpty ? "." : String(rest)
    }
}
