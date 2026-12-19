import Foundation
import Testing
@testable import StickFlashCore

@Suite struct FolderNameTests {
    @Test func biosAndBmc() {
        let n = FolderName("X11SSL-F (BIOS 3.6, BMC 1.74.11)")
        #expect(n.board == "X11SSL-F")
        #expect(n.biosVersion == "3.6")
        #expect(n.bmcVersion == "1.74.11")
        #expect(n.aliases == ["X11SSL-F"])
    }

    @Test func multipleBoards() {
        let n = FolderName("X10DRi-T + X10DRi (BIOS 3.4a)")
        #expect(n.aliases == ["X10DRi-T", "X10DRi"])
        #expect(n.biosVersion == "3.4a")
    }

    @Test func revision() {
        let n = FolderName("MZ33-AR1 rev 3.x (BIOS R26)")
        #expect(n.board == "MZ33-AR1")
        #expect(n.revision == "3.x")
        #expect(n.biosVersion == "R26")
    }

    @Test func stickNames() {
        #expect(StickNames.boardFolder(vendor: .supermicro, board: "X11SSL-F") == "X11SSL")
        #expect(StickNames.boardFolder(vendor: .asrockRack, board: "E3C242D4U2-2T", boot: .uefi) == "AR_E3C242D4")
        #expect(StickNames.versionFolder("3.4a") == "V34A")
        #expect(StickNames.versionFolder("R26") == "R26")
    }
}

@Suite struct ScannerFixtureTests {
    let root: URL

    init() throws {
        root = FileManager.default.temporaryDirectory.appendingPathComponent("stickflash-\(UUID().uuidString)")
        let image = Data(repeating: 0xAB, count: 1 << 20)
        func put(_ path: String, _ data: Data = Data("x".utf8)) throws {
            let url = root.appendingPathComponent(path)
            try FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
            try data.write(to: url)
        }
        try put("Supermicro/X10SRL-F (BIOS 3.4)/X10SRL1.609/X10SRL1.BIN", image)
        try put("Supermicro/X10SRL-F (BIOS 3.4)/X10SRL1.609/FLASH.BAT", Data("fdt -r 50\r\nfdt -mauto %1\r\n".utf8))
        try put("Supermicro/X10SRL-F (BIOS 3.4)/X10SRL1.609.zip")
        try put("ASRock Rack/TRX40D8-2N2T (BIOS 1.19F)/TRX40D8-2N2T_1.19F.ROM", image)
        try put("Gigabyte/MC13-LE3 (BIOS R23)/MC13-LE3_R23/f.nsh",
                Data("echo -off\r\nSPI_UPD\\AfuEfix64.efi SPI_UPD\\image.bin /FAB /p /n /k /capsule\r\n".utf8))
        try put("Gigabyte/MC13-LE3 (BIOS R23)/MC13-LE3_R23/SPI_UPD/image.bin", image)
        try put("Supermicro/X11SSL-F (BIOS 3.6, BMC 1.74.11)/BMC_X11AST2500_01.74.11.bin", image)
        try put("Supermicro/X11SSL-F (BIOS 3.6, BMC 1.74.11)/BIOS_X11SSLF-089A_20250425_3.6_STD/BIOS_X11SSLF-089A_20250425_3.6_STD.bin", image)
        try put("Supermicro/X11SSL-F (BIOS 3.6, BMC 1.74.11)/BIOS_X11SSLF-089A_20250425_3.6_STD/FLASH.BAT")
        try put("Supermicro/X11SSL-F (BIOS 3.6, BMC 1.74.11)/sum_2.14.0_Win_x86_64/big.bin", image)
    }

    func board(_ name: String, in results: [ScanResult]) throws -> ScanResult {
        try #require(results.first { $0.catalog.board == name })
    }

