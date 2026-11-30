import Foundation

// LibraryRecovery.swift (1.1): missing-key detection and the move-aside rename. One line per check.
var failures = 0
func check(_ name: String, _ ok: Bool) { print(ok ? "PASS \(name)" : "FAIL \(name)"); if !ok { failures += 1 } }

check("recognises the core's missing-key error", LibraryRecovery.isMissingDeviceKey("not found: no device key for 1b2c"))
check("ignores other errors", !LibraryRecovery.isMissingDeviceKey("wrong password") && !LibraryRecovery.isMissingDeviceKey(nil))

var c = DateComponents(); c.year = 2026; c.month = 11; c.day = 27; c.hour = 14; c.minute = 25; c.second = 1
let now = Calendar.current.date(from: c)!
let file = URL(fileURLWithPath: "/docs/Gantry/Personal.gantry")
let first = LibraryRecovery.asidePath(file, now: now) { _ in false }
check("aside name keeps the extension", first.lastPathComponent == "Personal.unopened-20261127-142501.gantry")
let second = LibraryRecovery.asidePath(file, now: now) { $0 == first }
check("aside name never reuses a taken name", second.lastPathComponent == "Personal.unopened-20261127-142501-2.gantry")

let dir = FileManager.default.temporaryDirectory.appendingPathComponent("gantry-recovery-\(UUID().uuidString)")
try! FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
defer { try? FileManager.default.removeItem(at: dir) }
let real = dir.appendingPathComponent("Personal.gantry")
try! Data("data".utf8).write(to: real)
let aside = try! LibraryRecovery.moveAside(real)!
check("move aside renames the file", !FileManager.default.fileExists(atPath: real.path))
check("move aside keeps the bytes", (try? String(contentsOf: aside, encoding: .utf8)) == "data")
check("nothing to move gives nil", (try? LibraryRecovery.moveAside(real)) == .some(nil))

print(failures == 0 ? "ALL PASS" : "\(failures) FAILED")
exit(Int32(failures))
