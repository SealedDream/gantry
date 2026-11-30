import AppKit

/// ER-C02: Edit Locally opens the downloaded copy in TextEdit, at its known system location, never
/// in the file's default handler, so a remote `.command`, `.app` or `.webloc` is only ever text.
/// Same contract as Native Windows (System32 Notepad) and Tauri (`open -t`).
enum TrustedEditor {
    static let appURL = URL(fileURLWithPath: "/System/Applications/TextEdit.app")
    static let bundleID = "com.apple.TextEdit"

    /// Open `file` in TextEdit; `done` gets the editor's bundle id, or an error to show.
    @MainActor
    static func open(_ file: URL, activate: Bool = true, done: @escaping @MainActor (Result<String, Error>) -> Void) {
        guard FileManager.default.fileExists(atPath: appURL.path) else {
            return done(.failure(Missing()))
        }
        let config = NSWorkspace.OpenConfiguration()
        config.activates = activate
        config.promptsUserIfNeeded = false
        NSWorkspace.shared.open([file], withApplicationAt: appURL, configuration: config) { app, error in
            Task { @MainActor in
                if let error { done(.failure(error)) } else { done(.success(app?.bundleIdentifier ?? "-")) }
            }
        }
    }

    struct Missing: LocalizedError {
        var errorDescription: String? { "TextEdit was not found at \(TrustedEditor.appURL.path)." }
    }
}