    @Test func supermicroDOS() throws {
        let r = try board("X10SRL-F", in: LibraryScanner(root: root).scan())
        let b = try #require(r.catalog.bios.first)
        #expect(b.recipe == .supermicroAfudos)
        #expect(b.boot == .legacy)
        #expect(b.path == "X10SRL1.609")
        #expect(b.image == "X10SRL1.BIN")
        #expect(b.command == "FLASH.BAT X10SRL1.BIN")
    }

    @Test func skipsBMCAndToolFolders() throws {
        let r = try board("X11SSL-F", in: LibraryScanner(root: root).scan())
        #expect(r.imageCandidates.count == 1)
        #expect(r.catalog.bios.first?.date == "2025-04-25")
        #expect(r.catalog.bmc.first?.version == "1.74.11")
        #expect(r.catalog.bmc.first?.path == "BMC_X11AST2500_01.74.11.bin")
    }

    @Test func asrockBetaIsInstantFlash() throws {
        let r = try board("TRX40D8-2N2T", in: LibraryScanner(root: root).scan())
        let b = try #require(r.catalog.bios.first)
        #expect(b.recipe == .asrockrackAfuefi)
        #expect(b.boot == .uefi)
        #expect(b.status == .beta)
    }

    @Test func gigabyteFlagsMissingTool() throws {
        let r = try board("MC13-LE3", in: LibraryScanner(root: root).scan())
        let b = try #require(r.catalog.bios.first)
        #expect(b.image == "SPI_UPD/image.bin")
        #expect(b.path == "MC13-LE3_R23")
        #expect(r.warnings.contains { $0.contains("AfuEfix64.efi") })
    }

    @Test func dateFromName() {
        #expect(LibraryScanner.dateFromFileName("BIOS_X11SSLF-089A_20250425_3.6_STD.bin") == "2025-04-25")
        #expect(LibraryScanner.dateFromFileName("X10SRL1.BIN") == nil)
    }

    @Test func savedCatalogWinsAndHashesAreIgnored() throws {
        let scanner = LibraryScanner(root: root)
        var r = try board("X10SRL-F", in: scanner.scan())
        r.catalog.bios[0].sha256 = String(repeating: "0", count: 64)
        r.catalog.bios[0].vendorChecksum16 = "0000"
        r.catalog.bootKey = "F12"
        try CatalogStore.save(r.catalog, inBoardFolder: r.folder)

        let again = try board("X10SRL-F", in: scanner.scan())
        #expect(again.isSaved)
        #expect(again.catalog.bootKey == "F12")
        #expect(again.catalog.bios[0].sha256 == String(repeating: "0", count: 64))
        func plan(_ e: BiosEntry) -> StickPlan {
            StickPlanner.plan([StickSelection(folder: again.folder, catalog: again.catalog, entry: e)], mode: .menu)
        }
        #expect(plan(again.catalog.bios[0]).blockers.isEmpty)
        #expect(!plan(again.catalog.bios[0]).warnings.contains { $0.lowercased().contains("hash") })

        var gone = again.catalog.bios[0]
        gone.image = "GONE.BIN"
        #expect(gone.imageMissing(in: again.folder))
        #expect(plan(gone).blockers.contains { $0.contains("isn't in the folder") })
    }
}

@Suite struct SafetyTests {
    func disk(onInternalBus: Bool = false, virtual: Bool = false, size: Int64 = 32_000_000_000, volumes: [String] = []) -> DiskInfo {
        DiskInfo(identifier: "disk9", mediaName: "Test", size: size, isInternal: onInternalBus, isVirtual: virtual,
                 busProtocol: "USB", volumes: volumes)
    }

