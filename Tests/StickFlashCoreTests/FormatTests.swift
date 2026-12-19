import Foundation
import Testing
@testable import StickFlashCore

@Suite struct FormatTests {
    /// Makes the start of a disk in a temporary file and hands back its bytes.
    private func disk(_ sectors: Int, files: [FatDisk.File] = [], boot: (mbr: Data, sector: Data)? = nil, gpt: [UInt8]? = nil) throws -> [UInt8] {
        let url = FileManager.default.temporaryDirectory.appendingPathComponent("fmt-\(UUID().uuidString).img")
        var end = Data()
        defer { try? FileManager.default.removeItem(at: url) }
        end = try FatDisk.make(url, sectors: sectors, label: "TEST", files: files, boot: boot, gpt: gpt, serial: 0x12345678, date: Date(timeIntervalSince1970: 1_700_000_000))
        #expect(end.count == 1 << 20)
        return [UInt8](try Data(contentsOf: url)) + [UInt8](end)
    }
    private func le32(_ b: [UInt8], _ at: Int) -> Int { (0..<4).reduce(0) { $0 | Int(b[at + $1]) << (8 * $1) } }

    @Test(arguments: [64_000_000, 1_000_341_504, 16_008_609_792, 61_865_984_000, 500_107_862_016])
    func everySizeIsValidFat32(bytes: Int) throws {
        let l = try FatDisk.layout(sectors: bytes / 512)
        #expect(l.clusters >= 65_525 && l.clusters < 0x0FFF_FFF5)
        #expect(l.fat * 128 >= l.clusters + 2)                  // the table covers every cluster
        #expect((l.start + l.data) % 2048 == 0)                 // files start on a 1 MiB boundary
        #expect(l.start + l.count + 2048 <= bytes / 512)        // room for the spare GPT
        #expect(l.reserved >= 32 && l.reserved < 65_536)
    }

    @Test func tooSmallIsRefused() { #expect(throws: StickError.self) { try FatDisk.layout(sectors: 40_000) } }

    @Test func blankStickIsNotBootable() throws {
        let b = try disk(2_000_000)
        #expect(b[446] == 0 && b[450] == 0x0C && b[510] == 0x55 && b[511] == 0xAA)
        #expect(String(decoding: b[0..<446], as: UTF8.self).contains("can't start a computer"))
        #expect(Array(b[2048 * 512 + 82..<2048 * 512 + 87]) == Array("FAT32".utf8))
    }

    @Test func freedosFilesAreWhereTheTableSays() throws {
        let kernel = Data((0..<10_000).map { UInt8($0 % 251) })
        let code = Data([UInt8](repeating: 0xCC, count: 512))
        let b = try disk(2_000_000, files: [.init(path: "KERNEL.SYS", data: kernel), .init(path: "LOCALE/KEYB.EXE", data: Data([1, 2, 3]))], boot: (code, code))
        let l = try FatDisk.layout(sectors: 2_000_000), vbr = 2048 * 512, root = (l.start + l.data) * 512
        #expect(b[446] == 0x80 && b[0] == 0xCC && b[vbr + 90] == 0xCC)          // active, with the boot code kept
        #expect(b[vbr..<vbr + 512] == b[vbr + 6 * 512..<vbr + 7 * 512])          // spare boot sector
        #expect(Array(b[root + 64..<root + 75]) == Array("KERNEL  SYS".utf8))
        let first = Int(b[root + 64 + 26]) | Int(b[root + 64 + 27]) << 8
        let at = (l.start + l.data + (first - 2) * l.cluster) * 512
        #expect(Data(b[at..<at + kernel.count]) == kernel)
        #expect(le32(b, root + 64 + 28) == kernel.count)
        let fat = (l.start + l.reserved) * 512
        #expect(le32(b, fat + first * 4) == first + 1)                          // 10,000 bytes take three 4 KB clusters
        #expect(le32(b, fat + (first + 2) * 4) == 0x0FFF_FFFF)
    }

    @Test func gptHasBothCopies() throws {
        let b = try disk(2_000_000, gpt: [UInt8](1...16))
        #expect(b[450] == 0xEE && Array(b[512..<520]) == Array("EFI PART".utf8) && Array(b[b.count - 512..<b.count - 504]) == Array("EFI PART".utf8))
        for at in [512, b.count - 512] {
            var h = Array(b[at..<at + 92])
            let crc = le32(h, 16)
            h.replaceSubrange(16..<20, with: [0, 0, 0, 0])
            #expect(FatDisk.crc32(h) == crc)
        }
        #expect(FatDisk.crc32(Array("123456789".utf8)) == 0xCBF4_3926)
    }

    @Test func choicesThatCantWorkAreCorrected() {
        #expect(FormatOptions(boot: .freedos, scheme: .gpt, fileSystem: .exfat, name: "My dos: stick!").checked == FormatOptions(boot: .freedos, name: "MY DOS STIC"))
        #expect(FormatOptions(boot: .uefiShell, scheme: .gpt, fileSystem: .exfat).checked.fileSystem == .fat32)
        #expect(FormatOptions(name: "  ").checked.name == "USB STICK")
        #expect(FormatOptions.cleanName("a\"; rm $(x)") == "A RM X")
    }

    @Test func discsThatCantWorkAreRefused() {
        #expect(throws: StickError.self) { try StickFormatter.checkDisc([("isolinux/isolinux.bin", 1)], "x.iso") }
        #expect(throws: StickError.self) { try StickFormatter.checkDisc([("efi/boot/bootx64.efi", 1), ("sources/install.wim", 5_000_000_000)], "x.iso") }
        #expect(throws: Never.self) { try StickFormatter.checkDisc([("EFI/BOOT/BOOTX64.EFI", 1)], "x.iso") }
    }

    /// The Windows app's FatDisk has the same check with the same number.
    @Test func sameBytesAsWindows() throws {
        let date = Calendar.current.date(from: DateComponents(year: 2026, month: 12, day: 18, hour: 10, minute: 20, second: 30))!
        let url = FileManager.default.temporaryDirectory.appendingPathComponent("fmt-\(UUID().uuidString).img")
        defer { try? FileManager.default.removeItem(at: url) }
        let code = Data([UInt8](repeating: 0xCC, count: 512))
        let end = try FatDisk.make(url, sectors: 2_000_000, label: "SAME", files: [.init(path: "KERNEL.SYS", data: Data(count: 9000)), .init(path: "EFI/BOOT/A.EFI", data: Data([1, 2, 3]))],
                                   boot: (code, code), gpt: [UInt8](1...16), serial: 0xDEADBEEF, date: date)
        let all = [UInt8](try Data(contentsOf: url)) + [UInt8](end)
        #expect(String(FatDisk.crc32(all), radix: 16) == "98b3a4c")
    }

    @Test func longNamesAreRefused() {
        #expect(throws: StickError.self) { try disk(2_000_000, files: [.init(path: "readme long.txt", data: Data([1]))]) }
    }
}
