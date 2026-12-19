import SwiftUI
import StickFlashCore

/// The workbench: boards on the mat, and the stick they go on.
struct ContentView: View {
    @Environment(LibraryModel.self) private var model
    @Environment(StickSession.self) private var session
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @Namespace private var space

    var body: some View {
        ZStack {
            Mat()
            VStack(spacing: 0) {
                scene.frame(maxWidth: .infinity, maxHeight: .infinity)
                StickDock(space: space).padding(.horizontal, 32).padding(.bottom, 32).padding(.top, 12)
            }
            if session.isIdle, let r = model.selected { details(r) }
        }
        .foregroundStyle(.white)
        .tint(.esd)
        .preferredColorScheme(.dark)
        .background(CloseGuard(locked: session.isWriting))
        .onChange(of: session.planKey(model), initial: true) { session.replan(model) }
        .task(id: model.allowDiskImages) { session.startPolling(includeDiskImages: model.allowDiskImages) }
        .alert("Something went wrong", isPresented: Binding(get: { model.errorMessage != nil }, set: { if !$0 { model.errorMessage = nil } })) {
            Button("OK") { model.errorMessage = nil }
        } message: { Text(model.errorMessage ?? "") }
    }

    @ViewBuilder private var scene: some View {
        switch session.run {
        case .writing: WritingView()
        case .done(let report, let instructions): DoneView(report: report, instructions: instructions)
        case .formatted(let report): FormattedView(report: report)
        case .failed(let message): FailedView(message: message)
        case .testing: TestView(outcome: nil)
        case .tested(let outcome): TestView(outcome: outcome)
        case .idle: BoardWall(space: space)
        }
    }

    /// A board picked up for a closer look: big art on the left, its facts on the right.
    private func details(_ r: ScanResult) -> some View {
        ZStack {
            Color.black.opacity(0.6).ignoresSafeArea().onTapGesture { close() }
            HStack(spacing: 0) {
                ZStack {
                    Mat()
                    BoardArt(board: r.catalog.displayName, turnsNarrow: false)
                        .shadow(color: .black.opacity(0.5), radius: 14, y: 10).padding(28)
                }
                .frame(width: 300).clipped()
                BoardView(result: r).id(r.id).background(Color.matDeep)
            }
            .clipShape(RoundedRectangle(cornerRadius: 14, style: .continuous))
            .overlay(alignment: .topLeading) {
                Button { close() } label: {
                    Image(systemName: "xmark").font(.system(size: 13, weight: .bold)).frame(width: 30, height: 30).background(Circle().fill(.black.opacity(0.55)))
                }
                .buttonStyle(.plain).keyboardShortcut(.cancelAction).padding(12).accessibilityLabel("Close")
            }
            .frame(maxWidth: 1060, maxHeight: 720).padding(36)
        }
        .transition(.opacity)
    }

    private func close() { withAnimation(reduceMotion ? nil : .easeOut(duration: 0.15)) { model.selection = LibraryModel.overview } }
}

/// The red close button does nothing while a stick is being written.
private struct CloseGuard: NSViewRepresentable {
    var locked: Bool
    func makeNSView(context: Context) -> NSView { NSView() }
    func updateNSView(_ view: NSView, context: Context) {
        let locked = locked
        DispatchQueue.main.async { view.window?.standardWindowButton(.closeButton)?.isEnabled = !locked }
    }
}

// MARK: - Boards

/// Every board, laid out on the mat. Typing narrows the wall, and fewer boards are drawn bigger.
struct BoardWall: View {
    @Environment(LibraryModel.self) private var model
    @Environment(StickSession.self) private var session
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @FocusState private var typing: Bool
    @State private var pointed: ScanResult.ID?
    var space: Namespace.ID

    private var shown: [ScanResult] { model.grouped.flatMap(\.1) }
    private static let gap: CGFloat = 18

