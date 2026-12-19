import Foundation
import Testing
@testable import StickFlashCore

@Suite struct ISOTests {
    @Test func scriptsLoseTheirFileChangesOnly() {
        let r = StickPlanner.readOnlyScript("""
        @echo off
        if exist fdt.smc ren fdt.smc fdt.exe
        REN AFUDOSU.SMC AFUDOSU.EXE
        fdt -w 50 A5
        AFUDOSU %1 /P /B /N /K /R /ME
        fdt -mauto %1
        fdt -reset
        REN AFUDOSU.EXE AFUDOSU.SMC
        if exist autoexec.bat del autoexec.bat
        :END
        """)
        #expect(r.text == """
        @echo off
        fdt -w 50 A5
        AFUDOSU %1 /P /B /N /K /R /ME
        echo After the restart, boot this ISO again and start the flash again. It continues.
        fdt -reset
        :END
        """)
        #expect(r.renames == ["fdt.smc": "fdt.exe", "afudosu.smc": "AFUDOSU.EXE"])
        #expect(!r.stillWrites)
    }

    @Test func spotsScriptsThatWriteFiles() {
        #expect(StickPlanner.readOnlyScript("echo @DMItool.exe R > AMI2.BAT").stillWrites)
        #expect(!StickPlanner.readOnlyScript("afudos %1 /P /B /N /K > nul").stillWrites)
    }

    @Test func discHeader() {
        let bytes = 40 << 20, h = [UInt8](ISOWriter.header(imageBytes: bytes, date: Date(timeIntervalSince1970: 0)))
        func le32(_ at: Int) -> Int { (0..<4).reduce(0) { $0 | Int(h[at + $1]) << (8 * $1) } }
        #expect(h.count == 1 << 20)
        #expect(Array(h[16 * 2048 + 1..<16 * 2048 + 6]) == Array("CD001".utf8))
        #expect(le32(16 * 2048 + 80) == 512 + bytes / 2048)
        #expect(h[16 * 2048 + 881] == 1)
        let catalog = le32(17 * 2048 + 71) * 2048
        let sum = stride(from: 0, to: 32, by: 2).reduce(0) { $0 + Int(h[catalog + $1]) + Int(h[catalog + $1 + 1]) << 8 }
        #expect(sum & 0xFFFF == 0)
        #expect(h[catalog + 32] == 0x88 && h[catalog + 33] == 4 && le32(catalog + 40) == 512)     // BIOS: hard disk
        #expect(h[catalog + 64] == 0x91 && h[catalog + 65] == 0xEF)
        #expect(h[catalog + 96] == 0x88 && h[catalog + 97] == 0 && le32(catalog + 104) == 1024)   // UEFI: its partition
    }

    @Test func bootSector() {
        #expect(ISOWriter.bootCode.count == 512)
        #expect(Array(ISOWriter.bootCode.suffix(2)) == [0x55, 0xAA])
        let e = [UInt8](ISOWriter.partitionEntry(start: 2048, count: 40 * 2048 - 2048))
        #expect(e.count == 16 && e[0] == 0x80 && e[5] == 254 && e[6] & 63 == 63)
    }
}
