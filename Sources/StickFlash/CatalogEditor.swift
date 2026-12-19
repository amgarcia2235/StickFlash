import SwiftUI
import StickFlashCore

/// Edits a copy of the catalog. Save writes it to stickflash.json in the board's folder.
struct CatalogEditor: View {
    @Environment(\.dismiss) private var dismiss
    @State private var draft: BoardCatalog
    let onDone: (BoardCatalog) -> Void


    init(catalog: BoardCatalog, onDone: @escaping (BoardCatalog) -> Void) {
        _draft = State(initialValue: catalog)
        self.onDone = onDone
    }

    var body: some View {
        VStack(spacing: 0) {
            Form {
                Section("Board") {
                    TextField("Names (comma-separated)", text: list($draft.aliases))
                    TextField("SMBIOS board names to accept at boot", text: list($draft.smbiosMatch))
                    TextField("Boot menu key", text: $draft.bootKey)
                    TextField("Setup key", text: $draft.setupKey)
                    LabeledContent("After flashing (one step per line)") {
                        TextEditor(text: lines($draft.postFlash)).frame(minHeight: 70).font(.body).multilineTextAlignment(.leading)
                    }
                    TextField("Recovery notes", text: optional($draft.recovery), axis: .vertical)
                }
                ForEach($draft.bios) { $entry in
                    Section("BIOS \(entry.version)") {
                        Picker("Recipe", selection: $entry.recipe) {
                            ForEach(Recipe.allCases, id: \.self) { Text($0.displayName).tag($0) }
                        }
                        .onChange(of: entry.recipe) { _, new in entry.boot = new.bootMode }
                        Picker("Boot", selection: $entry.boot) {
                            ForEach(BootMode.allCases, id: \.self) { Text($0.displayName).tag($0) }
                        }
                        Picker("Status", selection: $entry.status) {
                            ForEach(ReleaseStatus.allCases, id: \.self) { Text($0.rawValue).tag($0) }
                        }
                        TextField("Date (YYYY-MM-DD)", text: optional($entry.date))
                        TextField("Command", text: optional($entry.command)).font(.body.monospaced())
                        TextField("Vendor download page", text: optional($entry.vendorUrl))
                        TextField("Notes", text: optional($entry.notes), axis: .vertical)
                    }
                }
            }
            .formStyle(.grouped)
            HStack {
                Text("Saved to stickflash.json in this board's folder.")
                    .font(.caption).foregroundStyle(.secondary)
                Spacer()
                Button("Cancel", role: .cancel) { dismiss() }.keyboardShortcut(.cancelAction)
                Button("Save") { onDone(draft); dismiss() }.keyboardShortcut(.defaultAction).buttonStyle(.borderedProminent)
            }
            .padding()
        }
        .frame(minWidth: 560, minHeight: 600)
    }

    private func list(_ b: Binding<[String]>) -> Binding<String> {
        Binding(get: { b.wrappedValue.joined(separator: ", ") },
                set: { b.wrappedValue = $0.split(separator: ",").map { $0.trimmingCharacters(in: .whitespaces) }.filter { !$0.isEmpty } })
    }

    private func lines(_ b: Binding<[String]>) -> Binding<String> {
        Binding(get: { b.wrappedValue.joined(separator: "\n") },
                set: { b.wrappedValue = $0.split(whereSeparator: \.isNewline).map(String.init) })
    }

    private func optional(_ b: Binding<String?>) -> Binding<String> {
        Binding(get: { b.wrappedValue ?? "" },
                set: { b.wrappedValue = $0.isEmpty ? nil : $0 })
    }
}
