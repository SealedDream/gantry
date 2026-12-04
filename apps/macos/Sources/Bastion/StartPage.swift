import SwiftUI
import BastionCore

/// One row of the core's recent-sessions list (`Library.recentSessionsJson`, spec §2).
struct RecentSession: Decodable, Identifiable, Equatable {
    let connection: String
    let name: String
    let host: String
    let port: UInt16?
    let user: String?
    let `protocol`: String
    let lastConnectedAt: Int64?
    let lastError: String?
    /// A plugin entry's library type name (`<plugin id>/<type id>`); nil for built-in types.
    let pluginType: String?
    /// The plugin type's name from the core, when the plugin is installed.
    let pluginName: String?
    var id: String { connection }

    /// The type name a plugin row shows: the core's, else the app's own list, else the type id.
    @MainActor var pluginTypeName: String? {
        guard let pluginType else { return nil }
        return pluginName ?? PluginEntries.types.first(where: { $0.id == pluginType })?.name
            ?? pluginType.split(separator: "/").last.map(String.init)
    }

    var address: String { sessionAddress(user: user, host: host, port: port) }

    static func decode(_ json: String) throws -> [RecentSession] {
        try JSONDecoder().decode([RecentSession].self, from: Data(json.utf8))
    }
}

/// Start page shown when no tab is open (spec §2): the usual empty state on top, Recent sessions
/// below. Double-click or Enter opens one; right-click offers Remove from Recents.
struct StartPage: View {
    static let recentLimit: UInt32 = 20
    @Environment(SessionsModel.self) private var sessions
    @Environment(Commands.self) private var commands
    @Environment(AppRouter.self) private var router
    @State private var recents: [RecentSession] = []
    @State private var loadError: String?

    var body: some View {
        VStack(spacing: 0) {
            EmptyState(symbol: "terminal", title: "No active sessions", message: "Open a saved connection or use Quick Connect.") {
                HStack(spacing: DS.Space.xs) {
                    StartQuickConnectButton()
                    Button("New Local Shell") { sessions.openLocal() }
                }
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity)
            Divider()
            recentList.frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
        }
        .task(id: sessions.historyRevision) { reload() }
        // Only when set: an equal write still invalidates every view that reads it (the inspector's
        // demand), and the page disappears on every first tab.
        .onDisappear { if sessions.startPick != nil { sessions.startPick = nil } }
        .onChange(of: commands.model.library != nil) { reload() }
        // The UI driver's `recent open|remove <name>` acts on a row by name.
        .onReceive(NotificationCenter.default.publisher(for: DriverEvents.recentAction)) { note in
            guard let parts = note.object as? [String], parts.count == 2,
                  let r = recents.first(where: { $0.name == parts[1] }) else { return }
            switch parts[0] {
            case "open": open(r.id)
            case "pick": sessions.startPick = r.id
            default: remove(r.id)
            }
        }
    }

    private var recentList: some View {
        VStack(alignment: .leading, spacing: DS.Space.xs) {
            Text("Recent Sessions").font(DS.Font.bodyStrong).padding(.horizontal, DS.Space.m).padding(.top, DS.Space.s)
            if let loadError {
                Text(loadError).foregroundStyle(.secondary).padding(.horizontal, DS.Space.m)
                Spacer()
            } else if recents.isEmpty {
                Text("Sessions you open appear here.").foregroundStyle(.secondary).padding(.horizontal, DS.Space.m)
                Spacer()
            } else {
                // Single-click picks a row and the inspector shows for it; the empty state above
                // re-centres in the narrower area (owner feedback 8).
                List(recents, selection: Binding(get: { sessions.startPick }, set: { sessions.startPick = $0 })) { r in
                    RecentRow(recent: r).tag(r.id)
                }
                .accessibilityIdentifier("recent-sessions")
                .contextMenu(forSelectionType: String.self) { ids in
                    Button("Remove from Recents") { ids.forEach(remove) }
                } primaryAction: { ids in
                    // Double-click and Enter.
                    ids.forEach(open)
                }
            }
        }
    }

    private func reload() {
        guard let lib = commands.model.library else { return }
        do {
            recents = try RecentSession.decode(lib.recentSessionsWithPluginsJson(dataDir: LibraryModel.stateDir, pluginDataDir: LibraryModel.dataDir.path, limit: Self.recentLimit))
            loadError = nil
        } catch {
            loadError = "Recent sessions could not be read: \(error.userMessage)"
        }
        DriverEvents.recentNames = recents.map(\.name)
        DriverEvents.recentIcons = Dictionary(recents.map { ($0.name, $0.protocol) }, uniquingKeysWith: { a, _ in a })
    }

    private func open(_ id: String) {
        guard let c = commands.model.connection(id: id) else { return }
        commands.requestConnect(c, Commands.mode(for: c))
    }

    private func remove(_ id: String) {
        do {
            try forgetConnectionHistory(dataDir: LibraryModel.stateDir, connectionId: id)
            sessions.historyRevision += 1
        } catch {
            loadError = "Could not remove it from Recents: \(error.userMessage)"
        }
    }
}

private struct RecentRow: View {
    let recent: RecentSession

    private var when: String {
        guard let at = recent.lastConnectedAt else { return "Never" }
        return Date(timeIntervalSince1970: TimeInterval(at)).formatted(.relative(presentation: .named))
    }

    private var detail: String {
        guard let type = recent.pluginTypeName else { return recent.address }
        return "\(recent.address) · \(type)"
    }

    var body: some View {
        HStack(spacing: DS.Space.xs) {
            // The tree's icon for the row's type (OutlineCell draws `Icons.image(protocol)`): the art tile for
            // built-in and plugin types alike, never the dashed-square fallback (B5, V13-PLUGIN-RECENTS).
            ObjectIcon(id: recent.protocol).frame(width: 18)
            VStack(alignment: .leading, spacing: 0) {
                Text(recent.name)
                Text(detail).font(DS.Font.caption.monospaced()).foregroundStyle(.secondary)
            }
            Spacer()
            if let err = recent.lastError {
                Image(systemName: "exclamationmark.triangle").foregroundStyle(.orange).help(err)
            }
            Text(when).font(DS.Font.caption).foregroundStyle(.secondary)
        }
        .accessibilityElement(children: .combine)
    }
}

/// The start page's Quick Connect. Its own view, so a panel opening re-renders this button only.
private struct StartQuickConnectButton: View {
    @Environment(AppRouter.self) private var router

    var body: some View {
        Button("Quick Connect…") { router.open("quick-connect") }
            .defaultActionUnlessCovered()
            .dsPrimaryButton()
    }
}
