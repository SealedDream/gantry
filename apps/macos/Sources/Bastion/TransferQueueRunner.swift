import AppKit
import Foundation
import SwiftUI
import BastionCore

/// Runs the file panel's transfer queue (core `TransferQueueModel`) for one SFTP browser: takes the
/// next job when a slot is free, probes the target so the overwrite rule decides before any byte
/// moves, copies with the browser off the main thread, and reports back. Cancelling or pausing a
/// running file tells its copy to stop (ER-C04): over SFTP before the next chunk and before the
/// commit, leaving the target as it was. A copy that already committed is reported as Done.
@MainActor
final class TransferQueueRunner: ObservableObject {
    /// Files copied at once.
    static let parallel: UInt32 = 2
    /// The runner of the files view the UI driver acts on.
    static weak var active: TransferQueueRunner?

    @Published private(set) var jobs: [TransferJobView] = []
    @Published private(set) var summary = TransferSummaryView(active: 0, queued: 0, failed: 0, total: 0, done: 0, speed: 0)
    /// The rule new jobs get when their target already exists.
    @Published var rule: String = UserDefaults.standard.string(forKey: ruleKey) ?? "ask" {
        didSet { UserDefaults.standard.set(rule, forKey: Self.ruleKey) }
    }
    /// Called on the main thread after a job ends, so the browser can reload its folder.
    var onJobEnded: (() -> Void)?
    /// The last error that kept files from being queued at all.
    @Published var queueError: String?

    private static let ruleKey = "bastion.transfers.overwrite"
    private let model = TransferQueueModel(parallel: TransferQueueRunner.parallel)
    private let browser: FilesBrowser
    /// Stop signal of each running copy, by job id. A job stays here until its worker returns,
    /// so a resumed job never starts a second copy beside the one still stopping.
    private var live: [UInt64: TransferCancel] = [:]

    init(browser: FilesBrowser) {
        self.browser = browser
        Self.all.add(self)
    }

    /// Every runner still alive (one per files view), held weakly.
    private static let all = NSHashTable<TransferQueueRunner>.weakObjects()
    /// Files copying or queued across every open files view, for the quit question (CLOSE-01).
    static var runningTransfers: Int {
        all.allObjects.map { Int($0.summary.active) + Int($0.summary.queued) }.reduce(0, +)
    }

    static let rules: [(id: String, title: String)] = [
        ("ask", "Ask"), ("replace", "Replace"), ("replace_if_newer", "Replace if newer"), ("rename", "Keep both"), ("skip", "Skip"),
    ]

    // MARK: Queueing

    /// Queue local files and folders for upload into `remoteDir`; folders are created first.
    /// `rule` overrides the user's overwrite rule (Edit Locally always replaces).
    func upload(_ urls: [URL], into remoteDir: String, rule: String? = nil) {
        enqueue(upload: true, rule: rule) { b in
            let plan = try FileTransfers.planUpload(urls, into: remoteDir, existing: [])
            for folder in plan.folders { try? b.mkdir(path: folder) }
            return plan
        }
    }

    /// Queue remote entries of `remoteDir` for download into `localDir`.
    func download(_ entries: [RemoteFile], from remoteDir: String, into localDir: URL) {
        enqueue(upload: false) { b in
            let plan = try FileTransfers.planDownload(entries, from: remoteDir, into: localDir, with: b, checkExisting: false)
            for folder in plan.folders { try FileManager.default.createDirectory(atPath: folder, withIntermediateDirectories: true) }
            return plan
        }
    }

    private func enqueue(upload: Bool, rule override: String? = nil, _ plan: @escaping @Sendable (FilesBrowser) throws -> FileTransfers.Plan) {
        let b = browser
        let rule = override ?? rule
        Task {
            let result = await Task.detached { Result { try plan(b) } }.value
            switch result {
            case .success(let p):
                queueError = nil
                for item in p.files {
                    do { _ = try model.add(upload: upload, source: item.from, target: item.to, total: item.size, overwrite: rule) }
                    catch { queueError = "\(error)" }
                }
                pump()
            case .failure(let error):
                queueError = (error as? FileTransfers.TransferError)?.errorDescription ?? "\(error)"
            }
        }
    }

