import SwiftUI
import StickFlashCore

/// A board's spec sheet.
struct BoardView: View {
    @Environment(LibraryModel.self) private var model
    @Environment(StickSession.self) private var session
    let result: ScanResult
    @State private var version: String?

    private var catalog: BoardCatalog { result.catalog }
    /// The version on the stick wins, so the page and the stick always agree.
    private var entry: BiosEntry? {
        let v = session.picks[result.id] ?? version
        return catalog.bios.first { $0.version == v } ?? catalog.bios.first
    }

    var body: some View {
        @Bindable var model = model
        ScrollView {
            VStack(alignment: .leading, spacing: 0) {
                header.padding(.bottom, 24)
                if let e = entry { sheet(e) } else {
                    SpecRow(label: "BIOS") {
                        Text("No BIOS image in this folder")
                        Text("Add the vendor's BIOS file, then rescan.").foregroundStyle(.secondary)
                        Button("Show in Finder") { model.reveal(result) }
                    }
                    if let b = catalog.bmc.first { bmcRow(b) }
                }
            }
            .padding(36)
            .frame(maxWidth: 760, alignment: .leading)
            .frame(maxWidth: .infinity, alignment: .topLeading)
        }
        .sheet(isPresented: $model.editingBoard) {
            CatalogEditor(catalog: catalog) {
                model.update(result.id, catalog: $0)
                model.save(result.id)
            }
        }
    }

    private var header: some View {
        HStack(alignment: .center) {
            VStack(alignment: .leading, spacing: 4) {
                Text(catalog.displayName).font(.board(30, .bold)).textSelection(.enabled)
                    .minimumScaleFactor(0.6).lineLimit(1)
                Text(catalog.vendor.rawValue).font(.title3).foregroundStyle(.secondary)
            }
            Spacer(minLength: 16)
            if let e = entry {
                if session.contains(result.id) {
                    Button("Take Off Stick") { session.remove(result.id) }.buttonStyle(BenchButton())
                } else {
                    Button("Put on Stick") {
                        session.add(result, version: e.version)
                        model.selection = LibraryModel.overview
                    }
                    .buttonStyle(BenchButton(main: true))
                    .disabled(model.isMissing(result, e))
                }
            }
        }
    }

    @ViewBuilder private func sheet(_ e: BiosEntry) -> some View {
        SpecRow(label: "BIOS") {
            if catalog.bios.count > 1 {
                Picker("BIOS version", selection: Binding(get: { e.version }, set: { v in
                    version = v
                    if session.contains(result.id) { session.add(result, version: v) }
                })) {
                    ForEach(catalog.bios) { Text($0.version).tag($0.version) }
                }
                .labelsHidden().fixedSize()
            } else {
                Text(e.version).fontWeight(.semibold)
            }
            if e.date != nil || e.status == .beta {
                Text([e.status == .beta ? "Beta" : nil, e.date].compactMap { $0 }.joined(separator: " · ")).foregroundStyle(.secondary)
            }
            if let n = e.notes { Text(n).fixedSize(horizontal: false, vertical: true) }
        }
        SpecRow(label: "Boots as") {
            Text(e.boot == .legacy ? "Legacy (FreeDOS)" : "UEFI shell")
        }
        if let cmd = stickCommand(e) {
            SpecRow(label: "Runs") {
                HStack(alignment: .firstTextBaseline) {
                    Text(cmd).font(.body.monospaced()).textSelection(.enabled).fixedSize(horizontal: false, vertical: true)
                    CopyButton(text: cmd, title: "Copy command").buttonStyle(.borderless)
                }
            }
        }
        if model.isMissing(result, e) { missingRow(e) }
        if let b = catalog.bmc.first { bmcRow(b) }
        let warnings = result.warnings
        if !warnings.isEmpty {
            SpecRow(label: "Read first") {
                ForEach(warnings, id: \.self) { w in
                    Label { Text(w).fixedSize(horizontal: false, vertical: true) } icon: {
                        Image(systemName: "exclamationmark.triangle.fill").foregroundStyle(.orange)
                    }
                }
            }
        }
        SpecRow(label: "At the server") {
            let vendor = VendorSteps.read(package: result.folder.appendingPathComponent(e.path), postFlash: catalog.postFlash)
            StepList(steps: vendor.before + ["Press \(catalog.bootKey) at power-on for the boot menu, and pick \(e.boot.bootEntry).",
                             StickPlanner.needsBMCLogin(result.folder.appendingPathComponent(e.path))
                                ? "Start the flash by hand: its script needs the BMC login, and Read first in the menu shows what to type. The backup may fail, because Supermicro says the AFU tool doesn't work on this board."
                                : e.recipe == .gigabyteUefi && StickPlanner.needsGigabyteTool(result.folder.appendingPathComponent(e.path), script: e.script ?? "f.nsh")
                                ? "Back up from the menu. The stick can't flash this board, because the download lacks Gigabyte's own flash tool. Update the BIOS from the BMC web UI with RBU/image.RBU."
                                : "Back up, then flash. It's a full wipe, so saved BIOS settings are erased. Don't power off while it runs."] + vendor.after)
            if let r = catalog.recovery { Text("If it won't boot: \(r)").foregroundStyle(.secondary).padding(.top, 4) }
        }
        Divider()
        HStack {
            Button("Edit Details…") { model.editingBoard = true }
            Button("Show in Finder") { model.reveal(result) }
        }
        .padding(.top, 16)
    }

    private func missingRow(_ e: BiosEntry) -> some View {
        SpecRow(label: "File") {
            HStack(spacing: 6) {
                Image(systemName: "xmark.octagon.fill").foregroundStyle(.red)
                Text("The BIOS image is missing").fontWeight(.semibold)
            }
            Text("\(e.image) isn't in the folder, so this BIOS can't go on a stick.").foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            Button("Check Again") { model.checkFiles(result) }
        }
    }

    private func bmcRow(_ b: BmcEntry) -> some View {
        SpecRow(label: "BMC") {
            Text(b.version).fontWeight(.semibold)
            Text(b.onStick ? "Goes on the stick as its own menu entry." : b.note ?? "Update it from the BMC web page.")
                .foregroundStyle(b.isWrongFile ? AnyShapeStyle(Color.orange) : AnyShapeStyle(.secondary)).fixedSize(horizontal: false, vertical: true)
        }
    }

    /// The command as it runs on the stick: legacy images get a short DOS name there.
    private func stickCommand(_ e: BiosEntry) -> String? {
        guard var cmd = e.command else { return nil }
        if e.boot == .legacy {
            let name = (e.image as NSString).lastPathComponent
            cmd = cmd.replacingOccurrences(of: name, with: StickNames.dosImageName(name, board: catalog.board, version: e.version))
        }
        return cmd
    }
}
