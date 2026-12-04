import CoreGraphics
// V13-TREE-150: the Library column's split between the outline and its sections (same cases as Native Windows'
// tests/sidebar-split-unit). Row 39 = a 26 pt row at 150 %; a section's minimum = header 30 + one row 39 = 69.
var failures = 0
func check(_ ok: Bool, _ what: String) { print("\(ok ? "PASS" : "FAIL") \(what)"); if !ok { failures += 1 } }
func near(_ a: CGFloat?, _ b: CGFloat) -> Bool { a.map { abs($0 - b) <= 0.5 } ?? false }
let row: CGFloat = 39, token: CGFloat = 128, minS: CGFloat = 69

var s = SidebarFit.split(free: 900, rowHeight: row, contentHeight: 20 * row, tokenFloor: token, natural: [200, 150], minimum: [minS, minS])
check(near(s.treeFloor, 450) && s.caps.allSatisfy { $0 == nil }, "tall column: half the column, sections uncapped")
s = SidebarFit.split(free: 400, rowHeight: row, contentHeight: 13 * row, tokenFloor: token, natural: [300, 250], minimum: [minS, minS])
check(near(s.treeFloor, 234) && near(s.caps.compactMap { $0 }.reduce(0, +), 166) && s.caps.allSatisfy { ($0 ?? 0) >= minS - 0.5 },
      "800x600 at 150 %: heading + five rows, sections share the rest above header + one row")
s = SidebarFit.split(free: 280, rowHeight: row, contentHeight: 13 * row, tokenFloor: token, natural: [300, 250], minimum: [minS, minS])
check(near(s.treeFloor, 142) && near(s.caps[0], minS) && near(s.caps[1], minS), "640x480 at 150 %: outline yields, sections keep header + one row")
s = SidebarFit.split(free: 100, rowHeight: row, contentHeight: 13 * row, tokenFloor: token, natural: [300, 250], minimum: [minS, minS])
check(near(s.treeFloor, 0) && s.caps.allSatisfy { ($0 ?? 0) >= minS - 0.5 }, "column shorter than the minimums: sections never vanish")
s = SidebarFit.split(free: 400, rowHeight: row, contentHeight: 3 * row, tokenFloor: token, natural: [300, 250], minimum: [minS, minS])
check(near(s.treeFloor, 128), "small library (3 rows): token floor")
s = SidebarFit.split(free: 400, rowHeight: row, contentHeight: 0, tokenFloor: token, natural: [300, 250], minimum: [minS, minS])
check(near(s.treeFloor, 128), "empty library: token floor")
s = SidebarFit.split(free: 400, rowHeight: row, contentHeight: 2 * row, tokenFloor: token, natural: [100, 100], minimum: [minS, minS])
check(near(s.treeFloor, 128) && s.caps.allSatisfy { $0 == nil }, "collapsed folders: token floor, sections fit")
s = SidebarFit.split(free: 400, rowHeight: row, contentHeight: 13 * row, tokenFloor: token, natural: [30, 400], minimum: [minS, minS])
check(near(s.caps[0], 30) && near(s.caps[1], 136), "collapsed section (header only) keeps its height, the other takes the rest")
let c = SidebarFit.caps(natural: [300, 300], minimum: [minS, minS], room: 300)
check(near(c[0], 150) && near(c[1], 150), "equal share when both exceed it")
s = SidebarFit.split(free: 400, rowHeight: row, contentHeight: 13 * row, tokenFloor: token, natural: [], minimum: [])
check(near(s.treeFloor, 234) && s.caps.isEmpty, "no sections: the outline floor alone")
exit(failures == 0 ? 0 : 1)
