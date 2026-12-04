import SwiftUI

/// Manager dialogs shown as a panel inside the main window instead of an AppKit sheet.
/// A window-modal sheet on macOS renders the whole parent window into a bitmap for its dimming
/// mask on every animation step (`NSSheetEffectDimmingView _rebuildMask`); with the window full
/// screen that alone stalled the main thread 55–85 ms per open (perf budgets, 2026-11-16).
/// The panel is plain SwiftUI over the window: a static scrim and the dialog, no animation.
enum WindowPanel: String, Identifiable, CaseIterable {
    case gateways = "gateway-manager"
    case tunnels = "tunnel-manager"
    case hostCAs = "host-cas"
    case workspaces = "workspace-manager"
    case passwordGenerator = "password-generator"
    // The tool sheets, moved for the same cause (census 2026-11-17: 550-950 ms per open and close).
    case agentKeys = "ssh-agent"
    case themes = "terminal-themes"
    case snippets = "snippets"
    case auditLog = "audit-log"
    case plugins = "plugins"
    case activity = "activity"
    case recentlyDeleted = "recently-deleted"
    case hostStatus = "host-status"
    case triggers = "triggers"
    case runOnHosts = "run-on-hosts"
    case tasks = "tasks-page"
    /// Export Library; the request is `Commands.exportRequest`.
    case export = "export-library"
    /// Import and export results; the report is `Commands.importReport`.
    case importReport = "import-report"
    /// KeePass import; the request is `Commands.keepassRequest`.
    case keepass = "import-keepass"
    /// The connect forms (SSH, RDP, VNC, web, FTPS); the request is `Commands.connectRequest`. A sheet's open and
    /// close animation held the main thread 360 and 200 ms per connect (stress-sessions, 2026-11-29).
    case connect = "connect"

    var id: String { rawValue }

    /// A click outside closes it (owner round 2, item 2). Not for panels that hold typed work
    /// (a query, a command, an export or import in progress): a stray click must not lose it.
    var closesOnOutsideClick: Bool {
        switch self {
        case .runOnHosts, .export, .keepass, .snippets, .triggers, .gateways, .tunnels, .connect: false
        default: true
        }
    }

    var title: String {
        switch self {
        case .gateways: "Gateways"
        case .tunnels: "Tunnels"
        case .hostCAs: "Host Certificate Authorities"
        case .workspaces: "Workspaces"
        case .passwordGenerator: "Password Generator"
        case .agentKeys: "SSH Agent"
        case .themes: "Terminal Themes"
        case .snippets: "Snippets"
        case .auditLog: "Audit Log"
        case .plugins: "Plugins"
        case .activity: "Activity"
        case .recentlyDeleted: "Recently Deleted"
        case .hostStatus: "Host Status"
        case .triggers: "Triggers"
        case .runOnHosts: "Run Command on Hosts"
        case .tasks: "Tasks"
        case .export: "Export"
        case .importReport: "Import"
        case .keepass: "KeePass Import"
        case .connect: "Connect"
        }
    }

    /// The dim behind the card. The connect form sits over the connection page, whose controls must not read
    /// through beside it (owner review of #1638).
    var scrimOpacity: Double { self == .connect ? 0.28 : 0.12 }

    /// The connect form is centred in the content area, beside the library sidebar, never over it.
    var keepsClearOfSidebar: Bool { self == .connect }

    /// The UI driver waits for this probe to time an open.
    var probe: String { "panel-" + rawValue }
}

/// Return's default only while nothing covers the page: under a window panel or the New Connection form, a button
/// behind it took Return instead of their own default button. A modifier with its own body, so a panel opening
/// re-renders only the button it is on, not the page around it.
private struct UncoveredDefaultAction: ViewModifier {
    @Environment(Commands.self) private var commands

    func body(content: Content) -> some View {
        // shownPanel, not panel: the connect form is a window panel too (`connectRequest`).
        let covered = commands.shownPanel != nil || commands.addConnection != nil
        content.keyboardShortcut(covered ? nil : .defaultAction)
    }
}

