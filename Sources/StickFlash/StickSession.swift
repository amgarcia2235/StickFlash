import AppKit
import Foundation
import Observation
import StickFlashCore

/// The stick being put together: what's on it, where it goes, and the write or boot test in progress.
@Observable @MainActor
final class StickSession {
    enum RunState {
        case idle
        case writing
        case done(WriteReport, instructions: String)
        case formatted(FormatReport)
        case failed(String)
        case testing
        case tested(TestOutcome)
    }

    enum TestOutcome: Equatable { case passed, failed, stopped, couldNotRun(String) }

    struct TestLine: Identifiable {
        let id = UUID()
        var check: BootCheck
    }

    /// Everything the plan depends on; a change means it has to be worked out again.
    struct PlanKey: Equatable {
        var mode: StickMode
        var picks: [ScanResult.ID: String]
        var catalogs: [BoardCatalog]
        var scan: Int
    }

    private(set) var mode: StickMode = .menu
    /// Picked boards and the BIOS version picked for each.
    private(set) var picks: [ScanResult.ID: String] = [:]
    private(set) var plan = StickPlan(mode: .menu)
    /// Why the picked board can't go on an auto-flash stick.
    private(set) var autoBlocker: String?
    /// Why the picked board can't go on an iKVM ISO.
    private(set) var isoBlocker: String?
    /// The last ISO that was saved.
    private(set) var savedISO: URL?

    var disks: [DiskInfo] = []
    var diskID: String?
    /// Why a listed disk can't be used, by the same rules the writer enforces.
    private(set) var diskProblems: [String: String] = [:]
    var templateReady = StickTemplate.exists
    var templateBuilding = false
    var templateMessage: String?

    var run: RunState = .idle
    var confirming = false
    var confirmingFormat = false
    /// The Format button started this run, so the screens talk about that and not about boards.
    private(set) var isFormat = false
    var phase: WritePhase = .checking
    var phaseFraction: Double?
    var startedAt = Date()
    var testLines: [TestLine] = []
    var testMessage = ""

    private var pollTask: Task<Void, Never>?
    private(set) var testTask: Task<Void, Never>?

    static var defaultNY1Image: URL {
        URL(fileURLWithPath: NSHomeDirectory() + "/Documents/Work/NY1/NY1-BIOS-USB-v2/NY1-BIOS-USB.img")
    }

    var isWriting: Bool { if case .writing = run { return true } else { return false } }
    var isTesting: Bool { if case .testing = run { return true } else { return false } }
    var isBusy: Bool { isWriting || isTesting }
    var isIdle: Bool { if case .idle = run { return true } else { return false } }
    var disk: DiskInfo? { disks.first { $0.id == diskID } }

    /// How full the stick drawing is: finished phases plus the part of the current one.
    var progress: Double {
        switch run {
        case .writing: return (Double(phase.rawValue) + (phaseFraction ?? 0)) / Double(WritePhase.allCases.count)
        case .done, .formatted: return 1
        default: return 0
        }
    }

    // MARK: What goes on the stick

    func contains(_ id: ScanResult.ID) -> Bool { picks[id] != nil }

    func add(_ r: ScanResult, version: String? = nil) {
        guard !isBusy, let v = version ?? r.catalog.bios.first?.version else { return }
        // A second board only fits on a menu stick.
        if mode.holdsOneBoard, !picks.isEmpty, picks[r.id] == nil { mode = .menu }
        picks[r.id] = v
        backToBoards()
    }

    func remove(_ id: ScanResult.ID) {
        guard !isBusy else { return }
        picks[id] = nil
        backToBoards()
    }

    func clear() {
        guard !isBusy else { return }
        picks = [:]
        backToBoards()
    }

    func choose(_ new: StickMode) {
        guard !isBusy, !new.holdsOneBoard || picks.count <= 1 else { return }
        mode = new
        backToBoards()
    }

    /// Leaves a finished result behind, since it was about a different stick.
    private func backToBoards() { if !isBusy { run = .idle } }

    func selections(from results: [ScanResult]) -> [StickSelection] {
        results.compactMap { r in
            guard let v = picks[r.id], let e = r.catalog.bios.first(where: { $0.version == v }) else { return nil }
            return StickSelection(folder: r.folder, catalog: r.catalog, entry: e)
        }
    }

    func planKey(_ model: LibraryModel) -> PlanKey {
        PlanKey(mode: mode, picks: picks, catalogs: model.results.filter { picks[$0.id] != nil }.map(\.catalog), scan: model.scanCount)
    }

