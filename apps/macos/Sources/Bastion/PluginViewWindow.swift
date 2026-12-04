import AppKit
import SwiftUI
import BastionCore

/// A plugin's view in a normal tab (PLUG-06c: no separate window, the database plugin sits beside
/// terminals). The helper starts when the tab opens and stops when it closes
/// (`TerminalTab.closeAll` → `PluginViewModel.close`). Nothing starts at app launch.
@MainActor
enum PluginViewWindow {
    /// Set at app start; the tabs live in its strip.
    static weak var sessions: SessionsModel?
    private static var models: [String: PluginViewModel] = [:]

    /// The open view model of a plugin (the UI driver reads it; nothing else needs it).
    static func model(for id: String) -> PluginViewModel? { models[id] }
    /// `id` is a plugin id, or `entry:<connection id>` for a view opened on an entry.
    static func tab(for id: String) -> TerminalTab? {
        sessions?.tabs.first { if case .plugin(let m) = $0.content { m.key == id } else { false } }
    }

    /// Opens a connection the user confirmed in a plugin's open sheet (set by the app):
    /// the go-ahead, the plugin entry's id and its library.
    static var openConnection: ((PluginViewModel.OpenGo, String, Library) -> Void)?
    /// Plugin API 1.5: runs an `exec-go` command on the entry (entry id, library, command,
    /// timeout ms, cancel) and calls back with the result. Set by the app.
    static var runExec: ((String, Library, String, UInt64, PluginExecCancel, @escaping (PluginExecResult) -> Void) -> Void)?
    /// Plugin API 1.5: opens an `exec-terminal` tab (entry id, library, command, label); false
    /// when it could not. Set by the app.
    /// Opens the terminal tab and calls back with true only once the tab exists; any failure says why in the view.
    static var openExecTerminal: ((String, Library, String, String, @escaping (Bool) -> Void) -> Void)?
    /// Asks for the gateway sign-in of a plugin entry (set by the app).
    static var askGateway: ((PluginGatewayRequest) -> Void)?
    /// Shows a problem in the main window (set by the app).
    static var onProblem: ((String) -> Void)?
    /// The banner's Trust certificate…: pins the entry's certificate after the user compared it,
    /// then opens the entry again so the view connects under the new pin (set by the app).
    static var trustCertificate: ((PluginViewModel) -> Void)?
    /// The banner's Unlock…: opens the saved logins, then opens the entry again so the view gets its login (set by the app).
    static var unlockLogins: ((PluginViewModel) -> Void)?
    /// Starts a saved tunnel through its sign-in and calls back once it runs (set by the app).
    static var startTunnel: ((TunnelDefView, @escaping @MainActor () -> Void) -> Void)?

    /// Opens (or selects) the tab of entry `c`, whose type `type` an installed plugin offers.
    /// The saved logins open first when that needs no prompt or the entry names a login.
    static func show(entry c: ConnectionView, type: PluginTypeView, library: Library, credentials: CredentialsModel?,
                     via chosen: PluginRoute? = nil, route: GatewayRoute? = nil) {
        guard let sessions else { return }
        let key = "entry:\(c.id)"
        if let t = tab(for: key) { sessions.selected = t.id; return }
        let via: PluginRoute
        switch chosen.map(PluginEntryRoute.Plan.route) ?? PluginEntryRoute.plan(for: c, port: c.port ?? type.defaultPort ?? 0, library: library, running: sessions.runningTunnels) {
        case .route(let r): via = r
        case .gateway: askGateway?(PluginGatewayRequest(entry: c, type: type)); return
        case .start(let t):
            // The saved tunnel signs in as usual; the entry opens once it runs.
            startTunnel?(t) { show(entry: c, type: type, library: library, credentials: credentials) }
            return
        }
        let model = PluginViewModel(pluginId: type.pluginId, entryId: c.id)
        model.gatewayRoute = route
        models[key] = model
        sessions.add(TerminalTab(name: c.name, content: .plugin(model)))
        Task {
            if let credentials, credentials.vault == nil, LoginResolver.hasAssignment(c) || credentials.opensWithoutPrompt {
                await credentials.openInBackground(sessions: sessions)
            }
            // Locked logins: the view opens without one, and the plugin shows the server's refusal.
            await model.open(entry: c.id, library: library, vault: credentials?.vault, allowUnverified: type.tier == "Unverified", via: via)
            // V13-PLUGIN-RECENTS: the open goes into connection history, so the entry shows in Recent sessions.
            if model.isOpen {
                sessions.recordOutcome(c.id, user: nil, failure: nil)
                // V13-PLUGIN-ACTIVITY: the view is a session in the Activity log until its tab closes.
                if let t = tab(for: key), t.activity == nil {
                    t.beginActivity(sessions.activityStart?(c.id))
                    if let a = t.activity { _ = await a.begun.value; sessions.historyRevision += 1 }
                }
            } else if model.ended != nil {
                // A fixed text: a plugin's or server's refusal is untrusted and could carry a secret (review LOW).
                sessions.recordOutcome(c.id, user: nil, failure: PluginOpenFailure.historyText)
                // One record that never connected, with the fixed reason only (no plugin text).
                if let start = sessions.activityStart?(c.id) {
                    _ = await SessionActivity.recordFailed(start, reason: "failed").value
                    sessions.historyRevision += 1
                }
            }
        }
    }

