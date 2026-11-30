import Foundation

/// A repeating tick on the main actor, driven by a structured `Task` instead of an `NSTimer`.
///
/// Why not `Timer` + `MainActor.assumeIsolated`: the timer callback can fire while the main run
/// loop is spun from inside another main-actor task (menus, sheets, modal panels). There the
/// runtime's executor check read a stale executor and crashed (SIGSEGV in
/// `swift_task_isMainExecutorImpl`, 1.1 regression `of-c-pages`). A main-actor task needs no
/// isolation check, holds its owner weakly through `tick`, and stops on `stop()` or deinit.
@MainActor
final class MainPoller {
    private var task: Task<Void, Never>?
    let interval: Duration

    init(interval: Duration) { self.interval = interval }

    var isRunning: Bool { task != nil }

    /// Starts ticking; `tick` returns false to stop. No-op while already running.
    func start(_ tick: @escaping @MainActor () -> Bool) {
        guard task == nil else { return }
        let interval = interval
        task = Task { @MainActor [weak self] in
            while !Task.isCancelled {
                do { try await Task.sleep(for: interval) } catch { break }
                if Task.isCancelled || !tick() { break }
            }
            self?.task = nil
        }
    }

    func stop() {
        task?.cancel()
        task = nil
    }

    deinit { task?.cancel() }
}

/// A `Timer` in the main run loop's common modes, for work that must also run inside menu tracking
/// and modal loops (auto-lock, countdowns, UI-driver steps), which a main-actor task cannot do.
///
/// The body runs without `MainActor.assumeIsolated`: that executor check is what crashed in timer
/// callbacks (MAC-TRIGGER-CRASH). A main run-loop timer always fires on the main thread, which the
/// precondition checks, so calling the main-actor body directly is sound.
enum MainRunLoopTimer {
    @discardableResult
    static func schedule(after interval: TimeInterval, repeats: Bool, tolerance: TimeInterval = 0,
                         _ body: @escaping @MainActor () -> Void) -> Timer {
        let t = Timer(timeInterval: interval, repeats: repeats) { _ in runOnMainThread(body) }
        t.tolerance = tolerance
        RunLoop.main.add(t, forMode: .common)
        return t
    }

    /// Runs a main-actor closure from a callback known to be on the main thread.
    static func runOnMainThread(_ body: @MainActor () -> Void) {
        precondition(Thread.isMainThread, "MainRunLoopTimer fired off the main thread")
        withoutActuallyEscaping(body) { b in unsafeBitCast(b, to: (() -> Void).self)() }
    }
}
