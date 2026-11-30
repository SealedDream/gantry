import AppKit
import Foundation
import BastionCore

/// 1.1 (first-launch document): where the Personal library file lives and its backups. The chosen
/// path is stored in the data folder (`library-location`, one line); without it the default
/// `~/Documents/Gantry/Personal.<ext>` is used, so existing installs keep working with no prompt.
@MainActor
enum LibraryFile {
    static let defaultName = "My Connections"
    static let maxBackups = 10
    private static let locationName = "library-location"
    private static let backupFolderName = "Backups"

    static var locationFile: URL { LibraryModel.dataDir.appendingPathComponent(locationName) }

    /// The path the user picked (first launch or Open Existing), if any.
    static var stored: URL? {
        guard let text = try? String(contentsOf: locationFile, encoding: .utf8) else { return nil }
        let path = text.trimmingCharacters(in: .whitespacesAndNewlines)
        return path.isEmpty ? nil : URL(fileURLWithPath: path)
    }

    static func store(_ url: URL) throws {
        try FileManager.default.createDirectory(at: LibraryModel.dataDir, withIntermediateDirectories: true)
        try (url.standardizedFileURL.path + "\n").write(to: locationFile, atomically: true, encoding: .utf8)
    }

    /// `~/Documents/Gantry`: the first-launch form's suggested folder.
    static var defaultFolder: URL {
        // Test builds: the first-launch hook keeps the new file in the test folder.
        if TestHooks.env("BASTION_FIRST_LAUNCH") != nil { return LibraryModel.dataDir }
        return FileManager.default.urls(for: .documentDirectory, in: .userDomainMask)[0]
            .appendingPathComponent(AppRename.newName, isDirectory: true)
    }

    /// First launch: nothing chosen, no Personal file at the default path, no older layout.
    static func needsFirstLaunch(defaultPath: URL?) -> Bool {
        // Test builds: BASTION_FIRST_LAUNCH=1 shows the form with a BASTION_LIBRARY test folder (screenshots, suites).
        if TestHooks.env("BASTION_FIRST_LAUNCH") != nil { return stored == nil }
        guard DocumentGate.enabled, TestHooks.libraryOverride == nil, stored == nil, let defaultPath else { return false }
        let fm = FileManager.default
        return !fm.fileExists(atPath: defaultPath.path) && !fm.fileExists(atPath: LibraryModel.libraryPath.path)
    }

    /// `<folder>/<name>.<ext>`; the name's path separators become dashes.
    static func target(name: String, folder: URL) -> URL {
        let safe = name.trimmingCharacters(in: .whitespaces)
            .replacingOccurrences(of: "/", with: "-").replacingOccurrences(of: ":", with: "-")
        return folder.appendingPathComponent("\(safe).\(documentExtension())")
    }

    // MARK: Backups

    static var backupFolder: URL { LibraryModel.dataDir.appendingPathComponent(backupFolderName, isDirectory: true) }

    /// Copy the library file to `Backups/<stem> <date>.<ext>` (0600) and keep the newest ten.
    @discardableResult
    static func backUp(_ file: URL) throws -> URL {
        let fm = FileManager.default
        try fm.createDirectory(at: backupFolder, withIntermediateDirectories: true, attributes: [.posixPermissions: 0o700])
        let stamp = backupStamp.string(from: Date())
        let stem = file.deletingPathExtension().lastPathComponent
        let dest = backupFolder.appendingPathComponent("\(stem) \(stamp).\(file.pathExtension)")
        if fm.fileExists(atPath: dest.path) { try fm.removeItem(at: dest) }
        try fm.copyItem(at: file, to: dest)
        try fm.setAttributes([.posixPermissions: 0o600], ofItemAtPath: dest.path)
        prune(stem: stem)
        return dest
    }

    /// The newest backup's date, or nil when there is none.
    static var lastBackup: Date? { backups().first?.1 }

    private static func backups(stem: String? = nil) -> [(URL, Date)] {
        let items = (try? FileManager.default.contentsOfDirectory(at: backupFolder, includingPropertiesForKeys: [.contentModificationDateKey])) ?? []
        return items
            .filter { stem == nil || $0.lastPathComponent.hasPrefix(stem! + " ") }
            .compactMap { url in (try? url.resourceValues(forKeys: [.contentModificationDateKey]).contentModificationDate).map { (url, $0) } }
            .sorted { $0.1 > $1.1 }
    }

    private static func prune(stem: String) {
        for (url, _) in backups(stem: stem).dropFirst(maxBackups) { try? FileManager.default.removeItem(at: url) }
    }

    private static let backupStamp: DateFormatter = {
        let f = DateFormatter()
        f.locale = Locale(identifier: "en_US_POSIX")
        f.dateFormat = "yyyy-MM-dd HHmmss"
        return f
    }()

    static func lastBackupText(_ date: Date?) -> String {
        guard let date else { return "Never" }
        return date.formatted(date: .abbreviated, time: .shortened)
    }
}

extension LibraryModel {
    /// The open Personal file, if it is stored as a document.
    var personalFileURL: URL? {
        guard let path = personalDocument?.info().path, !path.isEmpty else { return nil }
        return URL(fileURLWithPath: path)
    }

    func showPersonalInFinder() {
        guard let url = personalFileURL else { return }
        NSWorkspace.shared.activateFileViewerSelecting([url])
    }

    func backUpPersonal() {
        guard let url = personalFileURL else { error = "The library is not stored as a file yet."; return }
        do { try LibraryFile.backUp(url) } catch { self.error = "Could not back up the library: \(KeychainQuiet.message(error))" }
    }
}
