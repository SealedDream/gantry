import AppKit

// MAC-TRIGGER-CRASH: MainPoller ticks on the main thread, stops when tick says so, on stop(),
// and on deinit; and it keeps ticking while the main run loop is spun from inside a main-actor
// task (the nested-run-loop case that crashed the Timer + assumeIsolated version).
var failures = 0
@MainActor func check(_ ok: Bool, _ what: String) { if !ok { failures += 1; print("FAIL:", what) } else { print("ok:", what) } }

func spinTracking(_ s: Double) { _ = RunLoop.main.run(mode: RunLoop.Mode("NSEventTrackingRunLoopMode"), before: Date().addingTimeInterval(s)) }
func spin(_ s: Double) { RunLoop.main.run(until: Date().addingTimeInterval(s)) }

@MainActor func run() async {
    var n = 0; var offMain = false
    let p = MainPoller(interval: .milliseconds(10))
    p.start { if !Thread.isMainThread { offMain = true }; n += 1; return n < 5 }
    try? await Task.sleep(for: .milliseconds(300))
    check(n == 5, "stops when tick returns false (n=\(n))")
    check(!p.isRunning, "not running after tick returned false")
    check(!offMain, "ticks on the main thread")

    var m = 0
    p.start { m += 1; return true }
    try? await Task.sleep(for: .milliseconds(100))
    p.stop(); let at = m
    try? await Task.sleep(for: .milliseconds(100))
    check(at > 0 && m == at, "stop() halts ticking (\(at) then \(m))")

    var k = 0
    do { let q = MainPoller(interval: .milliseconds(10)); q.start { k += 1; return true } }
    try? await Task.sleep(for: .milliseconds(100))
    check(k <= 1, "deinit cancels (k=\(k))")

    // Nested run loop from inside a main-actor task: like a modal panel or menu tracking.
    var nested = 0
    p.start { nested += 1; return true }
    spin(0.2)
    let during = nested
    try? await Task.sleep(for: .milliseconds(100))
    p.stop()
    check(nested > during, "no crash in nested run-loop spin, ticks resume after (\(during) then \(nested))")
}

@MainActor func runTimer() async {
    // A running NSApplication puts the event-tracking mode in the common modes; do the same here.
CFRunLoopAddCommonMode(CFRunLoopGetMain(), CFRunLoopMode("NSEventTrackingRunLoopMode" as CFString))
    // Common-mode timer: fires on the main thread inside a nested run loop (menu or modal case).
    var once = 0
    MainRunLoopTimer.schedule(after: 0.01, repeats: false) { once += 1 }
    try? await Task.sleep(for: .milliseconds(100))
    check(once == 1, "one-shot fires once (\(once))")
}

// Common-mode timer inside an event-tracking run loop (a menu or modal), run from the main thread.
// A running NSApplication puts the event-tracking mode in the common modes; do the same here.
CFRunLoopAddCommonMode(CFRunLoopGetMain(), CFRunLoopMode("NSEventTrackingRunLoopMode" as CFString))
nonisolated(unsafe) var fired = 0; nonisolated(unsafe) var timerOffMain = false
let tracked = MainRunLoopTimer.schedule(after: 0.01, repeats: true) {
    if !Thread.isMainThread { timerOffMain = true }
    fired += 1
}
spinTracking(0.2)
tracked.invalidate(); let firedAt = fired
spin(0.05)
check(firedAt > 0, "common-mode timer fires inside a tracking run loop (\(firedAt))")
check(!timerOffMain, "common-mode timer runs on the main thread")
check(fired == firedAt, "invalidate stops the timer")

Task { @MainActor in
    await run()
    await runTimer()
    exit(failures == 0 ? 0 : 1)
}
RunLoop.main.run()