    // MARK: Controls

    func pause(_ id: UInt64) { act { try $0.pause(id: id) }; live[id]?.cancel() }
    func resume(_ id: UInt64) { act { try $0.resume(id: id) } }
    /// The P key (V13-MAC-PKEY, parity with Windows #1689): pause a queued or running job, resume a
    /// paused one; other states are left alone. Returns whether it acted.
    /// The selected row of the queue list (the P key acts on it).
    @Published var selected: UInt64?

    /// The queue list's key handler: P with no Command/Shift/Option/Control toggles the selected
    /// transfer. Returns whether the key was used. The UI driver calls this with the same inputs.
    func pauseKey(_ characters: String, _ modifiers: EventModifiers) -> Bool {
        guard characters == "p", modifiers.intersection([.command, .shift, .option, .control]).isEmpty,
              let id = selected else { return false }
        return togglePause(id)
    }

    /// The AppKit view behind the queue list (`QueueAnchor`); finds this list's table.
    weak var anchor: NSView?
    nonisolated(unsafe) private var keyMonitor: Any?
    /// The last key-down the monitor saw (UI driver diagnostics only).
    var lastKeySeen: String?

    func installKeyMonitor() {
        guard keyMonitor == nil else { return }
        keyMonitor = NSEvent.addLocalMonitorForEvents(matching: .keyDown) { [weak self] event in
            guard let self else { return event }
            self.lastKeySeen = "\(event.charactersIgnoringModifiers ?? "?") focus=\(self.listHasFocus(event.window))"
            guard self.listHasFocus(event.window), !event.isARepeat else { return event }
            return self.pauseKey(event.charactersIgnoringModifiers ?? "", Self.modifiers(event.modifierFlags)) ? nil : event
        }
    }

    deinit {
        if let keyMonitor { NSEvent.removeMonitor(keyMonitor) }
    }

    func removeKeyMonitor() {
        if let keyMonitor { NSEvent.removeMonitor(keyMonitor) }
        keyMonitor = nil
    }

    /// This queue's table: the table whose scroll view starts where the anchor does, with its width.
    /// (SwiftUI's scroll view can be taller than the list, other tables overlap it, and a hit test
    /// lands on SwiftUI's hosting views, so neither containment nor hit testing finds it.)
    func queueTable() -> NSTableView? {
        guard let anchor, let window = anchor.window else { return nil }
        let a = anchor.convert(anchor.bounds, to: nil)
        func near(_ x: CGFloat, _ y: CGFloat) -> Bool { abs(x - y) <= 2 }
        return window.contentView?.allSubviews(of: NSTableView.self).first { t in
            let box = t.enclosingScrollView ?? t
            let r = box.convert(box.bounds, to: nil)
            return !box.isHiddenOrHasHiddenAncestor && near(r.minX, a.minX) && near(r.width, a.width) && near(r.minY, a.minY)
        }
    }

    /// The first responder is this queue's table (a text field's editor is an NSText, never a table).
    func listHasFocus(_ window: NSWindow?) -> Bool {
        guard let responder = window?.firstResponder as? NSTableView else { return false }
        return responder === queueTable()
    }

    static func modifiers(_ f: NSEvent.ModifierFlags) -> EventModifiers {
        var m = EventModifiers()
        if f.contains(.command) { m.insert(.command) }
        if f.contains(.shift) { m.insert(.shift) }
        if f.contains(.option) { m.insert(.option) }
        if f.contains(.control) { m.insert(.control) }
        return m
    }

    @discardableResult func togglePause(_ id: UInt64) -> Bool {
        switch jobs.first(where: { $0.id == id })?.state {
        case "queued", "running": pause(id); return true
        case "paused": resume(id); return true
        default: return false
        }
    }
    func retry(_ id: UInt64) { act { try $0.retry(id: id) } }
    func cancel(_ id: UInt64) { act { try $0.cancel(id: id) }; live[id]?.cancel() }
    func answer(_ id: UInt64, rule: String) { act { try $0.answerConflict(id: id, rule: rule) } }
    func clearFinished() { model.clearFinished(); refresh() }

