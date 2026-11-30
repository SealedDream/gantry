import CoreGraphics
// Short windows: the Credentials list gives way so the Library outline keeps its minimum. Run by sidebar-fit-test.sh.
var failures = 0
func check(_ ok: Bool, _ what: String) { print("\(ok ? "PASS" : "FAIL") \(what)"); if !ok { failures += 1 } }

check(SidebarFit.squeeze(current: 0, visible: 300, minimum: 128, limit: 600) == 0, "room to spare: no squeeze")
check(SidebarFit.squeeze(current: 0, visible: 40, minimum: 128, limit: 600) == 88, "outline at 40: the list gives 88")
check(SidebarFit.squeeze(current: 88, visible: 128, minimum: 128, limit: 600) == 88, "at the minimum: stable")
check(SidebarFit.squeeze(current: 88, visible: 228, minimum: 128, limit: 600) == 0, "window taller again: the list gets its height back")
check(SidebarFit.squeeze(current: 590, visible: 0, minimum: 128, limit: 600) == 600, "capped at the list's largest height")
exit(failures == 0 ? 0 : 1)