    @Test func refusesUnsafeTargets() {
        #expect(throws: StickError.self) { try Disks.checkWritable(disk(onInternalBus: true), minimumSize: 1, allowDiskImage: true) }
        #expect(throws: StickError.self) { try Disks.checkWritable(disk(virtual: true), minimumSize: 1, allowDiskImage: false) }
        var systemImage = disk(virtual: true); systemImage.ownedByUser = false
        #expect(throws: StickError.self) { try Disks.checkWritable(systemImage, minimumSize: 1, allowDiskImage: true) }
        var locked = disk(); locked.isWritableMedia = false
        #expect(throws: StickError.self) { try Disks.checkWritable(locked, minimumSize: 1, allowDiskImage: false) }
        #expect(throws: StickError.self) { try Disks.checkWritable(disk(volumes: ["/"]), minimumSize: 1, allowDiskImage: false) }
        #expect(throws: StickError.self) { try Disks.checkWritable(disk(size: 1_000_000_000), minimumSize: 2_000_000_000, allowDiskImage: false) }
        #expect(throws: StickError.self) { try Disks.checkWritable(disk(size: 2_000_000_000_000), minimumSize: 1, allowDiskImage: false) }
        #expect(throws: Never.self) { try Disks.checkWritable(disk(), minimumSize: 1, allowDiskImage: false) }
    }

    @Test func rejectsBadIdentifiers() {
        #expect(throws: StickError.self) { try Disks.info("disk0s1;rm") }
        #expect(throws: StickError.self) { try Disks.info("/dev/disk4") }
    }

    @Test func dosNames() {
        #expect(StickNames.dosImageName("BIOS_X11SSLF-089A_20250425_3.6_STD.bin", board: "X11SSL-F", version: "3.6") == "X11SSL36.BIN")
        #expect(StickNames.dosImageName("X10SRL1.BIN", board: "X10SRL-F", version: "3.4") == "X10SRL1.BIN")
    }
}

@Suite struct AutoFlashTests {
    let fixture = try! ScannerFixtureTests()

    func selection(_ board: String) throws -> StickSelection {
        let r = try #require(try LibraryScanner(root: fixture.root).scan().first { $0.catalog.board == board })
        return StickSelection(folder: r.folder, catalog: r.catalog, entry: r.catalog.bios[0])
    }

    @Test func legacyAutoexec() throws {
        let plan = StickPlanner.plan([try selection("X10SRL-F")], mode: .auto)
        #expect(plan.blockers.isEmpty)
        let auto = try #require(plan.generated.first { $0.dest == "AUTOEXEC.BAT" }).text
        #expect(auto.contains("CD \\FW\\X10SRL\\V34"))
        #expect(auto.contains("CALL FLASH.BAT X10SRL1.BIN"))
        #expect(auto.contains("IF EXIST \\DONE.TXT GOTO DONE"))
        // Every run makes its own backup: a second server must never be flashed without one.
        #expect(auto.contains("SET BK=\\BACKUP\\X10SRL.ROM\nIF EXIST %BK% SET BK=\\BACKUP\\X10SRL.RO2\n"))
        #expect(auto.contains("IF EXIST %BK% GOTO BKFULL"))
        #expect(!auto.contains("GOTO FLASH"))
        #expect(auto.contains("IF NOT EXIST \\RESULT.TXT GOTO FIRST"))
        #expect(!auto.contains("/X"))
        // AFUDOS wants the file first: "/O<file>" only opens its help screen (seen in the boot test).
        #expect(auto.contains("AFUDOS.EXE %BK% /O") || auto.contains("AFUDOSU.EXE %BK% /O"))
        #expect(!auto.contains("/O%BK%"))
    }

    @Test func menuBackupPutsTheFileFirst() throws {
        let plan = StickPlanner.plan([try selection("X10SRL-F")], mode: .menu)
        let menu = try #require(plan.generated.first { $0.dest.hasSuffix("/MENU.TXT") }).text
        #expect(menu.contains("{BACKUP} /O"))
        #expect(!menu.contains("/O{BACKUP}"))
    }