    private func act(_ f: (TransferQueueModel) throws -> Void) {
        do { try f(model) } catch { queueError = "\(error)" }
        pump()
    }

    // MARK: Worker

    private func refresh() {
        jobs = model.jobs()
        summary = model.summary()
    }

    /// Start every job a free slot allows.
    private func pump() {
        while let next = model.jobs().first(where: { $0.state == "queued" }), live[next.id] == nil, let job = model.startNext() { run(job) }
        refresh()
    }

    private func run(_ job: TransferJobView) {
        let b = browser
        let m = model
        let stop = TransferCancel()
        live[job.id] = stop
        Task {
            await Task.detached { Self.copy(job, browser: b, model: m, cancel: stop) }.value
            live[job.id] = nil
            pump()
            onJobEnded?()
        }
    }

    /// Probe, resolve and copy one job. Every outcome lands in the model.
    nonisolated private static func copy(_ job: TransferJobView, browser: FilesBrowser, model: TransferQueueModel, cancel: TransferCancel) {
        let upload = job.direction == "upload"
        do {
            let probe = try upload ? remoteProbe(job, browser: browser) : localProbe(job, browser: browser)
            let r = try model.resolve(id: job.id, exists: probe.exists, targetModified: probe.targetModified,
                                      sourceModified: probe.sourceModified, taken: probe.taken)
            guard r.action == "copy" else { return }
            let started = Date()
            let bytes = upload
                ? try browser.uploadCancellable(local: job.source, remote: r.target, overwrite: r.replace, cancel: cancel)
                : try browser.downloadCancellable(remote: job.source, local: r.target, overwrite: r.replace, cancel: cancel)
            // Committed: the core records Done even if a cancel came too late to stop it.
            try model.progress(id: job.id, done: bytes, elapsedMs: UInt64(max(1, Date().timeIntervalSince(started) * 1000)))
            try model.finish(id: job.id)
        } catch {
            try? model.fail(id: job.id, error: (error as? FfiError).map { "\($0)" } ?? error.localizedDescription)
        }
    }

    private struct Probe { var exists: Bool; var targetModified: Int64?; var sourceModified: Int64?; var taken: [String] }

    nonisolated private static func remoteProbe(_ job: TransferJobView, browser: FilesBrowser) throws -> Probe {
        let dir = (job.target as NSString).deletingLastPathComponent
        let name = (job.target as NSString).lastPathComponent
        let listing = try browser.list(path: dir.isEmpty ? "/" : dir)
        let target = listing.first { $0.name == name }
        let source = try? FileManager.default.attributesOfItem(atPath: job.source)[.modificationDate] as? Date
        return Probe(exists: target != nil, targetModified: target?.modified.map(Int64.init), sourceModified: source.map { Int64($0.timeIntervalSince1970) },
                     taken: listing.map(\.name))
    }

    nonisolated private static func localProbe(_ job: TransferJobView, browser: FilesBrowser) throws -> Probe {
        let fm = FileManager.default
        let dir = (job.target as NSString).deletingLastPathComponent
        let exists = fm.fileExists(atPath: job.target)
        let target = try? fm.attributesOfItem(atPath: job.target)[.modificationDate] as? Date
        let sourceDir = (job.source as NSString).deletingLastPathComponent
        let sourceName = (job.source as NSString).lastPathComponent
        let source = exists ? (try? browser.list(path: sourceDir.isEmpty ? "/" : sourceDir))?.first { $0.name == sourceName }?.modified.map(Int64.init) : nil
        return Probe(exists: exists, targetModified: target.map { Int64($0.timeIntervalSince1970) },
                     sourceModified: source, taken: (try? fm.contentsOfDirectory(atPath: dir)) ?? [])
    }
}