extension View {
    func defaultActionUnlessCovered() -> some View { modifier(UncoveredDefaultAction()) }

    /// A dialog's size: exactly this as a sheet (sheets take the ideal size), at most this in a
    /// window panel, which is never wider or taller than the window. No height: the content's own.
    func panelFrame(width: CGFloat, height: CGFloat? = nil) -> some View {
        frame(minWidth: 0, idealWidth: width, maxWidth: width,
              minHeight: height == nil ? nil : 0, idealHeight: height, maxHeight: height)
    }
}

private struct PanelCloseKey: EnvironmentKey {
    static let defaultValue: (@MainActor @Sendable () -> Void)? = nil
}

extension EnvironmentValues {
    /// Set inside a `WindowPanel`; views shown both there and in a sheet close through `PanelDismiss`.
    var panelClose: (@MainActor @Sendable () -> Void)? {
        get { self[PanelCloseKey.self] }
        set { self[PanelCloseKey.self] = newValue }
    }
}

/// Closes the view the way it was shown: the window panel when there is one, else the sheet.
struct PanelDismiss: DynamicProperty {
    @Environment(\.panelClose) private var panelClose
    @Environment(\.dismiss) private var sheetDismiss

    @MainActor func callAsFunction() {
        if let panelClose { panelClose() } else { sheetDismiss() }
    }
}

/// Hosts the open `WindowPanel` over the window content. Clicks outside the dialog are absorbed
/// (it is modal to the window, like the sheet it replaces); Escape and ⌘. close it.
struct WindowPanelHost: ViewModifier {
    /// `commands.panel` is observed in this body, not the window's: read there, every manager panel
    /// re-ran ContentView.body (MAC-NEWCONN-STALL, 2026-11-16). From the environment, so the modifier
    /// has a dynamic property and its own body: one made only of `let`s is evaluated inline.
    @Environment(Commands.self) private var commands
    private var panel: WindowPanel? { commands.shownPanel }
    private var close: @MainActor @Sendable () -> Void { { [commands] in commands.closeShownPanel() } }
    private static let cornerRadius: CGFloat = 10
    private static let margin: CGFloat = 16

    func body(content: Content) -> some View {
        content
            .accessibilityHidden(panel != nil)
            .overlay {
                if let panel {
                    ZStack {
                        Color.black.opacity(panel.scrimOpacity)
                            .contentShape(Rectangle())
                            // A click outside the panel closes it, as Esc does (owner round 2, item 2).
                            .onTapGesture { if panel.closesOnOutsideClick { close() } }
                            .accessibilityHidden(true)
                        panelContent(panel)
                            .environment(\.panelClose, close)
                            .background(.background, in: RoundedRectangle(cornerRadius: Self.cornerRadius))
                            .overlay(RoundedRectangle(cornerRadius: Self.cornerRadius).strokeBorder(.separator))
                            .shadow(color: .black.opacity(0.18), radius: 12, y: 4)
                            .onExitCommand(perform: close)
                            .accessibilityElement(children: .contain)
                            .accessibilityLabel(panel.title)
                            .accessibilityAddTraits(.isModal)
                            .uiProbe(panel.probe)
                            .onGeometryChange(for: CGRect.self) { $0.frame(in: .global) } action: { [panel] in PanelFocus.shared.frames[panel] = $0 }
                            .padding(.leading, panel.keepsClearOfSidebar ? PanelLayout.shared.contentLeading : 0)
                            .id(panel)
                            // Never wider or taller than the window: a sheet could overhang it, a panel cannot.
                            .padding(Self.margin)
                    }
                    .transaction { $0.animation = nil }
                }
            }
            .onChange(of: panel) { old, new in PanelFocus.shared.move(open: new != nil, wasOpen: old != nil, panel: new) }
    }