    static func show(pluginId: String, unverified: Bool) {
        guard let sessions else { return }
        if let t = tab(for: pluginId) { sessions.selected = t.id; return }
        let model = PluginViewModel(pluginId: pluginId)
        models[pluginId] = model
        sessions.add(TerminalTab(name: pluginId, content: .plugin(model)))
        Task { await model.open(viewName: "settings", allowUnverified: unverified) }
    }

    /// Closes the plugin's tab (the helper stops with it).
    static func close(pluginId: String) {
        if let t = tab(for: pluginId) { sessions?.close(t) }
        models[pluginId] = nil
    }

    /// Closes the entry's tab and opens it again (a new view reads the entry's TLS rule afresh).
    static func reopen(entryId: String, open: () -> Void) {
        let key = "entry:\(entryId)"
        if let t = tab(for: key) { sessions?.close(t) }
        models[key] = nil
        open()
    }

    /// Called by the tab when it closes from the strip.
    static func closed(_ model: PluginViewModel) {
        model.close()
        if models[model.key] === model { models[model.key] = nil }
    }
}


struct PluginTabView: View {
    @ObservedObject var model: PluginViewModel

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            // U77: one place per error. A refusal the view's own banner already shows is not repeated above it.
            if let m = model.message, !model.showsBanner(m) {
                let shown = PluginsText.refusal(m)
                HStack { Text(shown).lineLimit(1).help(shown); Spacer(); Button("Dismiss") { model.message = nil }.controlSize(.small) }
                    .padding(8).background(Color.orange.opacity(0.15))
            }
            if let e = model.ended {
                Text(e).foregroundStyle(.secondary).padding(8).accessibilityIdentifier("plugin-ended")
            }
            if model.nodes.isEmpty && model.ended == nil {
                ProgressView().frame(maxWidth: .infinity, maxHeight: .infinity).accessibilityIdentifier("plugin-loading")
            } else {
                PluginNodes(model: model, list: model.nodes, parent: nil)
                    .padding(12).frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
            }
        }
        .frame(minWidth: 420, minHeight: 280)
        .sheet(item: Binding(get: { model.dialogs.last }, set: { if $0 == nil { model.dismissTopDialog() } })) { d in
            PluginDialogSheet(model: model, dialog: d)
        }
        .sheet(item: Binding(get: { model.openRequest }, set: { if $0 == nil, let r = model.openRequest { model.answerOpen(r, accept: false, route: r.route, saveAsEntry: false) } })) { r in
            PluginOpenSheet(request: r) { accept, route, save in model.answerOpen(r, accept: accept, route: route, saveAsEntry: save) }
        }
        .sheet(item: Binding(get: { model.libraryRequest }, set: { if $0 == nil, let r = model.libraryRequest { model.answerLibrary(r, saved: nil, credentialLinked: false) } })) { r in
            PluginSaveConnectionsSheet(request: r) { saved, cred in model.answerLibrary(r, saved: saved, credentialLinked: cred) }
        }
        .background(PluginConfirmHost(model: model))
    }
}

