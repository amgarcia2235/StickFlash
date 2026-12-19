import AppKit
import SwiftUI
import StickFlashCore

/// The stick at the bottom of the bench. The plug is the real USB drive; the body holds the boards and the controls.
struct StickDock: View {
    @Environment(LibraryModel.self) private var model
    @Environment(StickSession.self) private var session
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    var space: Namespace.ID
    @State private var dropping = false
    @State private var showNotes = false

    private var picked: [ScanResult] { model.results.filter { session.contains($0.id) } }

    var body: some View {
        @Bindable var session = session
        HStack(spacing: 0) {
            Group { if session.mode == .iso { disc } else { plug } }
                .frame(width: 176, height: 122)
            stickBody.frame(height: 196)
        }
        .confirmationDialog(eraseTitle, isPresented: $session.confirming, titleVisibility: .visible, presenting: session.disk) { d in
            Button("Erase and Write", role: .destructive) { session.write(model, to: d) }
            Button("Cancel", role: .cancel) {}
        } message: { d in
            Text("\(d.contentsText) Everything on it is replaced, and this can't be undone. macOS asks for your password to open the stick.")
        }
        .sheet(isPresented: $session.confirmingFormat) {
            if let d = session.disk { FormatPanel(disk: d) }
        }
    }

    private var eraseTitle: String {
        guard let d = session.disk else { return "Erase the stick?" }
        return "Erase “\(d.displayName)” (\(d.sizeText), \(d.identifier))?"
    }

    // MARK: Plug

