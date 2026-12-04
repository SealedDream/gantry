import SwiftUI
import BastionCore

/// Connection types that have Default Settings, in menu order (types that can be created).
let defaultSettingTypes: [(protocolName: String, label: String)] = [
    ("ssh", "SSH Terminal"), ("rdp", "Remote Desktop"), ("vnc", "VNC"), ("web", "Web Page"),
]

/// The library filter text. An object, not a String binding from the window: only the field, the tree and the
/// no-match overlay read `text`, so a keystroke no longer re-runs the sidebar's body, its sections and insets
/// (V13-SPEED-FIX-MAC: that re-measure was 12 to 29 ms of every filter keystroke on a 5,000-connection library).
@MainActor @Observable
final class LibrarySearch {
    var text = ""
}

/// Left region: the filter field and the navigation tree (Favorites, then the library).
struct LibrarySidebar: View {
    @Environment(LibraryModel.self) private var model
    @Environment(SessionsModel.self) private var sessions
    @Environment(\.chromeTones) private var tones
    @Environment(AppRouter.self) private var router
    @Environment(ShortcutsModel.self) private var shortcuts
    @Environment(SettingsModel.self) private var settings
    /// The selection object, not a binding: a binding was read while SwiftUI compared inputs, so
    /// every tree click re-ran the window's body and this one (MAC-SELECT-SPEED).
    let sel: LibrarySelection
    let search: LibrarySearch
    let commands: Commands
    /// ⌥⌘F focus for the Compact search field (Classic's system search takes `searchFocused`).
    var searchFocus: FocusState<Bool>.Binding? = nil
    /// V13-TREE-150: one geometry snapshot for the split (SidebarFit.split). Every value is independent of the caps it
    /// produces (the column, the strip above, the bar, each section's header and natural body), so the caps are a
    /// function of it, computed in the body, with no fixed-point loop and no stale height (coordinator review of #1715).
    struct Geometry: Equatable {
        var column: CGFloat = 0
        var top: CGFloat = 0
        var bar: CGFloat = 0
        var application = SidebarSectionSize()
        var credentials = SidebarSectionSize()
    }
    @State private var geometry = Geometry()
    @AppStorage(ApplicationSection.shownKey) private var applicationShown = true
    private var treeContent: LibraryTreeContent { LibraryTreeContent.shared }

    private let compact = true

    /// Royal TS keeps the panel's collapse button at its foot; the menu item and ⌃⌘S do the same.
    private var bottomBar: some View {
        VStack(spacing: 0) {
            Divider()
            HStack {
                TipsLine(panel: .library)
                Spacer(minLength: 0)
                Button("Hide Library", systemImage: "sidebar.left") { router.open("toggle-library") }
                    .labelStyle(.iconHitTarget)
                    .buttonStyle(.borderless)
                    .help(shortcuts.help("Hide the library", "toggle-library"))
            }
            .padding(.horizontal, DS.Space.s)
            .padding(.vertical, DS.Space.xxs)
        }
    }

    /// The sections' body caps (nil: uncapped). Free is the column minus the strip above and the bar, the height for the
    /// outline and the sections: the same definition as Native Windows (MainWindow.FitSidebarSections).
    private var bodyCaps: (application: CGFloat?, credentials: CGFloat?) {
        let g = geometry
        guard g.column > 0 else { return (nil, nil) }
        let all = [applicationShown ? g.application : nil, g.credentials]
        let shown = all.indices.filter { all[$0] != nil }
        let rowFallback = DS.Size.credentialsRow
        let split = SidebarFit.split(
            free: g.column - g.top - g.bar, rowHeight: treeContent.rowHeight, contentHeight: treeContent.contentHeight,
            tokenFloor: DS.Size.libraryTreeMin,
            natural: shown.map { all[$0]!.header + all[$0]!.body },
            minimum: shown.map { all[$0]!.header + min(all[$0]!.body, all[$0]!.row > 0 ? all[$0]!.row : rowFallback) },
            minRows: DS.Size.libraryTreeMinRows, share: DS.Size.libraryTreeMinShare)
        var caps: [CGFloat?] = [nil, nil]
        for (k, i) in shown.enumerated() { caps[i] = split.caps[k].map { max(0, $0 - all[i]!.header) } }
        return (caps[0], caps[1])
    }