    func replan(_ model: LibraryModel) {
        if !model.results.isEmpty, !isBusy {
            // Drop picks whose board or version is gone after a rescan or an edit.
            let live = picks.filter { id, v in model.results.contains { $0.id == id && $0.catalog.bios.contains { $0.version == v } } }
            if live != picks { picks = live }
        }
        let sels = selections(from: model.results)
        guard !sels.isEmpty else { plan = StickPlan(mode: mode); autoBlocker = nil; isoBlocker = nil; return }
        plan = StickPlanner.plan(sels, mode: mode)
        autoBlocker = sels.count == 1 ? StickPlanner.plan(sels, mode: .auto).blockers.first : nil
        isoBlocker = sels.count == 1 ? StickPlanner.plan(sels, mode: .iso).blockers.first : nil
    }

    /// Everything that stops this stick from being made, files first.
    func problems(_ model: LibraryModel) -> [String] {
        let files = model.results.compactMap { r -> String? in
            guard let v = picks[r.id], let e = r.catalog.bios.first(where: { $0.version == v }) else { return nil }
            return model.isMissing(r, e) ? "\(r.catalog.displayName): the BIOS image isn't in the folder." : nil
        }
        return files.isEmpty ? plan.blockers : files
    }

    func canBuild(_ model: LibraryModel) -> Bool {
        !picks.isEmpty && templateReady && !templateBuilding && !isBusy && problems(model).isEmpty
    }

    func canWrite(_ model: LibraryModel) -> Bool { canBuild(model) && (mode == .iso || disk != nil) }

    // MARK: Disks

    func startPolling(includeDiskImages: Bool) {
        pollTask?.cancel()
        pollTask = Task { [weak self] in
            while !Task.isCancelled {
                let (found, problems) = await Task.detached { () -> ([DiskInfo], [String: String]) in
                    let disks = (try? Disks.listExternal(includeDiskImages: includeDiskImages)) ?? []
                    var problems: [String: String] = [:]
                    for d in disks {
                        do { try Disks.checkWritable(d, minimumSize: StickTemplate.size, allowDiskImage: includeDiskImages) }
                        catch { problems[d.id] = error.localizedDescription }
                    }
                    return (disks, problems)
                }.value
                guard let self, !Task.isCancelled else { return }
                if !self.isWriting {
                    if problems != self.diskProblems { self.diskProblems = problems }
                    if found != self.disks { self.disks = found }
                    // Never swap the target while the erase question is open.
                    if !self.confirming, !self.confirmingFormat {
                        let usable = found.filter { problems[$0.id] == nil }
                        if let id = self.diskID, !usable.contains(where: { $0.id == id }) { self.diskID = nil }
                        if self.diskID == nil, usable.count == 1 { self.diskID = usable[0].id }
                    }
                }
                try? await Task.sleep(for: .seconds(2))
            }
        }
    }

    // MARK: Template

    func buildTemplate(from url: URL) {
        templateBuilding = true
        templateMessage = "Copying \(url.lastPathComponent)…"
        Task {
            do {
                try await Task.detached {
                    try StickTemplate.build(from: url) { line in Task { @MainActor in self.templateMessage = line } }
                }.value
                templateReady = true
                templateMessage = nil
            } catch {
                templateMessage = error.localizedDescription
            }
            templateBuilding = false
        }
    }

    // MARK: Write

    /// `target` is the disk the user was shown in the erase question.
    func write(_ model: LibraryModel, to target: DiskInfo) {
        guard canBuild(model) else { return }
        let sels = selections(from: model.results), mode = self.mode, allowDiskImages = model.allowDiskImages
        isFormat = false
        run = .writing
        phase = .checking
        phaseFraction = 0
        startedAt = Date()
        Task {
            do {
                let (report, instructions) = try await Task.detached {
                    let plan = StickPlanner.plan(sels, mode: mode)
                    let report = try StickWriter(allowDiskImage: allowDiskImages).write(plan, to: target.id, expecting: target) { event in
                        Task { @MainActor in self.apply(event) }
                    }
                    let readme = plan.generated.first { $0.dest == "README.TXT" }?.text
                    return (report, readme ?? Self.menuInstructions(sels))
                }.value
                run = .done(report, instructions: instructions)
            } catch {
                run = .failed(error.localizedDescription)
            }
        }
    }

    /// The main button: an ISO asks where to save, a stick asks before erasing.
    func start(_ model: LibraryModel) {
        guard canWrite(model) else { return }
        guard mode == .iso else { confirming = true; return }
        guard let pick = selections(from: model.results).first else { return }
        let panel = NSSavePanel()
        panel.nameFieldStringValue = ISOWriter.fileName(pick)
        panel.directoryURL = FileManager.default.urls(for: .downloadsDirectory, in: .userDomainMask).first
        panel.message = "Mount this ISO in the BMC's remote console. It doesn't save a BIOS backup."
        panel.prompt = "Save ISO"
        if panel.runModal() == .OK, let url = panel.url { saveISO(pick, to: url) }
    }