/// A plugin dialog. One holding a read-only code editor (Docker's Logs) is a document viewer: a large sheet, about
/// 85 % of the window and resizable, with a label before the editor shown as the header's subtitle ("Last 500 lines")
/// and a Close button (docker logs). Others size to their content.
struct PluginDialogSheet: View {
    @ObservedObject var model: PluginViewModel
    let dialog: PluginViewModel.Dialog

    /// Share of the window a document sheet takes, and its smallest size.
    static let share: CGFloat = 0.85, minWidth: CGFloat = 560, minHeight: CGFloat = 380

    var body: some View {
        // The dialog's nodes sit under its root stack.
        let roots = model.kids(of: nil, in: dialog.nodes)
        let top = roots.count == 1 && roots[0].kind == "stack" ? model.kids(of: roots[0].id, in: dialog.nodes) : roots
        let editor = top.first { $0.kind == "code-editor" && (($0.value as? [String: Any])?["read-only"] as? Bool ?? false) }
        if let editor {
            let subtitle = top.count == 2 && top[0].kind == "label" ? top[0].value as? String : nil
            // The window the sheet sits on: the key one, else (a background launch) the app's visible main window.
            let window = (NSApp.keyWindow ?? NSApp.mainWindow ?? NSApp.windows.first { $0.isVisible && $0.sheetParent == nil })?.frame.size
                ?? NSSize(width: Self.minWidth / Self.share, height: Self.minHeight / Self.share)
            VStack(alignment: .leading, spacing: 12) {
                VStack(alignment: .leading, spacing: 2) {
                    Text(dialog.title).font(DS.Font.headline)
                    if let subtitle {
                        Text(subtitle).font(DS.Font.caption).foregroundStyle(.secondary).accessibilityIdentifier("plugin-dialog-subtitle")
                    }
                }
                PluginNodeView(model: model, list: dialog.nodes, node: editor)
                    .frame(maxWidth: .infinity, maxHeight: .infinity)
                HStack {
                    Spacer()
                    Button("Close") { model.dismissTopDialog() }.keyboardShortcut(.cancelAction)
                }
            }
            .padding(16)
            // A sheet opens at its minimum size (it ignores the ideal one), so the minimum is the share of the window; it
            // can be dragged larger.
            .frame(minWidth: max(Self.minWidth, window.width * Self.share), maxWidth: .infinity,
                   minHeight: max(Self.minHeight, window.height * Self.share), maxHeight: .infinity)
        } else {
            VStack(alignment: .leading, spacing: 12) {
                Text(dialog.title).font(DS.Font.headline)
                PluginNodes(model: model, list: dialog.nodes, parent: nil)
            }
            .padding(16).frame(minWidth: 360)
        }
    }
}

/// The children of `parent` in `list`, in order.
struct PluginNodes: View {
    @ObservedObject var model: PluginViewModel
    let list: [PluginViewModel.Node]
    let parent: Int?

    var body: some View {
        ForEach(model.kids(of: parent, in: list)) { n in PluginNodeView(model: model, list: list, node: n) }
    }
}

/// Plugin tabs. A tab whose first child is a toolbar of icon actions only (PostgreSQL's Copy and Export, with its
/// result picker hidden) shows those icons at the right of the tab strip, not as a row of their own above the
/// content (#1578).
struct PluginTabs: View {
    @ObservedObject var model: PluginViewModel
    let list: [PluginViewModel.Node]
    let id: Int

