import AppKit
import SwiftUI

/// Design audit U92: a plugin row menu (WIT `menu-item`: id and title, no icon) gets the app's icons by item id,
/// and a separator where the kind of action changes (connect, save, power, snapshot), as the library's own menus.
/// Windows: PluginMenuIcons.cs (same table).
enum PluginMenuIcons {
    static let icons: [String: String] = [
        "open": "connect", "connect-ssh": "ssh", "connect-rdp": "rdp", "connect-vnc": "vnc",
        "save-connection": "folder-add",
        "start": "power-start", "shutdown": "power-shutdown", "reboot": "power-reboot", "stop": "power-stop",
        "reset": "power-reset", "suspend": "power-suspend", "resume": "power-resume",
        "snapshot-take": "snapshot", "snapshot-revert": "reconnect", "snapshot-delete": "trash",
    ]

    /// The app icon id for a plugin menu item, or nil to show none.
    static func icon(_ id: String) -> String? { icons[id] ?? (id.hasPrefix("power-") ? id : nil) }

    /// The SF Symbol for a plugin menu item.
    static func symbol(_ id: String) -> String? { icon(id).map { Icons.actionSymbols[$0] ?? Icons.symbol($0) } }

    /// The group a menu item belongs to; a separator goes between groups.
    static func group(_ id: String) -> String {
        if id == "open" || id.hasPrefix("connect-") { return "connect" }
        if id.hasPrefix("save-") { return "save" }
        if id.hasPrefix("snapshot-") { return "snapshot" }
        if icon(id)?.hasPrefix("power-") == true { return "power" }
        return "other"
    }

    /// True when a separator goes before item `i` of these ids.
    static func separatorBefore(_ i: Int, in ids: [String]) -> Bool { i > 0 && group(ids[i]) != group(ids[i - 1]) }
}