    /// The menu program shows NOTE lines only inside an info entry (ACT=9).
    @Test func menuLabelKeepsBoardNamesMatchable() {
        func label(_ board: String, _ rev: String? = nil) -> String {
            StickPlanner.menuLabel(BoardCatalog(vendor: .asrock, board: board, revision: rev, aliases: [], smbiosMatch: [],
                                                bios: [], bootKey: "F11", setupKey: "DEL", postFlash: []))
        }
        #expect(label("WRX90 WS EVO") == "ASRock WRX90-WS-EVO")
        #expect(label("X10DRi-T + X10DRi") == "ASRock X10DRi-T + X10DRi")
        #expect(label("MZ33-AR1", "3.x") == "ASRock MZ33-AR1 rev 3.x")
    }

    @Test func menuNotesCanBeRead() throws {
        for board in ["X10SRL-F", "TRX40D8-2N2T"] {
            let plan = StickPlanner.plan([try selection(board)], mode: .menu)
            let menu = try #require(plan.generated.first { $0.dest.hasSuffix("/MENU.TXT") }).text
            #expect(menu.contains("NOTE="))
            #expect(menu.components(separatedBy: "ACT=9|").count == 2, "\(board) needs exactly one info entry")
        }
        let plan = StickPlanner.plan([try selection("X10SRL-F")], mode: .menu)
        let menu = try #require(plan.generated.first { $0.dest.hasSuffix("/MENU.TXT") }).text
        let firstAction = try #require(menu.split(separator: "\n").first { $0.hasPrefix("ACT=") })
        #expect(firstAction == "ACT=9|Read first: notes for this board|")
    }

    @Test func uefiStartup() throws {
        let plan = StickPlanner.plan([try selection("TRX40D8-2N2T")], mode: .auto)
        let nsh = try #require(plan.generated.first { $0.dest == "STARTUP.NSH" }).text
        #expect(nsh.contains("smbiosview -t 2"))
        #expect(nsh.contains("\\TOOLS\\AFUEFI\\AfuEfix64.efi TRX40D8-2N2T_1.19F.ROM /P /B /N /K"))
        #expect(nsh.contains("if not %lasterror% == 0x0 then"))
        // smbiosview fills the screen, so what the stick flashes has to come after it.
        let report = try #require(nsh.range(of: "smbiosview -t 2")), title = try #require(nsh.range(of: "This stick flashes:"))
        #expect(report.lowerBound < title.lowerBound)
        #expect(!plan.generated.contains { $0.dest == "AUTOEXEC.BAT" })
        // The menu has to stay reachable: the failure screen sends people there.
        #expect(plan.generated.contains { $0.dest == "MENU.NSH" && $0.text.contains("FWMENU.EFI") })
        #expect(nsh.contains("Type \\MENU.NSH"))
    }

    @Test func oneBoardOnly() throws {
        let plan = StickPlanner.plan([try selection("X10SRL-F"), try selection("TRX40D8-2N2T")], mode: .auto)
        #expect(!plan.blockers.isEmpty)
    }
}


@Suite struct BMCTests {
    func board(_ files: [String: String], boot: BootMode = .uefi) throws -> BmcEntry {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent("bmc-\(UUID().uuidString)")
        for (path, text) in files {
            let url = root.appendingPathComponent(path)
            try FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
            if text == "IMAGE" { try Data(count: 2 << 20).write(to: url) } else { try text.write(to: url, atomically: true, encoding: .utf8) }
        }
        defer { try? FileManager.default.removeItem(at: root) }
        return LibraryScanner(root: root).bmcEntry(version: "1.0", folder: root, biosBoot: boot)
    }