    @ViewBuilder private func panelContent(_ panel: WindowPanel) -> some View {
        switch panel {
        case .gateways: GatewayManagerView()
        case .tunnels: TunnelManagerView()
        case .hostCAs: HostCAManagerView()
        case .workspaces: WorkspaceManagerView()
        case .passwordGenerator: PasswordGeneratorSheet()
        case .agentKeys: AgentKeysView()
        case .themes: ThemeEditorView()
        case .snippets: SnippetsView()
        case .auditLog: AuditLogView()
        case .plugins: PluginsView()
        case .activity: ActivityView()
        case .recentlyDeleted: RecentlyDeletedView()
        case .hostStatus: HostStatusPanel()
        case .triggers: TriggerManagerView()
        case .runOnHosts: MultiExecView()
        case .tasks: TasksPage()
        case .export: if let r = commands.exportRequest { ExportSheet(request: r) }
        case .importReport: if let r = commands.importReport { ImportReportSheet(report: r) }
        case .keepass: if let r = commands.keepassRequest { KeePassImportSheet(request: r) }
        case .connect: if let c = commands.connectRequest { ConnectForm(request: c) }
        }
    }
}

/// Where the content area starts: the library sidebar's trailing edge while it is shown (0 when hidden).
@MainActor @Observable final class PanelLayout {
    static let shared = PanelLayout()
    var contentLeading: CGFloat = 0
}

/// A connect form's actions at its foot, right-aligned: the sheet toolbar they had shows nothing in a window panel.
struct ConnectFormFooter<Actions: View>: View {
    /// Why the primary action is off, on the left (nil: none).
    var status: String? = nil
    @ViewBuilder var actions: Actions

    var body: some View {
        VStack(spacing: 0) {
            Divider()
            HStack(spacing: DS.Space.s) {
                Text(status ?? "").font(DS.Font.callout).foregroundStyle(.secondary).lineLimit(2)
                    .frame(maxWidth: .infinity, alignment: .leading)
                actions
            }
            .padding(.horizontal, DS.Space.m).padding(.vertical, DS.Space.xs)
            .uiProbe("connect-footer")
        }
    }
}

/// What the open SSH connect form's Connect button shows, for the UI driver (SwiftUI buttons are no NSButtons).
@MainActor enum ConnectFormState {
    static var primaryEnabled = false
}

/// The connect forms, shown in the `.connect` window panel.
struct ConnectForm: View {
    let request: ConnectRequest

    var body: some View {
        VStack(spacing: 0) {
            // What the card is for: the connection and its type (owner review of #1638).
            HStack(spacing: DS.Space.s) {
                ConnectionIcon(proto: request.connection.protocol, own: request.connection.ownIcon, size: 16)
                Text("Connect to \(request.connection.name) · \(Icons.info(request.connection.protocol).label)")
                    .font(DS.Font.headline).lineLimit(1).truncationMode(.middle)
                Spacer(minLength: 0)
            }
            .padding(.horizontal, DS.Space.m).padding(.top, DS.Space.m).padding(.bottom, DS.Space.xs)
            .accessibilityElement(children: .combine).accessibilityAddTraits(.isHeader)
            form
        }
        // At most the form's width, narrower when the content area is (never over the sidebar); the height is the
        // form's own. The footer is a full-width row, so the width must be bounded here, not left to the window.
        .frame(maxWidth: ConnectSheet.width)
        .fixedSize(horizontal: false, vertical: true)
    }

    @ViewBuilder private var form: some View {
        let c = request
        // Services/Processes/Event Log of an RDP connection sign in over SSH (point 11).
        if c.connection.protocol == "rdp" && c.mode != .system { RdpConnectSheet(connection: c.connection, autoConnect: c.autoConnect, failure: c.failure) }
        else if c.connection.protocol == "vnc" { VncConnectSheet(connection: c.connection, quickLibrary: c.library) }
        else if c.connection.protocol == "web" { WebGatewaySheet(connection: c.connection, quickLibrary: c.library) }
        else if c.connection.protocol == "ftps" { FtpsConnectSheet(connection: c.connection) }
        else { ConnectSheet(connection: c.connection, mode: c.mode, quickLibrary: c.library, layout: c.layout, tunnelId: c.tunnelId, systemView: c.systemView, connectAs: c.connectAs, replacing: c.replacing, filePanelFor: c.filePanelFor, autoConnectAllowed: c.autoConnect) }
    }
}

