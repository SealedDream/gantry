import SwiftUI

/// A plugin view's toolbar (owner pick "C", 2026-11-23): Refresh as a quiet icon button with the
/// time of the last update, the plugin's labels and other buttons in order, and one accent Connect
/// button on the right for the run of connection-type buttons (the first is the default action,
/// the others are in its menu).
struct PluginToolbar: View {
    /// A toolbar row's height. A tab row beside it is as tall, so the two centre on one line (OFF-CENTRE, plug08).
    static let rowHeight: CGFloat = 28
    @ObservedObject var model: PluginViewModel
    let list: [PluginViewModel.Node]
    let id: Int

    /// Icon names drawn as connection types; a toolbar's buttons with these become one Connect button.
    static let connectIcons: Set<String> = ["ssh", "rdp", "vnc", "telnet", "web"]
    static let disabledHint = "Select a row first"
    /// Icon names drawn as quiet icon buttons in one group at the right end: paging, a result's copy and export
    /// (audit U80, U82). The label is the tooltip and the accessible name.
    static let asideIcons: [String: String] = ["previous": "chevron.left", "next": "chevron.right", "copy": "doc.on.doc", "export": "square.and.arrow.up"]
    /// The two Explain kinds: one menu button, the first is its click (audit U81).
    static let explainIcons: Set<String> = ["explain", "explain-analyze"]
    /// Selection actions drawn as quiet icon buttons in place (Docker's containers, DOCKER-REDESIGN): the label is the
    /// tooltip and the accessible name. `stop` keeps its own case above.
    static let actionIcons: [String: String] = ["start": "play.fill", "restart": "arrow.counterclockwise", "logs": "doc.text",
                                                "shell": "terminal", "remove": "trash"]

    var body: some View {
        // At its natural width when it fits; narrower (900 pt, a split pane), the settings fold into one button with a
        // popover, so no button loses its label and nothing is pushed off the edge (audit U108).
        // Narrower still, labelled buttons after the first go into a ⋯ menu (a plugin without icons, as 1.1.0).
        ViewThatFits(in: .horizontal) {
            bar(compact: false, overflow: false)
            bar(compact: true, overflow: false)
            bar(compact: true, overflow: true)
        }
    }

    @ViewBuilder private func bar(compact: Bool, overflow: Bool) -> some View {
        let kids = model.kids(of: id, in: list)
        let connect = kids.filter { Self.icon($0).map(Self.connectIcons.contains) ?? false }
        let paging = kids.filter { Self.icon($0).map { Self.asideIcons[$0] != nil } ?? false }
        let explain = kids.filter { Self.icon($0).map(Self.explainIcons.contains) ?? false }
        // Settings sit in a compact group on the right (U81); a picker with one choice or none is left out (U82).
        let settings = kids.filter { $0.kind == "toggle" || $0.kind == "number-field" || ($0.kind == "choice" && Self.options($0) > 1) }
        let hidden = kids.filter { $0.kind == "choice" && Self.options($0) <= 1 }
        let aside = Set((connect + paging + settings + hidden + explain.dropFirst()).map(\.id))
        let labelled = kids.filter { $0.kind == "button" && Self.icon($0) == nil && !aside.contains($0.id) }
        let folded = overflow ? Array(labelled.dropFirst()) : []
        let gone = aside.union(folded.map(\.id))
        HStack(spacing: 8) {
            ForEach(kids.filter { !gone.contains($0.id) }) { n in
                switch Self.icon(n) {
                case "refresh": refresh(n)
                case "run": run(n)
                case "stop": iconButton(n, "stop.fill").foregroundStyle(.secondary)
                case "explain", "explain-analyze": explainMenu(explain)
                case let icon? where Self.actionIcons[icon] != nil: iconButton(n, Self.actionIcons[icon]!).foregroundStyle(.secondary)
                default:
                    // A button keeps its whole label: squeezed, a bordered button drew as an empty pill (audit U108).
                    PluginNodeView(model: model, list: list, node: n).fixedSize(horizontal: n.kind == "button", vertical: false)
                }
            }
            if !folded.isEmpty { overflowMenu(folded) }
            Spacer(minLength: 8)
            if !settings.isEmpty {
                if compact {
                    SettingsButton { VStack(alignment: .leading, spacing: 10) { ForEach(settings) { setting($0) } }.padding(12) }
                } else {
                    HStack(spacing: 12) { ForEach(settings) { setting($0) } }
                }
            }
            if !paging.isEmpty {
                HStack(spacing: 2) { ForEach(paging) { iconButton($0, Self.asideIcons[Self.icon($0) ?? ""] ?? "questionmark") } }
            }
            if !connect.isEmpty { ConnectButton(model: model, nodes: connect) }
        }
        .frame(minHeight: Self.rowHeight)
    }