    var body: some View {
        let tabs = model.kids(of: id, in: list)
        // The shown tab lives in the model, so the UI driver can pick one (`plugin-tab-select`).
        let current = tabs.first(where: { $0.id == model.shownTab[id] })?.id ?? tabs.first?.id
        let tab = tabs.first { $0.id == current }
        let bar = tab.flatMap(iconBar(of:))
        // A segmented control at the left of the pane's own toolbar row, the tab's icon actions at its right, as the
        // Windows tab strip (audit U102): the TabView's strip floated centred across the pane's top edge.
        VStack(alignment: .leading, spacing: 6) {
            // In a narrow pane (900 pt window) the segments become a pop-up menu, so the row never widens the pane.
            ViewThatFits(in: .horizontal) {
                tabRow(tabs, current, bar, segmented: true)
                tabRow(tabs, current, bar, segmented: false)
            }
            if let tab {
                VStack(alignment: .leading, spacing: 4) {
                    ForEach(model.kids(of: tab.id, in: list).filter { $0.id != bar?.id }) { n in PluginNodeView(model: model, list: list, node: n) }
                }
                .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
                .id(tab.id)
            }
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
    }

    @ViewBuilder private func tabRow(_ tabs: [PluginViewModel.Node], _ current: Int?, _ bar: PluginViewModel.Node?, segmented: Bool) -> some View {
        let picker = Picker("", selection: Binding(get: { current ?? -1 }, set: { model.shownTab[id] = $0 })) {
            ForEach(tabs) { t in Text(t.value as? String ?? "").tag(t.id) }
        }
        .labelsHidden()
        .fixedSize()
        .accessibilityIdentifier("plugin-tabs-\(id)")
        HStack(spacing: 8) {
            if segmented { picker.pickerStyle(.segmented) } else { picker.pickerStyle(.menu) }
            Spacer(minLength: 8)
            if let bar { PluginToolbar(model: model, list: list, id: bar.id).fixedSize() }
        }
        .frame(minHeight: PluginToolbar.rowHeight)
    }

    /// The tab's first child when it is a toolbar holding only icon actions and pickers with one choice or none.
    private func iconBar(of tab: PluginViewModel.Node) -> PluginViewModel.Node? {
        guard let first = model.kids(of: tab.id, in: list).first, first.kind == "toolbar" else { return nil }
        let kids = model.kids(of: first.id, in: list)
        let iconOnly = !kids.isEmpty && kids.allSatisfy { k in
            (PluginToolbar.icon(k).map { PluginToolbar.asideIcons[$0] != nil } ?? false) || (k.kind == "choice" && PluginToolbar.options(k) <= 1)
        }
        return iconOnly ? first : nil
    }
}

struct PluginNodeView: View {
    @ObservedObject var model: PluginViewModel
    let list: [PluginViewModel.Node]
    let node: PluginViewModel.Node

    private var rec: [String: Any] { node.value as? [String: Any] ?? [:] }
    private var kids: some View { PluginNodes(model: model, list: list, parent: node.id) }
    /// The children of a split, each one a pane that fills its share.
    private var panes: some View {
        ForEach(model.kids(of: node.id, in: list)) { n in
            PluginNodeView(model: model, list: list, node: n)
                .frame(minWidth: Self.minPane, maxWidth: .infinity, minHeight: Self.minPane, maxHeight: .infinity, alignment: .topLeading)
        }
    }
    /// Smallest split pane: room for a toolbar row or a few tree lines.
    static let minPane: CGFloat = 120

