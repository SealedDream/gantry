import Foundation

/// A folder may not take the name of another folder beside it (case-insensitive), as Windows' inline rename
/// (`MainWindow.FolderNameClash`). The core allows twin names; the old New Folder dialog refused them.
enum FolderNameClash {
    /// The refusal text, or nil when `name` is free among `siblings` (the other folders' names in the same parent).
    static func message(name: String, siblings: [String], parentName: String?) -> String? {
        guard siblings.contains(where: { $0.compare(name, options: .caseInsensitive) == .orderedSame }) else { return nil }
        return "A folder named “\(name)” already exists \(parentName.map { "in \($0)" } ?? "at the top level")."
    }
}