    @ViewBuilder private func refresh(_ n: PluginViewModel.Node) -> some View {
        let r = Self.rec(n)
        let label = r["label"] as? String ?? "Refresh"
        Button { model.input(node: n.id, ["kind": "pressed"]) } label: {
            Image(systemName: "arrow.clockwise").frame(width: 24, height: 24).contentShape(Rectangle())
        }
        .buttonStyle(.borderless)
        .foregroundStyle(.secondary)
        .disabled(!(r["enabled"] as? Bool ?? true))
        .help(label)
        .accessibilityLabel(label)
        .accessibilityIdentifier("plugin-toolbar-refresh")
        if let t = model.updatedAt {
            Text("Updated \(t.formatted(date: .omitted, time: .shortened))")
                .font(DS.Font.caption).foregroundStyle(.secondary).lineLimit(1)
                .accessibilityIdentifier("plugin-toolbar-updated")
        }
    }

    private func iconButton(_ n: PluginViewModel.Node, _ symbol: String) -> some View {
        let r = Self.rec(n)
        let label = r["label"] as? String ?? ""
        return Button { model.input(node: n.id, ["kind": "pressed"]) } label: {
            Image(systemName: symbol).frame(width: 24, height: 24).contentShape(Rectangle())
        }
        .buttonStyle(.borderless)
        .disabled(!(r["enabled"] as? Bool ?? true))
        .help(label)
        .accessibilityLabel(label)
        .accessibilityIdentifier("plugin-node-\(n.id)")
    }

    /// Run: the accent default action with a play glyph and its label (Command-Return does the same).
    private func run(_ n: PluginViewModel.Node) -> some View {
        let r = Self.rec(n)
        let label = r["label"] as? String ?? ""
        return Button { model.input(node: n.id, ["kind": "pressed"]) } label: { Label(label, systemImage: "play.fill") }
            .buttonStyle(.borderedProminent)
            .disabled(!(r["enabled"] as? Bool ?? true))
            .help("\(label) (⌘↩)")
            .accessibilityIdentifier("plugin-node-\(n.id)")
    }

    /// The labelled buttons that did not fit, behind a ⋯ button with a popover listing them as the plugin named them.
    /// A 24 pt target, as the other icons (a SwiftUI Menu reported its 15 pt glyph as its frame).
    private func overflowMenu(_ nodes: [PluginViewModel.Node]) -> some View {
        OverflowButton(items: nodes.map { n in
            (n.id, Self.rec(n)["label"] as? String ?? "", Self.rec(n)["enabled"] as? Bool ?? true)
        }) { id in model.input(node: id, ["kind": "pressed"]) }
    }

    private func explainMenu(_ nodes: [PluginViewModel.Node]) -> some View {
        let first = nodes[0]
        let label = Self.rec(first)["label"] as? String ?? ""
        return Menu {
            ForEach(nodes) { n in
                Button(Self.rec(n)["label"] as? String ?? "") { model.input(node: n.id, ["kind": "pressed"]) }
                    .disabled(!(Self.rec(n)["enabled"] as? Bool ?? true))
            }
        } label: {
            Image(systemName: "list.bullet.indent")
        } primaryAction: {
            model.input(node: first.id, ["kind": "pressed"])
        }
        .menuStyle(.borderlessButton)
        .fixedSize()
        .help("\(label); more in the menu")
        .accessibilityLabel(label)
        .accessibilityIdentifier("plugin-node-\(first.id)")
    }

    /// A setting in the right-hand group: a number box gets its label beside it, as the toggle has (Row limit, Timeout).
    @ViewBuilder private func setting(_ n: PluginViewModel.Node) -> some View {
        if n.kind == "number-field" {
            HStack(spacing: 4) {
                Text(Self.rec(n)["label"] as? String ?? "").foregroundStyle(.secondary).lineLimit(1)
                PluginNodeView(model: model, list: list, node: n).labelsHidden().frame(width: 64)
            }
            .fixedSize()
        } else {
            PluginNodeView(model: model, list: list, node: n).fixedSize()
        }
    }

