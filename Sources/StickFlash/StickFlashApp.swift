import AppKit
import SwiftUI
import StickFlashCore

@main
struct StickFlashApp: App {
    @NSApplicationDelegateAdaptor(AppDelegate.self) private var delegate
    @State private var model = LibraryModel()
    @State private var session = StickSession()

    init() {
        // Build-time helper: `StickFlash --export-iconset DIR` (used by Scripts/make-app.sh).
        let args = CommandLine.arguments
        if let i = args.firstIndex(of: "--export-iconset"), i + 1 < args.count {
            MainActor.assumeIsolated {
                do { try AppIconView.exportIconset(to: URL(fileURLWithPath: args[i + 1])); exit(0) }
                catch { FileHandle.standardError.write(Data("\(error)\n".utf8)); exit(1) }
            }
        }
    }

    var body: some Scene {
        Window("StickFlash", id: "main") {
            ContentView()
                .environment(model)
                .environment(session)
                .frame(minWidth: 1060, minHeight: 660)
                .task {
                    delegate.session = session
                    if !model.hasScanned { model.scan() }
                }
        }
        .windowStyle(.hiddenTitleBar)
        .defaultSize(width: 1320, height: 860)
        .commands {
            CommandMenu("Stick") {
                let shown = model.selected
                let on = shown.map { session.contains($0.id) } ?? false
                Button(on ? "Take Board Off Stick" : "Put Board on Stick") {
                    guard let r = shown else { return }
                    if on { session.remove(r.id) } else { session.add(r) }
                }
                .keyboardShortcut("d")
                .disabled(shown == nil || session.isBusy || (!on && shown.map { model.cantUse($0) } ?? true))
                Button("Clear Stick") { session.clear() }.disabled(session.picks.isEmpty || session.isBusy)
                Divider()
                Button("Test in Emulator") { session.startTest(model) }.keyboardShortcut("t").disabled(!session.canBuild(model))
                Button(session.mode == .iso ? "Save ISO…" : "Erase and Write…") { session.start(model) }.keyboardShortcut(.return).disabled(!session.canWrite(model))
                Divider()
                Button("Format Drive…") { session.confirmingFormat = true }.disabled(session.disk == nil || session.isBusy || session.mode == .iso)
            }
            CommandGroup(replacing: .newItem) {
                Button("Choose Firmware Folder…") { model.chooseLibrary() }.keyboardShortcut("o").disabled(session.isBusy)
                Button("Rescan Library") { model.scan() }.keyboardShortcut("r").disabled(session.isBusy)
                Divider()
                Button("Edit Board Details…") { model.editingBoard = true }.keyboardShortcut("e")
                    .disabled(model.selected == nil || !session.isIdle)
            }
        }

        Settings {
            SettingsView().environment(model).environment(session)
        }
    }
}

final class AppDelegate: NSObject, NSApplicationDelegate {
    func applicationDidFinishLaunching(_ notification: Notification) {
        NSApp.setActivationPolicy(.regular)
        if let icon = AppIconView.image(size: 512) { NSApp.applicationIconImage = icon }
        NSApp.activate(ignoringOtherApps: true)
    }

    weak var session: StickSession?

    /// Quitting mid-write leaves a half-made stick, and quitting mid-test would leave the emulator running.
    func applicationShouldTerminate(_ sender: NSApplication) -> NSApplication.TerminateReply {
        guard let session else { return .terminateNow }
        if session.isWriting {
            let alert = NSAlert()
            alert.messageText = "A stick is still being written"
            alert.informativeText = "If you quit now, the stick won't be usable until you write it again."
            alert.addButton(withTitle: "Keep Writing")
            alert.addButton(withTitle: "Quit Anyway")
            return alert.runModal() == .alertFirstButtonReturn ? .terminateCancel : .terminateNow
        }
        if session.isTesting, let test = session.testTask {
            session.stopTest()
            Task { await test.value; sender.reply(toApplicationShouldTerminate: true) }
            return .terminateLater
        }
        return .terminateNow
    }

    func applicationShouldTerminateAfterLastWindowClosed(_ sender: NSApplication) -> Bool { true }
}

struct SettingsView: View {
    @Environment(LibraryModel.self) private var model
    @Environment(StickSession.self) private var session
    @State private var allowImages = UserDefaults.standard.bool(forKey: "AllowDiskImages")

    var body: some View {
        Form {
            Section("Firmware library") {
                LabeledContent("Folder") {
                    HStack {
                        Text(model.root.path.replacingOccurrences(of: NSHomeDirectory(), with: "~"))
                            .lineLimit(1).truncationMode(.middle).foregroundStyle(.secondary)
                        Button("Change…") { model.chooseLibrary() }
                    }
                }
            }
            Section("Boot template") {
                LabeledContent("Status") {
                    if session.templateReady {
                        Label("Ready", systemImage: "checkmark.circle.fill").foregroundStyle(.green)
                    } else {
                        Label("Not built yet: set it up next to the stick", systemImage: "exclamationmark.circle").foregroundStyle(.orange)
                    }
                }
                if session.templateReady {
                    LabeledContent("") {
                        Button("Rebuild…") {
                            try? FileManager.default.removeItem(at: StickTemplate.defaultURL)
                            session.templateReady = StickTemplate.exists
                        }
                        .disabled(session.isBusy)
                        .help("Removes the template, so it can be built again from the NY1 image.")
                    }
                }
            }
            Section {
                Toggle("Show disk images as stick targets", isOn: $allowImages)
                    .onChange(of: allowImages) { _, v in model.allowDiskImages = v }
            } header: {
                Text("Testing")
            } footer: {
                Text("For trying the whole flow on a mounted disk image instead of a real USB stick. Internal disks are never listed.")
            }
        }
        .formStyle(.grouped)
        .frame(width: 520)
        .fixedSize(horizontal: false, vertical: true)
    }
}