    /// Erases `target`, the disk shown in the question, and sets it up as chosen. Picked boards stay picked.
    func format(_ options: FormatOptions, _ target: DiskInfo, allowDiskImages: Bool) {
        guard !isBusy else { return }
        isFormat = true
        run = .writing
        phase = .checking
        phaseFraction = 0
        startedAt = Date()
        Task {
            do {
                let report = try await Task.detached {
                    try StickFormatter(allowDiskImage: allowDiskImages).format(target.id, options, expecting: target) { event in
                        Task { @MainActor in self.apply(event) }
                    }
                }.value
                run = .formatted(report)
            } catch {
                run = .failed(error.localizedDescription)
            }
        }
    }

    private func saveISO(_ pick: StickSelection, to url: URL) {
        isFormat = false
        run = .writing
        phase = .checking
        phaseFraction = 0
        startedAt = Date()
        Task {
            do {
                let (report, instructions) = try await Task.detached {
                    let plan = StickPlanner.plan([pick], mode: .iso)
                    let report = try ISOWriter().write(plan, to: url) { event in Task { @MainActor in self.apply(event) } }
                    return (report, plan.generated.first { $0.dest == "README.TXT" }?.text ?? "")
                }.value
                savedISO = url
                run = .done(report, instructions: instructions)
            } catch {
                run = .failed(error.localizedDescription)
            }
        }
    }

    private func apply(_ event: WriteEvent) {
        guard isWriting, event.phase >= phase else { return }
        phase = event.phase
        phaseFraction = event.fraction
    }

    nonisolated static func menuInstructions(_ sels: [StickSelection]) -> String {
        let keys = Dictionary(grouping: sels, by: \.catalog.bootKey).sorted { $0.key < $1.key }
        let press = keys.count == 1 ? keys[0].key
            : keys.map { "\($0.key) (\($0.value.map(\.catalog.displayName).joined(separator: ", ")))" }.joined(separator: " or ")
        let boots = Set(sels.map { $0.entry.boot == .legacy })
        let pick = boots.count == 2 ? "Legacy boards: the entry WITHOUT \"UEFI\". UEFI boards: the \"UEFI:\" entry (Secure Boot off)."
            : boots.contains(true) ? "Pick the stick: the entry WITHOUT \"UEFI\" (legacy boot)."
            : "Pick the stick: the \"UEFI:\" entry (Secure Boot off)."
        var lines = ["StickFlash menu stick"]
        lines += sels.map { "\($0.catalog.vendor.rawValue) \($0.catalog.displayName)  BIOS \($0.entry.version)  (\($0.entry.boot == .legacy ? "Legacy" : "UEFI") boot)" }
        lines += ["", "1. Plug the stick into a rear USB port and power on.",
                  "2. Press \(press) for the boot menu. \(pick)",
                  "3. Pick the board (\"<< this board\" marks the match), then the version.",
                  "4. Read the notes, back up, then flash. Do not power off while it runs.",
                  "5. When it finishes, pull both power cords for 30 seconds, then load optimized defaults in setup."]
        return lines.joined(separator: "\n")
    }

    // MARK: Boot test

    func startTest(_ model: LibraryModel) {
        guard canBuild(model) else { return }
        let sels = selections(from: model.results), mode = self.mode
        run = .testing
        testLines = []
        testMessage = mode == .iso ? "Making a temporary test ISO…" : "Writing a temporary test stick…"
        startedAt = Date()
        let (events, feed) = AsyncStream.makeStream(of: TestEvent.self)
        testTask = Task {
            let work = Task.detached {
                defer { feed.finish() }
                let plan = StickPlanner.plan(sels, mode: mode)
                try BootTest.run(plan, sels, log: { feed.yield(.message($0)) }, result: { feed.yield(.check($0)) })
            }
            let show = Task {
                for await event in events {
                    switch event {
                    case .message(let m): testMessage = m
                    case .check(let c): if !work.isCancelled { testLines.append(TestLine(check: c)) }
                    }
                }
            }
            let result = await withTaskCancellationHandler { await work.result } onCancel: { work.cancel() }
            await show.value
            if Task.isCancelled {
                run = .tested(.stopped)
            } else if case .failure(let error) = result {
                run = .tested(.couldNotRun(error.localizedDescription))
            } else {
                run = .tested(testLines.allSatisfy(\.check.passed) && !testLines.isEmpty ? .passed : .failed)
            }
        }
    }

    private enum TestEvent: Sendable { case message(String), check(BootCheck) }

    func stopTest() { testTask?.cancel() }
}