/// Keyboard focus follows the panel, as it follows a sheet (a sheet is its own key window). Left on
/// the view under the panel (the terminal, the library tree), Return and Escape went there: Return
/// reached a shell or opened a tree row, and the panel's default button never saw it.
@MainActor
final class PanelFocus {
    static let shared = PanelFocus()
    private weak var window: NSWindow?
    private weak var previous: NSResponder?

    func move(open: Bool, wasOpen: Bool, panel: WindowPanel? = nil) {
        self.open = panel
        if open && !wasOpen {
            guard let w = NSApp.mainWindow ?? NSApp.keyWindow ?? NSApp.windows.first(where: { $0.isVisible && $0.canBecomeMain }) else { return }
            window = w
            previous = w.firstResponder
            // The window itself: key equivalents (the panel's .defaultAction / .cancelAction) and
            // cancelOperation (onExitCommand) then reach the panel first.
            w.makeFirstResponder(nil)
            focusFirstField(in: w)
        } else if !open && wasOpen {
            defer { window = nil; previous = nil }
            guard let w = window, let view = previous as? NSView, view.window === w else { return }
            w.makeFirstResponder(view)
        }
    }

    /// As a sheet's first key view: the first editable field inside the open panel (a connect form's user or
    /// password), once SwiftUI has built it. A panel with no field keeps the window as first responder.
    /// Each panel's frame in the window's content view (SwiftUI global space), from `WindowPanelHost`. Per panel: one
    /// panel closing and another opening must not leave the first one's frame in use (p0-gateways).
    var frames: [WindowPanel: CGRect] = [:]
    var panelFrame: CGRect { open.flatMap { frames[$0] } ?? .zero }
    /// The panel shown now (set by `move`).
    private var open: WindowPanel?

    private func focusFirstField(in w: NSWindow) {
        Task { @MainActor in
            for _ in 0..<20 {
                try? await Task.sleep(for: .milliseconds(25))
                guard let root = w.contentView, !panelFrame.isEmpty else { continue }
                let fields = Self.fields(in: root).filter { f in
                    f.isEditable && !f.isHiddenOrHasHiddenAncestor && Self.mostlyInside(f.convert(f.bounds, to: root), panelFrame)
                }
                guard let first = fields.min(by: { a, b in
                    let ra = a.convert(a.bounds, to: root), rb = b.convert(b.bounds, to: root)
                    return ra.minY != rb.minY ? ra.minY < rb.minY : ra.minX < rb.minX
                }) else { continue }
                if w.firstResponder === w || w.firstResponder == nil { w.makeFirstResponder(first) }
                return
            }
        }
    }

    /// At least half inside the panel: a field partly scrolled out still counts; one behind the panel's edge (the
    /// inspector's, host-cas) only overlaps it, and AppKit refuses to focus it.
    private static func mostlyInside(_ field: CGRect, _ panel: CGRect) -> Bool {
        let shown = field.intersection(panel)
        return !shown.isNull && shown.width * shown.height >= 0.5 * field.width * field.height
    }

    private static func fields(in view: NSView) -> [NSTextField] {
        view.subviews.flatMap { v in ((v as? NSTextField).map { [$0] } ?? []) + fields(in: v) }
    }
}

extension View {
    /// A connect form's Cancel: the plain bordered button, never the accent. Glass buttons under the window's accent
    /// tint drew Cancel as blue as Connect (owner review of #1638), so two primaries sat side by side.
    func connectFormSecondary() -> some View {
        buttonStyle(.bordered).buttonBorderShape(.capsule).tint(.primary)
    }
}