    static func options(_ n: PluginViewModel.Node) -> Int { (rec(n)["options"] as? [Any])?.count ?? 0 }

    static func rec(_ n: PluginViewModel.Node) -> [String: Any] { n.value as? [String: Any] ?? [:] }
    static func icon(_ n: PluginViewModel.Node) -> String? { n.kind == "button" ? rec(n)["icon"] as? String : nil }
}

/// A ⋯ icon button whose popover lists actions; picking one runs it and closes the popover.
private struct OverflowButton: View {
    let items: [(id: Int, label: String, enabled: Bool)]
    let press: (Int) -> Void
    @State private var shown = false

    var body: some View {
        Button { shown.toggle() } label: {
            Image(systemName: "ellipsis.circle").frame(width: 24, height: 24).contentShape(Rectangle())
        }
        .buttonStyle(.borderless)
        .foregroundStyle(.secondary)
        .help("More actions")
        .accessibilityLabel("More actions")
        .accessibilityIdentifier("plugin-toolbar-more")
        .popover(isPresented: $shown, arrowEdge: .bottom) {
            VStack(alignment: .leading, spacing: 2) {
                ForEach(items, id: \.id) { item in
                    Button(item.label) { shown = false; press(item.id) }
                        .buttonStyle(.borderless)
                        .disabled(!item.enabled)
                        .frame(maxWidth: .infinity, minHeight: 24, alignment: .leading)
                }
            }
            .padding(8)
        }
    }
}

/// The toolbar's settings (Row limit, Timeout, Allow changes) behind one quiet button, when the row is too narrow for them.
private struct SettingsButton<Content: View>: View {
    @ViewBuilder let content: () -> Content
    @State private var shown = false

    var body: some View {
        Button { shown.toggle() } label: {
            Image(systemName: "slider.horizontal.3").frame(width: 24, height: 24).contentShape(Rectangle())
        }
        .buttonStyle(.borderless)
        .foregroundStyle(.secondary)
        .help("Settings")
        .accessibilityLabel("Settings")
        .accessibilityIdentifier("plugin-toolbar-settings")
        .popover(isPresented: $shown, arrowEdge: .bottom) { content() }
    }
}

/// One accent "Connect" button: pressing it runs the first connection button; the menu lists them all.
private struct ConnectButton: View {
    @ObservedObject var model: PluginViewModel
    let nodes: [PluginViewModel.Node]

    var body: some View {
        let enabled = nodes.filter { PluginToolbar.rec($0)["enabled"] as? Bool ?? true }
        let first = enabled.first ?? nodes[0]
        Menu {
            ForEach(nodes) { n in
                let r = PluginToolbar.rec(n)
                Button { model.input(node: n.id, ["kind": "pressed"]) } label: {
                    Label { Text(r["label"] as? String ?? "") } icon: { glyph(n, .labelColor).renderingMode(.template) }
                }
                .disabled(!(r["enabled"] as? Bool ?? true))
            }
        } label: {
            Label { Text("Connect") } icon: { glyph(first, .labelColor).renderingMode(.template) }
        } primaryAction: {
            model.input(node: first.id, ["kind": "pressed"])
        }
        .menuStyle(.button)
        .buttonStyle(.borderedProminent)
        .fixedSize()
        .disabled(enabled.isEmpty)
        .help(enabled.isEmpty ? PluginToolbar.disabledHint : "Connect with \(PluginToolbar.rec(first)["label"] as? String ?? "")")
        .accessibilityIdentifier("plugin-toolbar-connect")
    }

    private func glyph(_ n: PluginViewModel.Node, _ color: NSColor) -> Image {
        let art = (PluginToolbar.icon(n) ?? "ssh") + "-mono"
        let label = PluginToolbar.rec(n)["label"] as? String ?? ""
        let image = ConnectionIcons.glyph(art, color: color, token: "label", size: 14, label: label).copy() as! NSImage
        image.isTemplate = true // takes the button's text colour: white on the accent fill, grey when disabled or inactive
        return Image(nsImage: image)
    }
}