    @Test func completeUefiPackage() throws {
        let e = try board(["BMC/x/BMC_X11.bin": "IMAGE", "BMC/x/flash.nsh": "@ECHO OFF\r\nAuUpdate.efi -f %1\r\n", "BMC/x/AuUpdate.efi": "tool"])
        #expect(e.onStick)
        #expect(e.folder == "BMC/x" && e.tool == "AuUpdate.efi" && e.script == "flash.nsh")
    }
    @Test func imageOnlyStaysWeb() throws {
        let e = try board(["BMC_X11.bin": "IMAGE"])
        #expect(!e.onStick && e.note?.contains("No BMC flash tool") == true)
    }
    @Test func toolWithoutScriptStaysWeb() throws {
        let e = try board(["BMC/REDFISH_X10.bin": "IMAGE", "BMC/2.08/dos/AdUpdate.exe": "tool"], boot: .legacy)
        #expect(!e.onStick && e.note?.contains("AdUpdate.exe") == true)
    }
    @Test func bootMismatchStaysWeb() throws {
        let e = try board(["B/BMC_X.bin": "IMAGE", "B/flash.nsh": "AuUpdate.efi -f %1", "B/AuUpdate.efi": "t"], boot: .legacy)
        #expect(!e.onStick && e.note?.contains("UEFI shell") == true)
    }
    @Test func imageForAnotherChipIsCalledOut() throws {
        let readme = "BMC Firmware - BMC_X11AST2400-3101MS_20251128_1.79_STDsp.zip"
        let wrong = try board(["BMC_X11AST2500-4101MS.bin": "IMAGE", "X11SSL-F_Software_Package_Readme.txt": readme])
        #expect(!wrong.onStick && wrong.note?.hasPrefix("Don't use this BMC file: it's for an AST2500 chip") == true)
        let right = try board(["BMC_X11AST2400-3101MS.bin": "IMAGE", "X11SSL-F_Software_Package_Readme.txt": readme])
        #expect(right.note?.contains("No BMC flash tool") == true)
    }
    @Test func scriptMustTakeTheImage() throws {
        let e = try board(["B/BMC_X.bin": "IMAGE", "B/flash.nsh": "AuUpdate.efi -f BMC_X.bin", "B/AuUpdate.efi": "t"])
        #expect(!e.onStick)
    }
}

@Suite struct BoardCheckBypassTests {
    let root: URL

    init() throws {
        root = FileManager.default.temporaryDirectory.appendingPathComponent("stickflash-x-\(UUID().uuidString)")
        let image = Data(repeating: 0xCD, count: 1 << 20)
        func put(_ path: String, _ data: Data) throws {
            let url = root.appendingPathComponent(path)
            try FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
            try data.write(to: url)
        }
        // Like the MZ33-AR1: the board's own f.nsh is fine, a migration script next to it uses /x.
        let gb = "Gigabyte/MZ99-T (BIOS R01)/"
        try put(gb + "f.nsh", Data("echo -off\r\nAfuEfix64.efi flash_T.rom /p /b /n /k /l\r\n".utf8))
        try put(gb + "f_GtoT.nsh", Data("echo -off\r\nSPI_UPD\\AfuEfix64.efi flash_T.rom /p /b /n /k /x /l\r\n".utf8))
        try put(gb + "AfuEfix64.efi", Data("efi".utf8))
        try put(gb + "flash_T.rom", image)
        // A Supermicro package whose only flash script forces /X.
        let sm = "Supermicro/X99T-F (BIOS 1.0)/"
        try put(sm + "X99T.BIN", image)
        try put(sm + "FLASH.BAT", Data("@echo off\r\nrem afudos %1 /P /B /N\r\nafudos %1 /P /B /N /X\r\n".utf8))
    }

    func selection(_ board: String) throws -> (ScanResult, StickSelection) {
        let r = try #require(try LibraryScanner(root: root).scan().first { $0.catalog.board == board })
        return (r, StickSelection(folder: r.folder, catalog: r.catalog, entry: r.catalog.bios[0]))
    }

