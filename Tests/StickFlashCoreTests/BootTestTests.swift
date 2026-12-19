import Foundation
import Testing
@testable import StickFlashCore

@Suite struct BootScreenTests {
    @Test func readsDosTextMemory() {
        // 80x25 cells of (character, color).
        var memory = [UInt8](repeating: 0, count: 4000)
        for (i, ch) in "Press any key".utf8.enumerated() { memory[160 + i * 2] = ch; memory[160 + i * 2 + 1] = 7 }
        let lines = BootScreen.dosText(Data(memory)).components(separatedBy: "\n")
        #expect(lines.count == 25)
        #expect(lines[1] == "Press any key")
    }

    @Test func readsUefiConsole() {
        let raw = "\u{1B}[2J\u{1B}[01;01H\u{1B}[1m\u{1B}[37mNY1 BIOS USB\u{1B}[01;17H|\u{1B}[06;04H [1]  Flash BIOS\r\nnext\r\n"
        let text = BootScreen.consoleText(Data(raw.utf8))
        #expect(text.contains("NY1 BIOS USB"))
        #expect(text.contains("[1]  Flash BIOS"))
        #expect(!text.contains("\u{1B}"))
        #expect(text.contains("\nnext"))
    }

    @Test func judgesTheBackupTool() {
        #expect(BootTest.backupVerdict("AMI Firmware Update Utility\n46 - Error: Problem getting flash information.") == .reachedHardware)
        #expect(BootTest.backupVerdict("4f - Error: Get block size error.") == .reachedHardware)
        #expect(BootTest.backupVerdict("| Usage: AFUDOS.EXE <ROM File Name> [Option 1]\n/ME - Error: x") == .helpScreen)
        #expect(BootTest.backupVerdict("Bad command or filename - AFUDOSU.EXE") == .notFound)
        #expect(BootTest.backupVerdict("'AfuEfix64.efi' is not recognized as an internal or external command") == .notFound)
        #expect(BootTest.backupVerdict("Backing up the current BIOS") == nil)
    }

    @Test func findsTheBackupKey() {
        let menu = "NOTE=x\nACT=9|Read first|\nACT=1|Flash|F.BAT\nACT=0|Back up current BIOS|A {BACKUP} /O\n"
        #expect(BootTest.backupKey(inMenu: menu) == "3")
        #expect(BootTest.backupKey(inMenu: "ACT=9|Info|\n") == nil)
    }
}