    var body: some View {
        switch node.kind {
        case "stack":
            if (node.value as? String) == "horizontal" { HStack(alignment: .top, spacing: 8) { kids } } else { VStack(alignment: .leading, spacing: 8) { kids } }
        case "split":
            // Each pane fills its share: without it a pane takes its content's ideal size and the
            // panes overlap or leave the tab half empty (PLUG-08 Mac layout-fit).
            Group {
                let kids = model.kids(of: node.id, in: list)
                if (node.value as? String) == "vertical" { VSplitView { panes } }
                else if kids.count == 2, kids[0].kind == "tree" { PluginNavigatorSplit(model: model, list: list, id: node.id, navigator: kids[0], main: kids[1]) }
                else { HSplitView { panes } }
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity)
        case "tabs":
            PluginTabs(model: model, list: list, id: node.id)
        case "tab":
            VStack(alignment: .leading, spacing: 8) { kids }
        case "toolbar":
            PluginToolbar(model: model, list: list, id: node.id)
        case "label":
            // A toolbar's leading label is its pane's header (a snapshot pane's "Snapshots of web"); other labels in a
            // toolbar are secondary notes (a summary after Refresh).
            let inBar = model.kind(of: node.parent, in: list) == "toolbar"
            let leads = inBar && model.kids(of: node.parent, in: list).first?.id == node.id
            Text(node.value as? String ?? "").textSelection(.enabled)
                .fontWeight(leads ? .semibold : nil)
                .foregroundStyle(inBar && !leads ? .secondary : .primary)
        case "banner":
            let text = rec["text"] as? String ?? ""
            PluginBanner(level: rec["level"] as? String ?? "info", text: text,
                         trust: model.entryId != nil && PluginBanner.isCertificateRefusal(text) ? { PluginViewWindow.trustCertificate?(model) } : nil,
                         unlock: model.entryId != nil && text.contains(PluginsText.noLoginRefusal) ? { PluginViewWindow.unlockLogins?(model) } : nil)
        case "progress":
            if let v = node.value as? Double { ProgressView(value: v) } else { ProgressView().controlSize(.small) }
        case "empty-state":
            VStack(spacing: 4) {
                Text(rec["title"] as? String ?? "").font(DS.Font.headline)
                Text(rec["text"] as? String ?? "").foregroundStyle(.secondary)
            }.frame(maxWidth: .infinity)
        case "button":
            let label = rec["label"] as? String ?? ""
            // Design audit U87: a button with an icon is a quiet icon button; the label is its tooltip and
            // accessibility label (the UI driver still finds it by label).
            if let icon = rec["icon"] as? String, !icon.isEmpty {
                let enabled = rec["enabled"] as? Bool ?? true
                // Quiet and monochrome: secondary when on, tertiary when off, so an off action reads as off. The
                // tooltip sits on a wrapper because macOS shows none on a disabled control.
                Button { model.input(node: node.id, ["kind": "pressed"]) } label: {
                    Image(systemName: Icons.actionSymbols[icon] ?? Icons.symbol(icon)).frame(width: 24, height: 24).contentShape(Rectangle())
                }
                .buttonStyle(.borderless)
                .foregroundStyle(enabled ? AnyShapeStyle(.secondary) : AnyShapeStyle(.tertiary))
                .disabled(!enabled)
                .accessibilityLabel(label)
                .padding(2).contentShape(Rectangle()).help(label)
            } else {
                Button(label) { model.input(node: node.id, ["kind": "pressed"]) }
                    .disabled(!(rec["enabled"] as? Bool ?? true))
            }
        case "text-field":
            PluginTextField(model: model, node: node.id, label: rec["label"] as? String ?? "", initial: rec["value"] as? String ?? "",
                            placeholder: rec["placeholder"] as? String ?? "", multiLine: rec["multi-line"] as? Bool ?? false)
        case "number-field":
            PluginNumberField(model: model, node: node.id, label: rec["label"] as? String ?? "", initial: rec["value"] as? Double ?? 0)
        case "choice":
            PluginChoice(model: model, node: node.id, label: rec["label"] as? String ?? "", options: rec["options"] as? [String] ?? [], initial: rec["selected"] as? Int)
        case "toggle":
            PluginToggle(model: model, node: node.id, label: rec["label"] as? String ?? "", initial: rec["value"] as? Bool ?? false)
        case "code-editor":
            PluginCodeEditor(model: model, node: node.id, language: rec["language"] as? String ?? "sql", initial: rec["text"] as? String ?? "", readOnly: rec["read-only"] as? Bool ?? false)
        case "table":
            PluginTable(model: model, node: node.id, columns: (rec["columns"] as? [[String: Any]]) ?? [])
        case "tree" where ((rec["columns"] as? [[String: Any]]) ?? []).count >= 2:
            PluginTreeTable(model: model, node: node.id, columns: (rec["columns"] as? [[String: Any]]) ?? [])
        case "tree":
            PluginTree(model: model, node: node.id, parent: nil, columns: ((rec["columns"] as? [[String: Any]]) ?? []).map { $0["title"] as? String ?? "" })
        case "stat":
            PluginStatTile(rec: rec)
        default:
            Text("Unsupported element: \(node.kind)").foregroundStyle(.secondary)
        }
    }
}

struct PluginBanner: View {
    let level: String, text: String
    /// Trust certificate…, when the banner is the core's certificate refusal on an entry.
    var trust: (() -> Void)?
    /// Unlock…, when the banner is the core's no-login refusal on an entry.
    var unlock: (() -> Void)?