    /// The largest tile that shows every board without scrolling, within reason.
    private func fit(_ size: CGSize) -> (width: CGFloat, columns: Int) {
        let n = max(shown.count, 1), wide = size.width - 64
        func columns(_ w: CGFloat) -> Int { max(1, Int((wide + Self.gap) / (w + Self.gap))) }
        for w in stride(from: 280 as CGFloat, through: 112, by: -4) {
            let rows = (n + columns(w) - 1) / columns(w)
            if CGFloat(rows) * (w / 0.86 + Self.gap) <= size.height { return (w, columns(w)) }
        }
        return (112, columns(112))
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            top.padding(.horizontal, 32).padding(.top, 10).padding(.bottom, 14)
            if !model.libraryExists {
                message("Firmware folder not found", "StickFlash looks for vendor folders like Supermicro in \(model.root.path)") {
                    Button("Choose Folder…") { model.chooseLibrary() }.buttonStyle(BenchButton(main: true))
                }
            } else if !model.hasScanned {
                ScanningNote()
            } else if model.results.isEmpty {
                message("No boards found", "Put each board's files in a vendor folder, such as Supermicro/X11SSL-F, then rescan.") {
                    Button("Rescan") { model.scan() }.buttonStyle(BenchButton(main: true))
                }
            } else if shown.isEmpty {
                message("No board called “\(model.searchText)”", "Try part of the name, the vendor or a BIOS version.") {
                    Button("Show All Boards") { model.searchText = "" }.buttonStyle(BenchButton())
                }
            } else {
                GeometryReader { area in
                    let (width, columns) = fit(area.size)
                    ScrollView {
                        LazyVGrid(columns: Array(repeating: GridItem(.flexible(maximum: width * 1.25), spacing: Self.gap), count: columns),
                                  alignment: .leading, spacing: Self.gap) {
                            ForEach(shown) { tile($0, width).frame(width: width) }
                        }
                        .padding(.horizontal, 32).padding(.vertical, 6)
                        .animation(reduceMotion ? nil : .snappy, value: shown.map(\.id))
                    }
                }
            }
        }
        .onAppear { typing = true }
    }

    private var top: some View {
        @Bindable var model = model
        return HStack(spacing: 16) {
            TextField("Find a board", text: $model.searchText, prompt: Text("Which board is in the server?").foregroundStyle(.white.opacity(0.6)))
                .textFieldStyle(.plain).font(.system(size: 30, weight: .bold)).focused($typing)
                .onSubmit(takeFirst)
                .onExitCommand { model.searchText = "" }
            if !model.searchText.isEmpty {
                if let r = firstMatch {
                    Text("Return adds \(r.catalog.displayName)").font(.title3).foregroundStyle(Color.dim).lineLimit(1).layoutPriority(1)
                }
                Button("Clear") { model.searchText = "" }.buttonStyle(BenchButton()).accessibilityLabel("Clear search")
            }
            Menu {
                Button("Choose Firmware Folder…") { model.chooseLibrary() }
                Button("Show Folder in Finder") { NSWorkspace.shared.open(model.root) }
                Button("Rescan") { model.scan() }
            } label: { Label(model.root.lastPathComponent, systemImage: "folder") }
                .menuStyle(.borderlessButton).fixedSize().tint(.white).help(model.root.path)
        }
        .background { Button("Find Board") { typing = true }.keyboardShortcut("f").opacity(0).accessibilityHidden(true) }
    }

    private var firstMatch: ScanResult? {
        model.searchText.isEmpty ? nil : shown.first { !session.contains($0.id) && !model.cantUse($0) }
    }

    /// Return puts the first usable match on the stick.
    private func takeFirst() {
        guard let r = firstMatch else { return }
        withAnimation(reduceMotion ? nil : .snappy) { session.add(r); model.searchText = "" }
    }

    @ViewBuilder private func tile(_ r: ScanResult, _ tileWidth: CGFloat) -> some View {
        let name = r.catalog.displayName, e = r.catalog.bios.first
        let blocked = model.cantUse(r)
        let size: CGFloat = tileWidth > 200 ? 18 : tileWidth > 150 ? 14 : 12
        ZStack {
            if session.contains(r.id) {
                // Its place stays marked, so the wall doesn't reshuffle.
                Button { withAnimation(reduceMotion ? nil : .snappy) { session.remove(r.id) } } label: {
                    VStack(spacing: 2) {
                        Text(name).font(.board(size, .bold)).lineLimit(1).minimumScaleFactor(0.65)
                        Text("On the stick").font(.caption)
                    }
                    .foregroundStyle(Color.dim).padding(6)
                    .frame(maxWidth: .infinity, maxHeight: .infinity)
                    .overlay(RoundedRectangle(cornerRadius: 5).strokeBorder(.white.opacity(0.45), style: StrokeStyle(lineWidth: 1.5, dash: [6, 5])))
                    .contentShape(Rectangle())
                }
                .buttonStyle(.plain).help("Take it off the stick")
            } else {
                Button {
                    if blocked { model.selection = r.id } else { withAnimation(reduceMotion ? nil : .snappy) { session.add(r) } }
                } label: {
                    BoardTile(result: r, detail: e.map { "BIOS \($0.version) · \($0.boot.shortName)" } ?? "No BIOS image", nameSize: size,
                              blocked: blocked, marked: firstMatch?.id == r.id)
                }
                .buttonStyle(.plain)
                .matchedGeometryEffect(id: r.id, in: space)
                .draggable(r.id)
                .help(blocked ? "See why it can't go on a stick" : "Put on the stick")
                .accessibilityLabel(blocked ? "\(name), can't go on a stick" : "Put \(name) on the stick")
                .overlay(alignment: .topTrailing) { corner(r) }
                .scaleEffect(pointed == r.id && !reduceMotion ? 1.03 : 1)
                .animation(.easeOut(duration: 0.12), value: pointed)
                .onHover { inside in if inside { pointed = r.id } else if pointed == r.id { pointed = nil } }
            }
        }
        .aspectRatio(0.86, contentMode: .fit)
        .contextMenu {
            Button("Details") { model.selection = r.id }
            Button("Show in Finder") { model.reveal(r) }
        }
    }

    /// Opens the details; a warning sign instead of the "i" when there's something to read first.
    private func corner(_ r: ScanResult) -> some View {
        let warn = !r.warnings.isEmpty || model.readFirst.contains(r.id) || r.catalog.bios.first?.status == .beta
        return Button { model.selection = r.id } label: {
            Image(systemName: warn ? "exclamationmark" : "info").font(.system(size: 11, weight: .heavy))
                .foregroundStyle(warn ? Color.black : Color.white)
                .frame(width: 20, height: 20).background(Circle().fill(warn ? Color.esd : Color.black.opacity(0.7)))
                .padding(5).contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .opacity(warn || pointed == r.id ? 1 : 0)
        .help(warn ? "Read before flashing" : "Details")
        .accessibilityLabel("\(r.catalog.displayName) details\(warn ? ", read before flashing" : "")")
    }

    private func message<A: View>(_ title: String, _ text: String, @ViewBuilder action: () -> A) -> some View {
        VStack(spacing: 12) {
            Text(title).font(.title.weight(.bold))
            Text(text).font(.title3).foregroundStyle(Color.dim).multilineTextAlignment(.center)
            action()
        }
        .padding(40).frame(maxWidth: .infinity, maxHeight: .infinity)
    }
}

/// First scan. If reading stalls (usually macOS waiting on a Documents-folder question), it says so.
private struct ScanningNote: View {
    @State private var slow = false
    var body: some View {
        VStack(spacing: 10) {
            Text("Laying out your boards…").font(.title.weight(.bold))
            if slow { Text("If macOS asked whether StickFlash can open your Documents folder, click Allow.").foregroundStyle(Color.dim) }
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .task { try? await Task.sleep(for: .seconds(8)); slow = true }
    }
}
