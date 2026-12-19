import AppKit
import SwiftUI
import UniformTypeIdentifiers
import StickFlashCore

/// The Format panel: the main choices Rufus has, with the ones that can't work left out.
struct FormatPanel: View {
    @Environment(LibraryModel.self) private var model
    @Environment(StickSession.self) private var session
    @Environment(\.dismiss) private var dismiss
    /// The disk the panel was opened for; the writer refuses any other.
    var disk: DiskInfo
    @State private var options = FormatOptions()
    @State private var imageProblem: String?
    @State private var imageKind: ImageKind?

    private enum Start: String, CaseIterable { case nothing = "Nothing, just files", freedos = "FreeDOS", uefiShell = "UEFI shell", image = "ISO or disk image…" }

    private var start: Binding<Start> {
        Binding {
            switch options.boot { case .nothing: .nothing; case .freedos: .freedos; case .uefiShell: .uefiShell; case .image: .image }
        } set: { new in
            switch new {
            case .nothing: set(.nothing)
            case .freedos: set(.freedos)
            case .uefiShell: set(.uefiShell)
            case .image: chooseImage()
            }
        }
    }

    private func set(_ boot: FormatOptions.Boot) {
        let wasDefault = ["USB STICK", "FREEDOS", "UEFI SHELL"].contains(options.name)
        options.boot = boot
        if wasDefault { options.name = boot == .freedos ? "FREEDOS" : boot == .uefiShell ? "UEFI SHELL" : "USB STICK" }
        options = options.checked
        if case .image = boot {} else { imageProblem = nil; imageKind = nil }
    }

    private var exact: Bool { imageKind == .exact }
    private var needsTemplate: Bool { (options.boot == .freedos || options.boot == .uefiShell) && !session.templateReady }

    var body: some View {
        VStack(alignment: .leading, spacing: 16) {
            VStack(alignment: .leading, spacing: 4) {
                Text("Format “\(disk.displayName)”").font(.title2.weight(.bold))
                Text("\(disk.sizeText) · \(disk.identifier)").foregroundStyle(.secondary)
            }
            Form {
                Picker("Starts", selection: start) { ForEach(Start.allCases, id: \.self) { Text($0.rawValue) } }
                if case .image(let url) = options.boot {
                    LabeledContent("Image") {
                        HStack { Text(url.lastPathComponent).lineLimit(1).truncationMode(.middle); Button("Change…") { chooseImage() } }
                    }
                }
                if !exact {
                    Picker("Partition table", selection: $options.scheme) { ForEach(options.schemes, id: \.self) { Text($0.rawValue) } }
                        .disabled(options.schemes.count == 1)
                    Picker("File system", selection: $options.fileSystem) { ForEach(options.fileSystems, id: \.self) { Text($0.rawValue) } }
                        .disabled(options.fileSystems.count == 1)
                    TextField("Name", text: Binding(get: { options.name }, set: { options.name = FormatOptions.cleanName($0 + "|").isEmpty ? "" : String($0.uppercased().prefix(11)) }))
                }
            }
            .formStyle(.grouped).scrollDisabled(true).fixedSize(horizontal: false, vertical: true)
            Text(hint).font(.callout).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            if let imageProblem { Label(imageProblem, systemImage: "xmark.octagon.fill").foregroundStyle(Color.alarm).fixedSize(horizontal: false, vertical: true) }
            if needsTemplate { Text("Make the boot template first: the main window has the button.").foregroundStyle(Color.alarm) }
            Label("\(disk.contentsText) Everything on it is erased, and this can't be undone.", systemImage: "exclamationmark.triangle.fill")
                .foregroundStyle(Color.esd).fixedSize(horizontal: false, vertical: true)
            HStack {
                Spacer()
                Button("Cancel", role: .cancel) { dismiss() }.keyboardShortcut(.cancelAction)
                Button("Erase and Format", role: .destructive) {
                    dismiss()
                    session.format(options.checked, disk, allowDiskImages: model.allowDiskImages)
                }
                .disabled(imageProblem != nil || needsTemplate || session.isBusy)
            }
            .controlSize(.large)
        }
        .padding(24).frame(width: 500)
    }

    private var hint: String {
        switch options.boot {
        case .nothing: return options.fileSystem == .fat32 ? "FAT32 works everywhere but can't hold files over 4 GB." : "exFAT holds big files. Servers and DOS can't start from it, and most can't read it."
        case .freedos: return "Starts to a DOS prompt. Needs legacy boot at the server."
        case .uefiShell: return "Starts to the UEFI Shell> prompt. Needs UEFI boot with Secure Boot off."
        case .image: return exact ? "The image is written as it is, then read back and compared." : "The ISO's files are copied to a FAT32 stick. It starts in UEFI mode only."
        }
    }

    private func chooseImage() {
        let panel = NSOpenPanel()
        panel.canChooseDirectories = false
        panel.allowedContentTypes = ["iso", "img", "raw", "dd", "bin"].compactMap { UTType(filenameExtension: $0) }
        panel.message = "Choose an ISO or a disk image. It isn't changed."
        guard panel.runModal() == .OK, let url = panel.url else { return }
        set(.image(url))
        do { imageKind = try ImageKind.inspect(url); imageProblem = nil } catch { imageKind = nil; imageProblem = error.localizedDescription }
    }
}