    /// The core's refusal when the server's certificate fails the entry's TLS mode
    /// (`core/src/plugin/broker/stream.rs`).
    nonisolated static func isCertificateRefusal(_ text: String) -> Bool { text.contains("certificate did not pass the TLS mode") }

    var body: some View {
        let color: Color = level == "error" ? .red : level == "warning" ? .orange : .accentColor
        HStack(spacing: 8) {
            Text(PluginsText.refusal(text)).frame(maxWidth: .infinity, alignment: .leading)
            if let unlock {
                Button("Unlock…", action: unlock)
                    .help("Open saved logins, then load this connection again")
                    .accessibilityIdentifier("plugin-banner-unlock")
            }
            if let trust {
                Button("Trust Certificate…", action: trust)
                    .help("Read the server's certificate, compare its SHA-256 fingerprint, then pin it")
                    .accessibilityIdentifier("plugin-banner-trust")
                    .background(DriverFrame(name: "plugin-banner-trust"))
            }
        }
        .padding(8).background(color.opacity(0.12))
    }
}

struct PluginTextField: View {
    @ObservedObject var model: PluginViewModel
    let node: Int, label: String, initial: String, placeholder: String, multiLine: Bool
    @State private var text: String?
    var body: some View {
        let b = Binding(get: { text ?? initial }, set: { text = $0 })
        if !multiLine, label == "Filter" || label == "Search" {
            search(b)
        } else {
            TextField(label, text: b, prompt: Text(placeholder), axis: multiLine ? .vertical : .horizontal)
                .onSubmit { send(b.wrappedValue) }
        }
    }

    private func send(_ value: String) { model.input(node: node, ["kind": "text", "value": value]) }

    /// A toolbar's Filter or Search field, search-style: leading icon, placeholder, Enter applies, the clear button
    /// applies the empty text (owner, #1578).
    @ViewBuilder private func search(_ b: Binding<String>) -> some View {
        HStack(spacing: 4) {
            Image(systemName: "magnifyingglass").foregroundStyle(.secondary).accessibilityHidden(true)
            TextField(label, text: b, prompt: Text(placeholder))
                .textFieldStyle(.plain)
                .labelsHidden()
                .onSubmit { send(b.wrappedValue) }
            if !b.wrappedValue.isEmpty {
                Button { b.wrappedValue = ""; send("") } label: {
                    Image(systemName: "xmark.circle.fill").foregroundStyle(.secondary).frame(width: 24, height: 24).contentShape(Rectangle())
                }
                .buttonStyle(.plain)
                .help("Clear")
                .accessibilityLabel("Clear \(label)")
            }
        }
        .padding(.leading, 8).padding(.trailing, 2)
        .frame(minHeight: 28)
        .background(RoundedRectangle(cornerRadius: 6).fill(Color(nsColor: .textBackgroundColor)))
        .overlay(RoundedRectangle(cornerRadius: 6).strokeBorder(Color(nsColor: .separatorColor)))
        .frame(maxWidth: .infinity)
    }
}

/// A navigator tree beside the main pane: draggable divider (200 to 520 pt), the width and whether it is hidden
/// kept for the app's run, and a toggle that collapses it to a narrow strip (owner, #1578).
struct PluginNavigatorSplit: View {
    @ObservedObject var model: PluginViewModel
    let list: [PluginViewModel.Node]
    let id: Int
    let navigator: PluginViewModel.Node, main: PluginViewModel.Node
    static var widths: [Int: CGFloat] = [:]
    static var hidden: Set<Int> = []
    static let minWidth: CGFloat = 200, maxWidth: CGFloat = 520, defaultWidth: CGFloat = 300
    @State private var isHidden = false

    @State private var width: CGFloat?
    @State private var dragStart: CGFloat?

