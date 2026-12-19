import Foundation
import Testing
@testable import StickFlashCore

@Suite struct WipeTests {
    private func script(_ name: String, _ data: Data) throws -> URL {
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent("sf-wipe-\(UUID().uuidString)")
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        let url = dir.appendingPathComponent(name)
        try data.write(to: url)
        return url
    }

    @Test func menuWarnsAboutWhatTheScriptErases() throws {
        #expect(StickPlanner.wipeLevel(try script("FLASH.BAT", Data("afudos %1 /P /B /N /K /R /ME\r\n".utf8))) == 3)
        #expect(StickPlanner.wipeLevel(try script("AMI.BAT", Data("AFUDOSU.EXE %1 /P /B /N /K /R /FDT /MER /OPR\r\n".utf8))) == 3)
        #expect(StickPlanner.wipeLevel(try script("AMI_2.BAT", Data("AFUDOSU.EXE %1 /P /B /N /K /R\r\n".utf8))) == 2)
    }

    /// Supermicro's H13 script is UTF-16 and only prints its usage text unless it gets the BMC login.
    @Test func readsUTF16Scripts() throws {
        let login = "echo * Usage: flash.nsh <BMC Username> <BMC Password> <BIOS Filename>\r\n"
        let url = try script("flash.nsh", Data([0xFF, 0xFE]) + login.data(using: .utf16LittleEndian)!)
        #expect(StickPlanner.needsBMCLogin(url.deletingLastPathComponent()))
        let plain = try script("flash.nsh", Data("afuefix64.efi %1 /P /B /N /K /R /ME\r\n".utf8))
        #expect(!StickPlanner.needsBMCLogin(plain.deletingLastPathComponent()))
        let bypass = try script("f.nsh", Data([0xFF, 0xFE]) + "AfuEfix64.efi a.rom /P /X\r\n".data(using: .utf16LittleEndian)!)
        #expect(LibraryScanner.boardCheckBypassScripts(in: bypass.deletingLastPathComponent()) == ["f.nsh"])
    }
}

/// Gigabyte's /FAB script only works with Gigabyte's own tool.
@Suite struct GigabyteToolTests {
    @Test func needsItsOwnTool() throws {
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        try FileManager.default.createDirectory(at: dir.appendingPathComponent("SPI_UPD"), withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: dir) }
        try "SPI_UPD\\AfuEfix64.efi SPI_UPD\\image.bin /FAB /p /n /k /capsule".write(to: dir.appendingPathComponent("f.nsh"), atomically: true, encoding: .utf8)
        #expect(StickPlanner.needsGigabyteTool(dir, script: "f.nsh"))
        try "SPI_UPD\\AfuEfix64.efi flash_T.rom /p /b /n /k /l".write(to: dir.appendingPathComponent("g.nsh"), atomically: true, encoding: .utf8)
        #expect(!StickPlanner.needsGigabyteTool(dir, script: "g.nsh"))
        try Data([1]).write(to: dir.appendingPathComponent("SPI_UPD/AfuEfix64.efi"))
        #expect(!StickPlanner.needsGigabyteTool(dir, script: "f.nsh"))
    }
}
