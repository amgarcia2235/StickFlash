import SwiftUI
import StickFlashCore

/// Shared frame for the writing, finished and test scenes, printed straight on the mat.
private struct RunPage<Content: View>: View {
    var title: String
    var subtitle: String
    @ViewBuilder var content: Content
    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 26) {
                VStack(alignment: .leading, spacing: 6) {
                    Text(title).font(.system(size: 44, weight: .bold))
                    Text(subtitle).font(.title3).foregroundStyle(Color.dim).fixedSize(horizontal: false, vertical: true)
                }
                content
            }
            .padding(.horizontal, 56).padding(.vertical, 40)
            .frame(maxWidth: 1000, alignment: .leading)
            .frame(maxWidth: .infinity, alignment: .topLeading)
        }
    }
}

private struct Elapsed: View {
    var since: Date
    var body: some View {
        TimelineView(.periodic(from: since, by: 1)) { ctx in
            let s = max(0, Int(ctx.date.timeIntervalSince(since)))
            Text(String(format: "%d:%02d", s / 60, s % 60)).monospacedDigit().foregroundStyle(Color.dim)
        }
    }
}

struct WritingView: View {
    @Environment(StickSession.self) private var session

    var body: some View {
        VStack(spacing: 10) {
            Text(session.progress, format: .percent.precision(.fractionLength(0)))
                .font(.system(size: 150, weight: .bold, design: .monospaced)).monospacedDigit()
                .minimumScaleFactor(0.5).lineLimit(1)
            Text(title).font(.title.weight(.semibold))
            Text(session.isFormat ? session.phase == .erasing ? "Your Mac may ask for your password. A big image takes a few minutes." : "Leave the stick plugged in until this says it's ready."
                 : session.mode == .iso ? "Every file is read back and checked before the ISO is saved."
                 : session.phase == .erasing ? "Usually 1 to 3 minutes. Your Mac may ask for your password."
                                           : "Leave the stick plugged in until this says it's ready.")
                .font(.title3).foregroundStyle(Color.dim)
            Elapsed(since: session.startedAt).padding(.top, 6)
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .accessibilityElement(children: .combine)
    }

    private var title: String {
        if session.isFormat { return ["Get ready", "Format and write", "Copy files", "Read it back", "Finish"][session.phase.rawValue] }
        guard session.mode == .iso else { return session.phase.title }
        switch session.phase {
        case .erasing: return "Make the boot disk"
        case .finishing: return "Save the ISO"
        default: return session.phase.title
        }
    }
}

struct DoneView: View {
    @Environment(StickSession.self) private var session
    var report: WriteReport
    var instructions: String

    var body: some View {
        let guide = ServerSteps.parse(instructions)
        let iso = session.mode == .iso ? session.savedISO : nil
        RunPage(title: iso == nil ? "Stick ready" : "ISO ready",
                subtitle: "All \(report.filesVerified) files were read back and match. "
                    + (iso != nil ? "Saved as \(iso!.lastPathComponent)." : report.ejected ? "You can unplug it now." : "Eject it in Finder before you unplug it.")) {
            VStack(alignment: .leading, spacing: 14) {
                Text("At the server").font(.title2.weight(.semibold))
                StepList(steps: guide.steps, large: true)
                ForEach(guide.notes, id: \.self) { Text($0).foregroundStyle(Color.dim).fixedSize(horizontal: false, vertical: true) }
            }
            HStack {
                Button("Done") { session.clear() }.buttonStyle(BenchButton(main: true)).keyboardShortcut(.defaultAction)
                if let iso {
                    Button("Show in Finder") { NSWorkspace.shared.activateFileViewerSelecting([iso]) }.buttonStyle(BenchButton())
                } else {
                    Button("Write Another Like This") { session.run = .idle }.buttonStyle(BenchButton())
                }
                CopyButton(text: instructions, title: "Copy Steps", showsTitle: true).buttonStyle(BenchButton())
            }
        }
    }
}

struct FormattedView: View {
    @Environment(StickSession.self) private var session
    var report: FormatReport

    private var title: String {
        switch report.options.boot {
        case .nothing: return "Stick is blank"
        case .freedos: return "FreeDOS stick ready"
        case .uefiShell: return "UEFI shell stick ready"
        case .image(let url): return "\(url.deletingPathExtension().lastPathComponent) is on the stick"
        }
    }

    private var steps: [String] {
        switch report.options.boot {
        case .nothing: return []
        case .freedos: return ["Copy your DOS tools onto it in Finder. DOS wants short names, like FLASH.EXE.",
                               "At the server, pick the stick's entry WITHOUT \"UEFI\". FreeDOS needs legacy boot.",
                               "If it says \"Press any key to boot from USB\", press a key. You get a C:\\> prompt."]
        case .uefiShell: return ["Copy your .efi and .nsh files onto it in Finder.",
                                 "At the server, turn Secure Boot off and pick the stick's \"UEFI:\" entry.",
                                 "At Shell>, type fs0: to open the stick, then ls to see its files. Try fs1: if it isn't there."]
        case .image: return report.files > 0 ? ["At the server, turn off Secure Boot if it won't start, and pick the stick's \"UEFI:\" entry. This one doesn't start in legacy mode."]
                                             : ["At the server, pick the stick in the boot menu.", "If your Mac says it can't read the stick, choose Eject, not Initialize. That's normal for some images."]
        }
    }

