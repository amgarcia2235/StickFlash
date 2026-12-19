import Foundation
import Testing
@testable import StickFlashCore

@Suite struct VendorStepsTests {
    let usual = BoardCatalog.defaultPostFlash(for: .supermicro)

    func steps(_ files: [String: String]) throws -> (VendorSteps, URL) {
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent("steps-\(UUID().uuidString)")
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        for (name, text) in files { try text.write(to: dir.appendingPathComponent(name), atomically: true, encoding: .utf8) }
        return (VendorSteps.read(package: dir, postFlash: usual), dir)
    }

    @Test func nothingSpecial() throws {
        let (s, dir) = try steps(["readme.txt": "Do not interrupt the process."])
        defer { try? FileManager.default.removeItem(at: dir) }
        #expect(s == VendorSteps(before: [], after: usual))
    }

    @Test func jumpersAndBMCVersion() throws {
        let (s, dir) = try steps(["Readme for AMI BIOS 3.0ME.txt": """
        You must update the IPMI firmware to version 2.0 or above first, Before upgrading this BIOS.
        power down the system, and set the JPME1 and/or JPME2 (if applicable) jumpers on the motherboard to pin 2-3
        location. unplug the AC, clear the CMOS, and then plug in the AC
        """])
        defer { try? FileManager.default.removeItem(at: dir) }
        #expect(s.before.count == 2)
        #expect(s.before[0].contains("2.0 or newer") && s.before[1].contains("JPME1"))
        #expect(s.after.count == usual.count)
        #expect(s.after[0].contains("clear the CMOS") && s.after[0].contains("back on pins 1-2"))
    }

    /// Cutting the power is the usual first step, and the one thing that must not happen while the BMC flashes.
    @Test func bmcFlashIsLeftAlone() throws {
        let (s, dir) = try steps(["saa_activate_RHI.nsh": "", "readme.txt": ""])
        defer { try? FileManager.default.removeItem(at: dir) }
        #expect(!s.after.contains { $0.hasPrefix("AC power-cycle") })
        #expect(s.after[0].contains("Don't touch the power"))
        #expect(s.after[1].contains("saa_deactivate_RHI.nsh"))
    }

    @Test func gigabyteScriptIsForOneCPU() throws {
        let (s, dir) = try steps(["f.nsh": "", "f_GtoT.nsh": ""])
        defer { try? FileManager.default.removeItem(at: dir) }
        #expect(s.before.count == 1 && s.before[0].contains("EPYC 9005"))
    }

    @Test func whichScriptForWhichBIOS() throws {
        let (_, dir) = try steps(["ReadMeFirst.txt": "- AMI_1.BAT      Batch file to update BIOS from R1.1a or lower\r\n- AMI_2.BAT   Batch file to update BIOS from R2.00 or higher\r\n"])
        defer { try? FileManager.default.removeItem(at: dir) }
        #expect(VendorSteps.scriptUse("ami_1.bat", package: dir) == "from R1.1a or lower")
        #expect(VendorSteps.scriptUse("AMI_2.BAT", package: dir) == "from R2.00 or higher")
        #expect(VendorSteps.scriptUse("FLASH.BAT", package: dir) == nil)
    }

    @Test func wrapKeepsWords() {
        let lines = StickPlanner.wrap(String(repeating: "jumper pins ", count: 20))
        #expect(lines.count > 2 && lines.allSatisfy { $0.count <= 72 && $0.hasPrefix("jumper") == !$0.hasPrefix("pins") })
        #expect(lines.joined(separator: " ") == String(repeating: "jumper pins ", count: 20).trimmingCharacters(in: .whitespaces))
    }
}
