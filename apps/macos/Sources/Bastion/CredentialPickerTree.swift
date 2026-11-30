import SwiftUI
import BastionCore

/// Rows for a credential picker: credentials grouped under their folder path (root first, then
/// folders in tree order), names only and never a secret. Shared by the inspector and the property
/// dialog so both show the same tree, and by the UI driver.
struct CredentialPickerGroup: Identifiable {
    /// `Customers › Acme`; nil for credentials at the section root.
    let header: String?
    let items: [CredentialTreeItemView]
    var id: String { header ?? "" }

    static func build(_ tree: [CredentialTreeItemView]) -> [CredentialPickerGroup] {
        var out: [CredentialPickerGroup] = []
        func walk(_ nodes: [CredentialNode], path: [String]) {
            let creds = nodes.filter { !$0.item.isFolder }.map(\.item)
            if !creds.isEmpty {
                out.append(CredentialPickerGroup(header: path.isEmpty ? nil : path.joined(separator: " › "), items: creds))
            }
            for f in nodes where f.item.isFolder { walk(f.children ?? [], path: path + [f.item.name]) }
        }
        walk(CredentialNode.build(tree), path: [])
        return out
    }

    /// CRED-PICK: groups narrowed to credentials whose name, username or folder or username contains
    /// `query` (case- and accent-insensitive). `keep` (the current choice) always stays so the picker's
    /// selection stays valid. A blank query returns `groups` unchanged.
    static func filtered(_ groups: [CredentialPickerGroup], query: String, keep: String? = nil) -> [CredentialPickerGroup] {
        let q = query.trimmingCharacters(in: .whitespaces)
        guard !q.isEmpty else { return groups }
        func hit(_ s: String) -> Bool { s.range(of: q, options: [.caseInsensitive, .diacriticInsensitive]) != nil }
        return groups.compactMap { g in
            let items = g.items.filter { hit($0.name) || hit($0.username) || $0.id == keep }
            return items.isEmpty ? nil : CredentialPickerGroup(header: g.header, items: items)
        }
    }

    /// The first credential `filtered` shows that is not `keep`: what Return in the filter picks.
    static func firstMatch(_ groups: [CredentialPickerGroup], query: String, keep: String? = nil) -> String? {
        guard !query.trimmingCharacters(in: .whitespaces).isEmpty else { return nil }
        let items = filtered(groups, query: query, keep: keep).flatMap(\.items)
        return (items.first { $0.id != keep } ?? items.first)?.id
    }

    /// The first row's text: what the item gets from its parents, by name.
    static func inheritLabel(_ resolved: String?) -> String {
        resolved.map { "Inherit (\($0))" } ?? "Ask when connecting"
    }

    /// One string for driver logs: `Inherit (…)|a,b|Folder › Sub: c`.
    static func text(_ groups: [CredentialPickerGroup], inherit: String) -> String {
        ([inherit] + groups.map { g in
            let names = g.items.map(\.name).joined(separator: ",")
            return g.header.map { "\($0): \(names)" } ?? names
        }).joined(separator: "|")
    }
}

/// The picker's rows: "Inherit (resolved)" tagged nil, then credentials in folder sections.
struct CredentialPickerRows: View {
    let groups: [CredentialPickerGroup]
    let inherit: String
    var detail: (CredentialTreeItemView) -> String = { $0.name }

    var body: some View {
        Text(inherit).tag(String?.none)
        ForEach(groups) { g in
            if let header = g.header {
                Section(header) { rows(g) }
            } else {
                rows(g)
            }
        }
    }

    private func rows(_ g: CredentialPickerGroup) -> some View {
        ForEach(g.items, id: \.id) { Text(detail($0)).tag(Optional($0.id)) }
    }
}