    @Test func spotsXOnlyInLinesThatRun() {
        #expect(LibraryScanner.runsAfuWithX("afudos %1 /P /B /N /X"))
        #expect(LibraryScanner.runsAfuWithX("  SPI_UPD\\AfuEfix64.efi a.rom /p /x /l"))
        #expect(LibraryScanner.runsAfuWithX("echo @afudosu.exe %1 /X >>AMI2.BAT"))   // writes a script that runs
        #expect(!LibraryScanner.runsAfuWithX("rem afudos %1 /X"))
        #expect(!LibraryScanner.runsAfuWithX("# afuefix64.efi %1 /x"))
        #expect(!LibraryScanner.runsAfuWithX(":: afudos %1 /X"))
        #expect(!LibraryScanner.runsAfuWithX("echo afudos %1 /X"))                   // only prints
        #expect(!LibraryScanner.runsAfuWithX("afudos %1 /P /B /N /K /R /ME"))
        #expect(!LibraryScanner.runsAfuWithX("afuefix64.efi a.rom /XYZ"))
        #expect(!LibraryScanner.runsAfuWithX("copy a.rom /x"))                       // not an AFU line
    }

    @Test func scannerWarns() throws {
        let (r, _) = try selection("MZ99-T")
        #expect(r.warnings.contains { $0.contains("f_GtoT.nsh") && $0.contains("/X") })
    }

    @Test func autoStickLeavesBypassScriptOff() throws {
        let (_, sel) = try selection("MZ99-T")
        let plan = StickPlanner.plan([sel], mode: .auto)
        #expect(plan.blockers.isEmpty)
        #expect(!plan.copies.contains { $0.dest.lowercased().hasSuffix("f_gtot.nsh") })
        #expect(plan.copies.contains { $0.dest.hasSuffix("/f.nsh") })
    }

    @Test func menuStickKeepsItWithANote() throws {
        let (_, sel) = try selection("MZ99-T")
        let plan = StickPlanner.plan([sel], mode: .menu)
        #expect(plan.blockers.isEmpty)
        #expect(plan.copies.contains { $0.dest.hasSuffix("/f_GtoT.nsh") })
        let menu = try #require(plan.generated.first { $0.dest.hasSuffix("/MENU.TXT") }).text
        #expect(menu.hasPrefix("NOTE=f_GtoT.nsh skip the board check (/X)."))
        #expect(!menu.split(separator: "\n").contains { $0.hasPrefix("ACT=") && $0.lowercased().contains("f_gtot") })
    }

    @Test func flashEntryThatForcesXIsBlocked() throws {
        let (_, sel) = try selection("X99T-F")
        #expect(StickPlanner.plan([sel], mode: .menu).blockers.contains { $0.contains("FLASH.BAT") || $0.contains("flash.bat") })
        #expect(!StickPlanner.plan([sel], mode: .auto).blockers.isEmpty)
    }
}

@Suite struct DiskIdentityTests {
    let picked = DiskInfo(identifier: "disk12", mediaName: "SanDisk 3.2Gen1", size: 61_524_148_224, isInternal: false,
                          isVirtual: false, busProtocol: "USB", volumes: ["/Volumes/DEBIAN 13_5"],
                          deviceTreePath: "IODeviceTree:/usb-drd1-port-ss@01200000", volumeNames: ["DEBIAN 13_5"],
                          usedBytes: 4_220_000_000)

    @Test func sameStickAfterUnmount() {
        var now = picked
        now.volumes = []
        now.usedBytes = nil
        #expect(now.isSameDevice(as: picked))
    }

    @Test func swappedStickIsCaught() {
        var other = picked; other.size = 32_000_000_000
        #expect(!other.isSameDevice(as: picked))
        other = picked; other.mediaName = "Kingston DataTraveler"
        #expect(!other.isSameDevice(as: picked))
        other = picked; other.deviceTreePath = "IODeviceTree:/usb-drd0-port-hs@00100000"
        #expect(!other.isSameDevice(as: picked))
        #expect(throws: StickError.self) { try StickWriter.requireSameDevice(other, as: picked) }
    }

    @Test func confirmTextNamesTheContents() {
        #expect(picked.contentsText == "Holds “DEBIAN 13_5” (4.22 GB used).")
        var empty = picked; empty.volumeNames = []; empty.usedBytes = nil
        #expect(empty.contentsText == "No volumes found on it.")
    }
}
