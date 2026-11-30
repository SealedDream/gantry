import AppKit

// ER-C02: the trusted editor is TextEdit at its fixed system path, not a file association.
var failed = 0
func check(_ ok: Bool, _ name: String) { print((ok ? "PASS " : "FAIL ") + name); if !ok { failed += 1 } }
check(TrustedEditor.appURL.path == "/System/Applications/TextEdit.app", "editor path is fixed")
check(FileManager.default.fileExists(atPath: TrustedEditor.appURL.path), "TextEdit exists on this Mac")
check(Bundle(url: TrustedEditor.appURL)?.bundleIdentifier == TrustedEditor.bundleID, "bundle id matches")
check(TrustedEditor.Missing().errorDescription?.contains("TextEdit") == true, "missing editor message is actionable")
exit(failed == 0 ? 0 : 1)
