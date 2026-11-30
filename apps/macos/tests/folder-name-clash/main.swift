import Foundation

var failed = 0
func check(_ name: String, _ ok: Bool) { print(ok ? "PASS \(name)" : "FAIL \(name)"); if !ok { failed += 1 } }

check("a twin name in the same folder is refused with Windows' wording",
      FolderNameClash.message(name: "child", siblings: ["Child", "Other"], parentName: "UIA Folder") == "A folder named “child” already exists in UIA Folder.")
check("a twin at the top level names the top level",
      FolderNameClash.message(name: "Lab", siblings: ["lab"], parentName: nil) == "A folder named “Lab” already exists at the top level.")
check("a free name is allowed", FolderNameClash.message(name: "New", siblings: ["Child"], parentName: "UIA Folder") == nil)
check("no siblings: allowed", FolderNameClash.message(name: "Child", siblings: [], parentName: nil) == nil)
exit(failed == 0 ? 0 : 1)
