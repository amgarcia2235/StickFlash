import Foundation

/// What the maker asks for around the flash itself, read from the files in its own package: jumpers, a minimum BMC
/// version, which CPU a script is for. The menu, auto-flash, the ISO and the app all show these.
public struct VendorSteps: Equatable, Sendable {
    /// To do before the flash starts.
    public var before: [String] = []
    /// To do after it, in place of the board's plain list.
    public var after: [String] = []

    static let powerCycle = "AC power-cycle"

    public static func read(package: URL, postFlash: [String]) -> VendorSteps {
        let names = Set(((try? FileManager.default.contentsOfDirectory(atPath: package.path)) ?? []).map { $0.lowercased() })
        let readme = names.filter { $0.hasSuffix(".txt") }.sorted()
            .compactMap { LibraryScanner.scriptText(package.appendingPathComponent($0)) }.joined(separator: " ")
            .lowercased().split(whereSeparator: \.isWhitespace).joined(separator: " ")
        var s = VendorSteps(after: postFlash)

        // Supermicro H13: the BMC does the flash after the script has ended, with the screen dark.
        if names.contains("saa_activate_rhi.nsh") {
            s.after.removeAll { $0.hasPrefix(powerCycle) }
            s.after.insert(contentsOf: [
                "The server restarts and the BMC flashes for 3 to 5 minutes with a dark screen. Don't touch the power until the BIOS logo shows",
                "Boot this again and run saa_deactivate_RHI.nsh from the same folder",
            ], at: 0)
            return s
        }
        if let r = readme.range(of: #"update the ipmi firmware to version [\d.]+ or above first"#, options: .regularExpression) {
            let version = readme[r].split(separator: " ").first { $0.first?.isNumber == true } ?? "2.0"
            s.before.append("Check the BMC (IPMI) firmware is \(version) or newer. If it's older, update it before the BIOS.")
        }
        let jumpers = readme.contains("jpme1") && readme.contains("pin 2-3")
        if jumpers { s.before.append("With the power off, move jumper JPME1 (and JPME2, if there is one) to pins 2-3.") }
        if names.contains("f.nsh"), names.contains("f_gtot.nsh") {
            s.before.append("Check the CPU is an AMD EPYC 9005. This flash is not for an EPYC 9004: Gigabyte has another script for those (f_GtoT.nsh).")
        }
        let clearCMOS = readme.contains("clear the cmos")
        if jumpers || clearCMOS {
            let step = "Pull both power cords, wait 30 seconds" + (clearCMOS ? ", clear the CMOS" : "")
                + (jumpers ? ", put the JPME jumpers back on pins 1-2" : "") + ", then plug back in"
            if let i = s.after.firstIndex(where: { $0.hasPrefix(powerCycle) }) { s.after[i] = step } else { s.after.insert(step, at: 0) }
        }
        return s
    }

    /// "AMI_1.BAT - Batch file to update BIOS from R1.1a or lower" → "from R1.1a or lower".
    static func scriptUse(_ script: String, package: URL) -> String? {
        let text = LibraryScanner.scriptText(package.appendingPathComponent("ReadMeFirst.txt")) ?? ""
        let name = NSRegularExpression.escapedPattern(for: script)
        guard let r = text.range(of: name + #"\s+Batch file to update BIOS (from [^\r\n]+)"#, options: [.regularExpression, .caseInsensitive]),
              let from = text[r].range(of: "from ", options: .caseInsensitive) else { return nil }
        return text[r][from.lowerBound...].trimmingCharacters(in: .whitespaces)
    }
}

extension StickPlanner {
    /// The stick template's STARTUP.NSH, but looking past fs9: a server can have an EFI partition on every drive.
    static let menuStartup = """
    @echo -off
    for %a run (0 63)
      if exist fs%a:\\EFI\\FWMENU\\FWMENU.EFI then
        fs%a:
        goto GO
      endif
    endfor
    echo "FWMENU.EFI not found on any drive."
    goto END
    :GO
    if exist \\FWRUN.NSH then
      rm -q \\FWRUN.NSH
    endif
    \\EFI\\FWMENU\\FWMENU.EFI
    if exist \\FWRUN.NSH then
      \\FWRUN.NSH
      rm -q \\FWRUN.NSH
      goto GO
    endif
    :END
    """

    static func vendorSteps(_ sel: StickSelection) -> VendorSteps {
        VendorSteps.read(package: sel.folder.appendingPathComponent(sel.entry.path), postFlash: sel.catalog.postFlash)
    }

    /// Lines for the menu's notes: what to do first, and any after-step that isn't in the usual list.
    static func vendorNotes(_ sel: StickSelection) -> [String] {
        let v = vendorSteps(sel)
        return v.before.map { "NOTE=First: \($0)" } + v.after.filter { !sel.catalog.postFlash.contains($0) }.map { "NOTE=After the flash: \($0)." }
    }

    /// Splits text at spaces so it fits an 80-column screen without breaking words.
    static func wrap(_ text: String, _ width: Int = 72) -> [String] {
        text.split(separator: " ").reduce(into: [String]()) { lines, word in
            if let last = lines.last, last.count + 1 + word.count <= width { lines[lines.count - 1] = last + " " + word } else { lines.append(String(word)) }
        }
    }

    /// The text of a numbered or dashed list for the screen, with wrapped lines indented under their item.
    static func screenList(_ items: [String], mark: (Int) -> String) -> [String] {
        items.enumerated().flatMap { i, item in
            wrap(item, 73).enumerated().map { n, line in n == 0 ? "  \(mark(i)) \(line)" : "     \(line)" }
        }
    }
}
