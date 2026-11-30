import Foundation

/// 1.1: Personal cannot open because this Mac has no device key for it (a stale or copied profile).
/// The recovery alert offers another file, a new empty library with the old file moved aside, or
/// Quit. Nothing is deleted. Foundation only, so `tests/library-recovery` compiles it alone.
enum LibraryRecovery {
    /// The core's message for a document whose device key is missing (core/src/personal.rs).
    static let missingKeyText = "no device key for"

    static func isMissingDeviceKey(_ message: String?) -> Bool {
        message?.localizedCaseInsensitiveContains(missingKeyText) ?? false
    }

    /// "Personal.unopened-20261127-142501.gantry" next to the file, with a counter when taken.
    static func asidePath(_ url: URL, now: Date, exists: (URL) -> Bool) -> URL {
        let f = DateFormatter()
        f.locale = Locale(identifier: "en_US_POSIX")
        f.dateFormat = "yyyyMMdd-HHmmss"
        let dir = url.deletingLastPathComponent()
        let ext = url.pathExtension
        let stem = "\(url.deletingPathExtension().lastPathComponent).unopened-\(f.string(from: now))"
        func named(_ s: String) -> URL { dir.appendingPathComponent(ext.isEmpty ? s : "\(s).\(ext)") }
        var candidate = named(stem)
        var n = 2
        while exists(candidate) { candidate = named("\(stem)-\(n)"); n += 1 }
        return candidate
    }

    /// Renames `url` aside (never a delete); returns where it went, or nil when there was no file.
    static func moveAside(_ url: URL) throws -> URL? {
        let fm = FileManager.default
        guard fm.fileExists(atPath: url.path) else { return nil }
        let aside = asidePath(url, now: Date()) { fm.fileExists(atPath: $0.path) }
        try fm.moveItem(at: url, to: aside)
        return aside
    }
}
