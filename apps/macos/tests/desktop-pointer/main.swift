import CoreGraphics

var failures = 0
func check(_ ok: Bool, _ name: String) { print("\(ok ? "PASS" : "FAIL") \(name)"); if !ok { failures += 1 } }

// A 800x800 desktop scaled into a 1000x500 view: picture 500x500 at x 250…750.
let rect = CGRect(x: 250, y: 0, width: 500, height: 500), size = CGSize(width: 800, height: 800)
let margin = CGPoint(x: 100, y: 250), inside = CGPoint(x: 500, y: 250)

check(DesktopPointerGate.toDesktop(margin, rect: rect, size: size) == nil, "margin maps to nothing")
check(DesktopPointerGate.toDesktop(CGPoint(x: 750, y: 250), rect: rect, size: size) == nil, "right edge is outside")
let mid = DesktopPointerGate.toDesktop(inside, rect: rect, size: size)
check(mid?.x == 400 && mid?.y == 400, "inside maps to desktop pixels")
let edge = DesktopPointerGate.toDesktop(margin, rect: rect, size: size, clamp: true)
check(edge?.x == 0 && edge?.y == 400, "clamped margin maps to the left edge")
check(DesktopPointerGate.toDesktop(inside, rect: .zero, size: .zero) == nil, "no frame yet maps to nothing")

var g = DesktopPointerGate()
check(!g.press(.left, inside: false) && !g.release(.left), "margin click sends nothing")
check(g.move(inside: nil, clamped: edge) == nil, "drag from the margin sends no pointer")
check(!g.release(.left), "release after a margin drag sends nothing")
check(g.press(.left, inside: true), "inside press is sent")
check(g.move(inside: nil, clamped: edge)?.x == 0, "drag from inside follows, clamped, into the margin")
check(g.release(.left) && !g.release(.left), "one release, at the margin")
_ = g.press(.left, inside: true); _ = g.press(.right, inside: true)
check(Set(g.releaseAll()) == [.left, .right] && g.held.isEmpty, "focus loss lets go of every held button")

print(failures == 0 ? "ALL PASS" : "\(failures) FAILED")
if failures > 0 { exit(1) }