    private func setGeometry(_ change: (inout Geometry) -> Void) {
        var next = geometry
        change(&next)
        guard next != geometry else { return }
        geometry = next
        // The same free height as `bodyCaps`: the tree content past what the split can use is not published.
        treeContent.free = next.column > 0 ? max(0, next.column - next.top - next.bar) : nil
    }

    var body: some View {
        let _ = RenderCount.hit("LibrarySidebar")
        SidebarOutline(sel: sel, search: search, commands: commands)
            .safeAreaInset(edge: .top, spacing: 0) {
                VStack(spacing: 0) {
                    if compact { LibrarySearchField(search: search, commands: commands, focus: searchFocus) }
                    DocumentStrip()
                }
                .background(SizeReporter { s in setGeometry { $0.top = s.height } })
            }
            .background(SizeReporter { sessions.sidebarResized($0.width) })
            #if BASTION_TEST_HOOKS
            .onReceive(NotificationCenter.default.publisher(for: .driverLibrarySearch)) { search.text = $0.object as? String ?? "" }
            #endif
            // The content area starts at the sidebar's trailing edge: the connect panel centres there (PanelLayout).
            .onGeometryChange(for: CGFloat.self) { $0.frame(in: .global).maxX } action: { PanelLayout.shared.contentLeading = $0 }
            .onDisappear { PanelLayout.shared.contentLeading = 0 }
            .modifier(CompactSidebarHeader(compact: compact))
            .overlay { FilterEmptyOverlay(search: search) }
            .safeAreaInset(edge: .bottom, spacing: 0) {
                let caps = bodyCaps
                VStack(spacing: 0) {
                    ApplicationSection(commands: commands, sel: sel, bodyCap: caps.application) { s in setGeometry { $0.application = s } }
                    CredentialsSection(bodyCap: caps.credentials) { s in setGeometry { $0.credentials = s } }
                    bottomBar.background(SizeReporter { s in setGeometry { $0.bar = s.height } })
                }
            }
            // The whole column (both insets and the outline): reported after the bottom inset is applied.
            .background(SizeReporter { s in setGeometry { $0.column = s.height } })
            .modifier(ChromeSurface(tone: \.sidebar))
            .background { if TestHooks.isScripted { DriverFrame(name: "library-sidebar") } }
            // A plugin tree's menu choice may ask to open a connection: the core's sheet, as in the tab.
            .sheet(item: Binding(get: { commands.pluginSidebar.openRequestOwner?.openRequest },
                                 set: { if $0 == nil, let r = commands.pluginSidebar.openRequestOwner?.openRequest {
                                     commands.pluginSidebar.answerOpen(accept: false, route: r.route, saveAsEntry: false) } })) { r in
                PluginOpenSheet(request: r) { accept, route, save in commands.pluginSidebar.answerOpen(accept: accept, route: route, saveAsEntry: save) }
            }
            .sheet(item: Binding(get: { commands.pluginSidebar.libraryRequestOwner?.libraryRequest },
                                 set: { if $0 == nil, commands.pluginSidebar.libraryRequestOwner?.libraryRequest != nil {
                                     commands.pluginSidebar.answerLibrary(saved: nil, credentialLinked: false) } })) { r in
                PluginSaveConnectionsSheet(request: r) { saved, cred in commands.pluginSidebar.answerLibrary(saved: saved, credentialLinked: cred) }
            }
    }
}