    var body: some View {
        let d = report.disk
        RunPage(title: title, subtitle: "\(d.displayName), \(d.sizeText). "
                + (report.files > 0 ? "All \(report.files) files were read back and match. " : report.options.fileSystem == .exfat ? "" : "What was written was read back and matches. ")
                + "Eject it in Finder before you unplug it.") {
            if !steps.isEmpty {
                VStack(alignment: .leading, spacing: 14) {
                    Text("To use it").font(.title2.weight(.semibold))
                    StepList(steps: steps, large: true)
                }
            }
            HStack {
                Button("Done") { session.run = .idle }.buttonStyle(BenchButton(main: true)).keyboardShortcut(.defaultAction)
                if let path = d.volumes.last {
                    Button("Show in Finder") { NSWorkspace.shared.open(URL(fileURLWithPath: path)) }.buttonStyle(BenchButton())
                }
            }
        }
    }
}

struct FailedView: View {
    @Environment(StickSession.self) private var session
    var message: String

    var body: some View {
        let iso = session.mode == .iso && !session.isFormat
        RunPage(title: iso ? "The ISO wasn't saved" : session.isFormat ? "The stick wasn't formatted" : "The stick wasn't finished",
                subtitle: (iso ? "" : "Don't use it at a server. ") + "Nothing on your Mac or in the firmware folder was changed.") {
            Text(message).font(.body.monospaced()).textSelection(.enabled)
                .padding(14).frame(maxWidth: .infinity, alignment: .leading)
                .background(Color.black.opacity(0.35), in: RoundedRectangle(cornerRadius: 8))
            HStack {
                Button(iso ? "Back to the ISO" : "Back to the Stick") { session.run = .idle }.buttonStyle(BenchButton(main: true)).keyboardShortcut(.defaultAction)
                CopyButton(text: message, title: "Copy Message", showsTitle: true).buttonStyle(BenchButton())
            }
        }
    }
}

struct TestView: View {
    @Environment(StickSession.self) private var session
    /// Nil while the test is running.
    var outcome: StickSession.TestOutcome?

    var body: some View {
        RunPage(title: title, subtitle: subtitle) {
            if !session.testLines.isEmpty {
                // One column per board, with its picture, so a failure points at a board.
                LazyVGrid(columns: [GridItem(.adaptive(minimum: 250), spacing: 28, alignment: .topLeading)], alignment: .leading, spacing: 28) {
                    ForEach(boards, id: \.self) { board in
                        VStack(alignment: .leading, spacing: 8) {
                            HStack(spacing: 12) {
                                BoardArt(board: board).frame(width: 64, height: 64)
                                Text(board).font(.board(15, .bold)).lineLimit(2).minimumScaleFactor(0.7)
                            }
                            ForEach(lines(board)) { line in
                                Label { Text(step(line, board)) } icon: {
                                    Image(systemName: line.check.passed ? "checkmark" : "xmark.octagon.fill")
                                        .foregroundStyle(line.check.passed ? Color.esd : Color.alarm)
                                }
                            }
                        }
                    }
                }
                ForEach(session.testLines.filter { !$0.check.passed }) { line in
                    VStack(alignment: .leading, spacing: 6) {
                        Text("On screen when “\(line.check.name)” failed").font(.headline)
                        ScrollView(.horizontal) {
                            Text(line.check.detail).font(.caption.monospaced()).textSelection(.enabled).padding(12)
                        }
                        .background(Color.black.opacity(0.35), in: RoundedRectangle(cornerRadius: 8))
                    }
                }
            }
            if outcome == nil {
                HStack(spacing: 10) {
                    ProgressView().controlSize(.small)
                    Text(session.testMessage)
                    Elapsed(since: session.startedAt)
                }
                Button("Stop Test") { session.stopTest() }.buttonStyle(BenchButton()).keyboardShortcut(.cancelAction)
            } else {
                if outcome == .passed {
                    Text("The emulator has no real BIOS chip, so this doesn't prove that a backup or flash works on real hardware. Try one server of each kind first.")
                        .foregroundStyle(Color.dim).fixedSize(horizontal: false, vertical: true)
                }
                Button(session.mode == .iso ? "Back to the ISO" : "Back to the Stick") { session.run = .idle }
                    .buttonStyle(BenchButton(main: true)).keyboardShortcut(.defaultAction)
            }
        }
    }

    /// Checks are named "X11SSL-F: boots to the menu".
    private var boards: [String] {
        session.testLines.map { $0.check.name.components(separatedBy: ": ")[0] }.reduce(into: []) { if !$0.contains($1) { $0.append($1) } }
    }
    private func lines(_ board: String) -> [StickSession.TestLine] { session.testLines.filter { $0.check.name.hasPrefix(board + ": ") } }
    private func step(_ line: StickSession.TestLine, _ board: String) -> String {
        let s = line.check.name.dropFirst(board.count + 2)
        return s.prefix(1).uppercased() + s.dropFirst()
    }

    private var title: String {
        switch outcome {
        case nil: return "Testing in an emulated server"
        case .passed: return "Boot test passed"
        case .failed: return "Boot test failed"
        case .stopped: return "Boot test stopped"
        case .couldNotRun: return "The boot test couldn't run"
        }
    }

    private var subtitle: String {
        switch outcome {
        case nil: return "It uses a temporary disk image. No USB stick is touched."
        case .passed:
            return session.mode == .iso ? "The ISO boots as a virtual CD, asks twice, and starts the flash tool."
                : session.mode == .auto ? "The stick boots, starts the backup, and stops safely when the backup fails."
                : "The stick boots, recognizes its boards, and starts the backup tool."
        case .failed: return "Don't rely on this \(session.mode == .iso ? "ISO" : "stick") yet. The screen it stopped on is below."
        case .stopped: return "Nothing was written to a USB stick."
        case .couldNotRun(let why): return why
        }
    }
}