    var body: some View {
        // A plain HStack with a drag handle: HSplitView let the navigator grow past its maximum (Mac shot, #1578).
        let w = width ?? Self.widths[id] ?? Self.defaultWidth
        HStack(spacing: 0) {
            if isHidden {
                VStack { toggle; Spacer() }.frame(width: 40)
            } else {
                VStack(alignment: .leading, spacing: 0) {
                    HStack { Spacer(); toggle }
                    PluginNodeView(model: model, list: list, node: navigator)
                        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
                }
                .frame(width: w)
                .frame(maxHeight: .infinity)
            }
            Divider()
                .overlay(alignment: .center) {
                    if !isHidden {
                        Color.clear.frame(width: 8).contentShape(Rectangle())
                            .onHover { inside in if inside { NSCursor.resizeLeftRight.push() } else { NSCursor.pop() } }
                            .gesture(DragGesture(minimumDistance: 1).onChanged { g in
                                let start = dragStart ?? w
                                dragStart = start
                                width = min(Self.maxWidth, max(Self.minWidth, start + g.translation.width))
                            }.onEnded { _ in
                                dragStart = nil
                                if let width { Self.widths[id] = width }
                            })
                            .accessibilityLabel("Navigator width")
                            .accessibilityIdentifier("plugin-split-\(id)")
                    }
                }
            pane(main).padding(.leading, 8)
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .onAppear { isHidden = Self.hidden.contains(id) }
    }

    private func pane(_ n: PluginViewModel.Node) -> some View {
        PluginNodeView(model: model, list: list, node: n)
            .frame(minWidth: PluginNodeView.minPane, maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
    }

    private var toggle: some View {
        let name = isHidden ? "Show navigator" : "Hide navigator"
        return Button {
            isHidden.toggle()
            if isHidden { Self.hidden.insert(id) } else { Self.hidden.remove(id) }
        } label: {
            Image(systemName: "sidebar.left").frame(width: PluginToolbar.rowHeight, height: PluginToolbar.rowHeight).contentShape(Rectangle())
        }
        .buttonStyle(.borderless)
        .foregroundStyle(.secondary)
        .help(name)
        .accessibilityLabel(name)
        .accessibilityIdentifier("plugin-split-toggle-\(id)")
    }
}

struct PluginNumberField: View {
    @ObservedObject var model: PluginViewModel
    let node: Int, label: String, initial: Double
    @State private var value: Double?
    var body: some View {
        let b = Binding(get: { value ?? initial }, set: { value = $0 })
        TextField(label, value: b, format: .number).onSubmit { model.input(node: node, ["kind": "number", "value": b.wrappedValue]) }
    }
}

struct PluginChoice: View {
    @ObservedObject var model: PluginViewModel
    let node: Int, label: String, options: [String], initial: Int?
    @State private var picked: Int?
    var body: some View {
        Picker(label, selection: Binding(get: { picked ?? initial ?? -1 }, set: { i in
            picked = i
            model.input(node: node, ["kind": "choice", "value": i])
        })) {
            ForEach(Array(options.enumerated()), id: \.offset) { i, o in Text(o).tag(i) }
        }.fixedSize()
    }
}

struct PluginToggle: View {
    @ObservedObject var model: PluginViewModel
    let node: Int, label: String, initial: Bool
    @State private var on: Bool?
    var body: some View {
        Toggle(label, isOn: Binding(get: { on ?? initial }, set: { v in
            on = v
            model.input(node: node, ["kind": "toggled", "value": v])
        }))
    }
}

/// A plugin table: the AppKit grid (PluginGrid), its refusal line and More Rows.
struct PluginTable: View {
    static let spacing: CGFloat = 8
    @ObservedObject var model: PluginViewModel
    let node: Int
    let columns: [[String: Any]]

    var body: some View {
        let rows = model.rows[node] ?? []
        VStack(alignment: .leading, spacing: 4) {
            PluginGrid(node: node, columns: columns, rows: rows, selected: model.rowSelection[node] ?? [],
                       onSelect: { model.selectRows(node: node, $0) },
                       onSort: { column, ascending in model.input(node: node, ["kind": "sorted", "column": column, "ascending": ascending]) })
                .frame(minHeight: 80, maxHeight: .infinity)
            if rows.isEmpty, let why = model.rowRefusals[node] {
                Text(why).foregroundStyle(.secondary).accessibilityIdentifier("plugin-table-empty")
            }
            if let total = model.totals[node], rows.count < total {
                Button("More Rows") { model.askRows(node: node, offset: rows.count) }.controlSize(.small)
            }
        }
        .onAppear { if rows.isEmpty, model.rowRefusals[node] == nil, !model.rowsPending(node: node) { model.askRows(node: node, offset: 0) } }
        .onChange(of: rows.isEmpty) { _, empty in if empty { model.rowSelection[node] = nil } }
    }
}

struct PluginTree: View {
    @ObservedObject var model: PluginViewModel
    let node: Int, parent: String?
    var columns: [String] = []
    /// With columns it is a tree table: a header over the first level and each item's cells beside its label.
    private var isTable: Bool { columns.count > 1 }
    var body: some View {
        let items = model.children[PluginViewModel.childKey(node, parent)] ?? []
        VStack(alignment: .leading, spacing: 2) {
            if parent == nil, isTable {
                HStack(spacing: PluginTable.spacing) {
                    ForEach(Array(columns.enumerated()), id: \.offset) { _, c in
                        Text(c).bold().lineLimit(1).help(c).frame(maxWidth: .infinity, alignment: .leading)
                    }
                }
                .padding(.horizontal, 6).padding(.vertical, 4)
                Divider()
            }
            ForEach(Array(items.enumerated()), id: \.offset) { _, item in
                let key = item["key"] as? String ?? ""
                let menu = (item["menu"] as? [[String: Any]]) ?? []
                let label = item["label"] as? String ?? key
                let cells: [Any?] = ((item["cells"] as? [[String: Any]]) ?? []).map { PluginViewModel.cell($0) }
                let selected = model.treeSelection[node] == key
                // A click selects the item (the plugin shows its details, e.g. PostgreSQL's Object tab). The selected
                // item has the system's selection colour across the row, as a table row does.
                let row = HStack(spacing: PluginTable.spacing) {
                    Text(label).lineLimit(1).frame(maxWidth: isTable ? .infinity : nil, alignment: .leading)
                    if isTable {
                        ForEach(0..<(columns.count - 1), id: \.self) { i in
                            PluginCellView(value: i < cells.count ? cells[i] : nil).frame(maxWidth: .infinity, alignment: .leading)
                        }
                    }
                }
                    .padding(.horizontal, 6).padding(.vertical, isTable ? 4 : 0)
                    .foregroundStyle(selected ? Color.white : Color.primary)
                    .background(selected ? Color(nsColor: .selectedContentBackgroundColor) : Color.clear, in: RoundedRectangle(cornerRadius: 5))
                    .contentShape(Rectangle())
                    .onTapGesture { model.selectTreeItem(node: node, key: key) }
                    .accessibilityAddTraits(.isButton)
                    .accessibilityAction { model.selectTreeItem(node: node, key: key) }
                Group {
                    if item["has-children"] as? Bool ?? false {
                        DisclosureGroup { PluginTree(model: model, node: node, parent: key, columns: columns) } label: { row }
                    } else {
                        row
                    }
                }
                // The item's menu from the plugin: power, snapshot and connect actions. The plugin
                // confirms risky ones through the core's confirm prompt.
                .contextMenu {
                    // Icons and a divider between kinds of action (design audit U92).
                    let ids = menu.map { $0["id"] as? String ?? "" }
                    ForEach(Array(menu.enumerated()), id: \.offset) { i, m in
                        if PluginMenuIcons.separatorBefore(i, in: ids) { Divider() }
                        Button {
                            model.input(node: node, ["kind": "menu", "key": key, "item": ids[i]])
                        } label: {
                            if let s = PluginMenuIcons.symbol(ids[i]) { Label(m["title"] as? String ?? "", systemImage: s) } else { Text(m["title"] as? String ?? "") }
                        }
                    }
                }
            }
        }
        .padding(.leading, parent == nil ? 0 : 12)
        .onAppear { if items.isEmpty { model.askChildren(node: node, parent: parent) } }
    }
}

/// What connection history keeps when a plugin view did not open (V13-PLUGIN-RECENTS): never the refusal itself.
enum PluginOpenFailure {
    static let historyText = "Plugin not opened"
}