    /// An ISO needs no drive, so the plug is gone.
    private var disc: some View {
        VStack(alignment: .leading, spacing: 4) {
            Image(systemName: "opticaldisc").font(.system(size: 30, weight: .light)).padding(.bottom, 2)
            Text("No USB stick needed").font(.system(size: 14, weight: .bold))
            Text("Mount it over iKVM").font(.callout)
        }
        .padding(12)
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .leading)
        .accessibilityElement(children: .combine)
    }

    private var plug: some View {
        let d = session.disk, present = d != nil
        return ZStack {
            UnevenRoundedRectangle(topLeadingRadius: 6, bottomLeadingRadius: 6)
                .fill(present ? AnyShapeStyle(LinearGradient(colors: [Color(white: 0.88), Color(white: 0.70)], startPoint: .top, endPoint: .bottom))
                              : AnyShapeStyle(Color.white.opacity(0.05)))
            UnevenRoundedRectangle(topLeadingRadius: 6, bottomLeadingRadius: 6)
                .strokeBorder(.white.opacity(present ? 0.5 : 0.55), style: StrokeStyle(lineWidth: 1.5, dash: present ? [] : [6, 5]))
            VStack(alignment: .leading, spacing: 4) {
                if let d {
                    Text(d.displayName).font(.system(size: 14, weight: .bold)).lineLimit(2)
                    Text("\(d.sizeText) · \(d.isVirtual ? "disk image" : d.identifier)").font(.callout)
                } else if let bad = session.disks.first(where: { session.diskProblems[$0.id] != nil }), session.disks.count == 1 {
                    Text("Can't use this drive").font(.system(size: 14, weight: .bold))
                    Text(session.diskProblems[bad.id] ?? "").font(.caption).lineLimit(4)
                } else if session.disks.isEmpty {
                    Text("Plug in a USB stick").font(.system(size: 14, weight: .bold))
                    Text("4 GB or bigger").font(.callout)
                } else {
                    Text("Choose a drive").font(.system(size: 14, weight: .bold))
                }
                HStack(spacing: 10) { // the drive's own buttons
                if present {
                    Button { session.confirmingFormat = true } label: {
                        Text("Format…").font(.system(size: 13, weight: .semibold)).foregroundStyle(.white)
                            .padding(.horizontal, 12).frame(height: 28)
                            .background(Color.black.opacity(0.78), in: RoundedRectangle(cornerRadius: 6))
                            .contentShape(Rectangle())
                    }
                    .buttonStyle(.plain).padding(.top, 4)
                    .help("Erase this drive: leave it blank, or make it start FreeDOS, a UEFI shell, or an ISO.")
                }
                if session.disks.count > 1 {
                    Menu(present ? "Change" : "Choose") {
                        ForEach(session.disks) { x in
                            Button(x.title + (session.diskProblems[x.id] == nil ? "" : " (can't be used)")) { session.diskID = x.id }
                                .disabled(session.diskProblems[x.id] != nil)
                        }
                    }
                    .menuStyle(.borderlessButton).fixedSize()
                    .environment(\.colorScheme, present ? .light : .dark)
                }
                }
            }
            .foregroundStyle(present ? Color.black.opacity(0.85) : Color.white)
            .padding(12)
            .frame(maxWidth: .infinity, alignment: .leading)
        }
        .disabled(session.isBusy)
    }

    // MARK: Body

    private var stickBody: some View {
        let shape = UnevenRoundedRectangle(topLeadingRadius: 12, bottomLeadingRadius: 12, bottomTrailingRadius: 64, topTrailingRadius: 64, style: .continuous)
        return VStack(alignment: .leading, spacing: 0) {
            boards.frame(maxHeight: .infinity)
            HStack(spacing: 14) {
                ModeSwitch()
                notesButton
                Spacer(minLength: 0)
                if session.templateReady {
                    Button { session.startTest(model) } label: {
                        ViewThatFits(in: .horizontal) { Text("Test in Emulator").fixedSize(); Text("Test").fixedSize() }
                    }
                    .buttonStyle(BenchButton())
                        .disabled(!session.canBuild(model))
                        .help("Boots this \(session.mode == .iso ? "ISO" : "stick") in an emulated server on your Mac. No USB stick needed.")
                    Button(session.mode == .iso ? "Save ISO…" : "Erase and Write…") { session.start(model) }.fixedSize().buttonStyle(BenchButton(main: true))
                        .disabled(!session.canWrite(model))
                } else { template }
            }
            .disabled(session.isBusy)
        }
        .padding(.leading, 18).padding(.trailing, 74).padding(.vertical, 16)
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .leading)
        .background {
            ZStack(alignment: .leading) {
                shape.fill(LinearGradient(colors: [Color(white: 0.20), Color(white: 0.11), Color(white: 0.07)], startPoint: .top, endPoint: .bottom))
                GeometryReader { g in
                    Color.esd.opacity(0.42).frame(width: g.size.width * min(max(session.progress, 0), 1))
                }
                .animation(reduceMotion ? nil : .easeOut(duration: 0.5), value: session.progress)
            }
            .clipShape(shape)
        }
        // The keyring hole: you can see the mat through it.
        .overlay(alignment: .trailing) {
            Capsule().fill(Color.mat).overlay(Capsule().strokeBorder(.white.opacity(0.3)))
                .frame(width: 20, height: 62).padding(.trailing, 24).accessibilityHidden(true)
        }
        .overlay(shape.strokeBorder(dropping ? Color.esd : .white.opacity(0.25), lineWidth: dropping ? 3 : 1))
        .shadow(color: .black.opacity(0.45), radius: 14, y: 8)
        .dropDestination(for: String.self) { ids, _ in
            let found = model.results.filter { ids.contains($0.id) && !model.cantUse($0) }
            withAnimation(reduceMotion ? nil : .snappy) { found.forEach { session.add($0) } }
            return !found.isEmpty
        } isTargeted: { dropping = $0 }
    }

    @ViewBuilder private var boards: some View {
        if picked.isEmpty {
            VStack(alignment: .leading, spacing: 4) {
                // About the boards, not the drive: a drive that's plugged in may be full.
                Text("No board picked").font(.title2.weight(.bold))
                Text("Click a board, or drag it here.").font(.title3).foregroundStyle(Color.dim)
                if session.mode != .iso, let d = session.disk, !d.volumeNames.isEmpty || d.usedBytes != nil {
                    Text("\(d.contentsText) Writing erases all of it.").font(.callout).foregroundStyle(Color.esd)
                }
            }
            .frame(maxWidth: .infinity, alignment: .leading)
        } else {
            ScrollView(.horizontal) {
                HStack(spacing: 10) { // the drive's own buttons
                    ForEach(picked) { r in
                        Button { model.selection = r.id } label: {
                            BoardTile(result: r, detail: "BIOS \(session.picks[r.id] ?? "")", nameSize: 12, beside: true)
                                .frame(width: 196, height: 100).padding(.trailing, 20)
                        }
                        .buttonStyle(.plain)
                        .matchedGeometryEffect(id: r.id, in: space)
                        .help("Show details")
                        .overlay(alignment: .topTrailing) {
                            Button { withAnimation(reduceMotion ? nil : .snappy) { session.remove(r.id) } } label: {
                                Image(systemName: "xmark").font(.system(size: 10, weight: .bold)).foregroundStyle(.white)
                                    .frame(width: 20, height: 20).background(Circle().fill(.black.opacity(0.75)))
                            }
                            .buttonStyle(.plain).padding(4)
                            .accessibilityLabel("Take \(r.catalog.displayName) off the stick")
                        }
                        .disabled(session.isBusy)
                    }
                }
                .padding(.bottom, 8)
            }
            .scrollIndicators(.never)
        }
    }

    // MARK: Setup and notes

    private var template: some View {
        HStack {
            if session.templateBuilding { ProgressView().controlSize(.small) }
            Text(session.templateMessage ?? "First, make the boot template from your NY1 image.").lineLimit(2)
            if FileManager.default.fileExists(atPath: StickSession.defaultNY1Image.path) {
                Button("Make It") { session.buildTemplate(from: StickSession.defaultNY1Image) }.buttonStyle(BenchButton(main: true))
            }
            Button("Choose Image…") {
                let panel = NSOpenPanel()
                panel.canChooseDirectories = false
                panel.directoryURL = StickSession.defaultNY1Image.deletingLastPathComponent()
                panel.message = "Choose the NY1 stick image (.img). StickFlash works on a copy."
                if panel.runModal() == .OK, let url = panel.url { session.buildTemplate(from: url) }
            }
            .buttonStyle(BenchButton())
        }
        .disabled(session.templateBuilding)
    }

    @ViewBuilder private var notesButton: some View {
        let problems = session.picks.isEmpty ? [] : session.problems(model)
        let notes = session.picks.isEmpty ? [] : session.plan.warnings
        if !problems.isEmpty || !notes.isEmpty {
            Button { showNotes = true } label: {
                Label(problems.isEmpty ? notes.count == 1 ? "1 note" : "\(notes.count) notes" : session.mode == .iso ? "Can't save yet" : "Can't write yet",
                      systemImage: problems.isEmpty ? "info.circle" : "xmark.octagon.fill")
                    .font(.system(size: 13, weight: .semibold)).lineLimit(1)
                    .foregroundStyle(problems.isEmpty ? Color.white : Color.alarm)
            }
            .buttonStyle(.plain)
            .popover(isPresented: $showNotes, arrowEdge: .top) {
                ScrollView {
                    VStack(alignment: .leading, spacing: 10) {
                        ForEach(problems, id: \.self) { p in
                            Label { Text(p) } icon: { Image(systemName: "xmark.octagon.fill").foregroundStyle(.red) }
                        }
                        ForEach(notes, id: \.self) { Text($0) }
                    }
                    .fixedSize(horizontal: false, vertical: true).textSelection(.enabled)
                    .padding(18).frame(width: 380, alignment: .leading)
                }
                .frame(maxHeight: 340)
            }
        }
    }
}