/// The tree with its open-session rows. It reads the tabs in its own body, so a tab opening or
/// closing re-runs only this view, not the sidebar's chrome and its toolbar item.
private struct SidebarOutline: View {
    @Environment(LibraryModel.self) private var model
    @Environment(SessionsModel.self) private var sessions
    @Environment(\.density) private var density
    @Environment(AppearanceSettings.self) private var appearance
    @Environment(\.chromeTones) private var tones
    let sel: LibrarySelection
    let search: LibrarySearch
    let commands: Commands

    var body: some View {
        let _ = RenderCount.hit("SidebarOutline")
        let filter = search.text
        let metrics = themeMetrics(density: density.rawValue)
        LibraryOutline(tree: model.tree, treeVersion: model.treeVersion, tasks: model.tasks, filter: filter, sessions: sessions.snapshot,
                       sessionRows: sessions.sessionRows { model.connection(id: $0) != nil }, dynamic: commands.dynamic.rows,
                       plugin: PluginSidebarRows(byEntry: commands.pluginSidebar.rows.byEntry,
                                                 types: Set(PluginEntries.types.filter(\.sidebarTree).map(\.id))),
                       expansionVersion: commands.tree.version, rowHeight: (CGFloat(metrics.treeRow) * DS.Font.zoom).rounded(), iconSize: (CGFloat(metrics.treeIcon) - 2) * DS.Font.zoom,
                       indent: metrics.treeIndent, accent: tones.map { $0.accentUsable ? NSColor(appearance.accent.color) : $0.nsText } ?? NSColor(appearance.accent.color), sel: sel, commands: commands)
    }
}

/// Whether a filter matches nothing in the tree or the open sessions.
@MainActor private func filterMatchesNothing(_ search: String, model: LibraryModel, sessions: SessionsModel) -> Bool {
    guard !search.isEmpty, let tree = model.tree else { return false }
    let rows = sessions.sessionRows { model.connection(id: $0) != nil }
    return !OutlineNode.anyMatch(in: tree, filter: search)
        && !rows.byConnection.values.joined().contains { $0.matches(search) }
        && !rows.other.contains { $0.matches(search) }
}

/// Compact header: search sits at the top of the sidebar. Return on a search that matches
/// nothing in the tree connects to it, as typed, through Quick Connect (the header has no
/// Connect or Quick Connect button).
private struct LibrarySearchField: View {
    @Environment(LibraryModel.self) private var model
    @Environment(SessionsModel.self) private var sessions
    @Environment(\.chromeTones) private var tones
    @Environment(AppRouter.self) private var router
    @Bindable var search: LibrarySearch
    let commands: Commands
    let focus: FocusState<Bool>.Binding?

    var body: some View {
        TextField("Search or connect", text: $search.text, prompt: Text("Search or connect"))
            .textFieldStyle(.roundedBorder)
            .onSubmit {
                guard filterMatchesNothing(search.text, model: model, sessions: sessions) else { return }
                commands.quickConnectPrefill = search.text.trimmingCharacters(in: .whitespaces)
                router.open("quick-connect")
            }
            .onExitCommand { search.text = "" }
            .help("Name, address, user or tag. tag:name keeps only connections with that tag.")
            .accessibilityIdentifier("library-search")
            .modifier(OptionalFocus(focus: focus))
            .padding(.horizontal, 8)
            .padding(.top, 6)
            // Tones off: no surface of its own. The column's surface shows through, as under the tree
            // (a second `.sidebar` material drew #E5E5E7 over the #F1F1F1 column, nm-colour-match).
            .background { if let tones { tones.sidebar } }
    }
}

/// "No results" over the tree while the filter matches nothing.
private struct FilterEmptyOverlay: View {
    @Environment(LibraryModel.self) private var model
    @Environment(SessionsModel.self) private var sessions
    let search: LibrarySearch

    var body: some View {
        if filterMatchesNothing(search.text, model: model, sessions: sessions) { ContentUnavailableView.search(text: search.text) }
    }
}

private struct OptionalFocus: ViewModifier {
    let focus: FocusState<Bool>.Binding?
    func body(content: Content) -> some View {
        if let focus { content.focused(focus) } else { content }
    }
}