/// The slide switch on the stick: how it flashes, or an ISO instead of a stick.
private struct ModeSwitch: View {
    @Environment(StickSession.self) private var session
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @Namespace private var knob

    var body: some View {
        HStack(spacing: 0) {
            ForEach(StickMode.allCases, id: \.self) { m in
                let on = session.mode == m
                let why = m.holdsOneBoard && session.picks.count > 1 ? "Holds one board only." : m == .auto ? session.autoBlocker : m == .iso ? session.isoBlocker : nil
                Button { withAnimation(reduceMotion ? nil : .snappy(duration: 0.25)) { session.choose(m) } } label: {
                    Text(m.rawValue).font(.system(size: 13, weight: .semibold)).lineLimit(1).fixedSize()
                        .foregroundStyle(on ? Color.black : why == nil ? Color.white : Color.white.opacity(0.4))
                        .padding(.horizontal, 12).frame(height: 30)
                        .background {
                            if on { RoundedRectangle(cornerRadius: 5).fill(Color(white: 0.92)).matchedGeometryEffect(id: "knob", in: knob) }
                        }
                        .contentShape(Rectangle())
                }
                .buttonStyle(.plain)
                .disabled(why != nil && !on)
                .help(why ?? m.blurb)
                .accessibilityAddTraits(on ? .isSelected : [])
            }
        }
        .padding(3)
        .background(RoundedRectangle(cornerRadius: 8).fill(.black.opacity(0.6)))
        .overlay(RoundedRectangle(cornerRadius: 8).strokeBorder(.white.opacity(0.2)))
    }
}
