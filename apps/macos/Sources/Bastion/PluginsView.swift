import AppKit
import SwiftUI
import UniformTypeIdentifiers
import BastionCore

/// Plugins page (PLUG-06a part 1, Native Mac): the installed plugins, the catalogue and the
/// update plan, over the core's PLUG-04b exports. V13-PLUGINS-PAGE: names in place of ids (the id
/// is the tooltip), the catalogue as a list with Install, and an action's outcome in a band under
/// the tabs instead of the footer. Install from a file, remove (keep or delete
/// data), refresh the catalogue. Running plugins (renderers, tabs) is PLUG-06a part 2.
struct PluginsView: View {
    enum Tab: String, CaseIterable, Identifiable {
        case installed = "Installed", catalogue = "Catalogue", updates = "Updates"
        var id: String { rawValue }
    }

    /// Posted by the UI driver (`plugins-tab <name>`) to switch tabs in a test run.
    static let selectTab = Notification.Name("BastionPluginsSelectTab")
    /// Posted by the UI driver (`plugins-install-offer <id>`): press that catalogue row's Install.
    static let installOfferNote = Notification.Name("BastionPluginsInstallOffer")
    /// Posted by the UI driver (`plugins-reload`) after it changed the plugins folder behind the page.
    static let reloadNote = Notification.Name("BastionPluginsReload")
    /// Posted by the UI driver (`plugins-consent yes|no`): answer the open consent question.
    static let consentNote = Notification.Name("BastionPluginsConsent")

    private var dismiss = PanelDismiss()
    @State private var tab: Tab = .installed
    @State private var installed: [InstalledPluginView] = []
    @State private var updates: [PluginUpdateView] = []
    @State private var offers: [CatalogueEntryView] = []
    @State private var messageIsError = false
    @State private var policy = pluginPolicyState()
    @State private var refreshOutcome: String?
    @State private var message: String?
    @State private var busy = false
    @State private var removing: InstalledPluginView?
    @State private var selected: String?
    @State private var confirmUnverified: URL?
    @State private var confirmOpen: InstalledPluginView?
    @State private var confirmOffer: CatalogueEntryView?

    private var selectedPlugin: InstalledPluginView? { installed.first { $0.id == selected } }

    private var dataDir: String { LibraryModel.dataDir.path }

    var body: some View {
        VStack(spacing: 0) {
            HStack(spacing: 8) {
                Picker("", selection: $tab) {
                    ForEach(Tab.allCases) { Text($0.rawValue).tag($0) }
                }
                .pickerStyle(.segmented).labelsHidden().fixedSize()
                .accessibilityIdentifier("plugins-tabs")
                Spacer(minLength: 8)
                if busy { ProgressView().controlSize(.small) }
            }
            .controlSize(.small)
            .padding(10)
            if let banner = PluginsPage.policyBanner(policy) {
                Text(banner).foregroundStyle(.secondary).lineLimit(1).truncationMode(.tail)
                    .frame(maxWidth: .infinity, alignment: .leading).padding(.horizontal, 10).padding(.bottom, 6)
                    .help(banner).accessibilityIdentifier("plugins-policy")
            }
            if let message { messageBand(message) }
            Divider()
            content.frame(maxWidth: .infinity, maxHeight: .infinity)
            Divider()
            footer
        }
        .panelFrame(width: 760, height: 500)
        .task { await reload() }
        .onReceive(NotificationCenter.default.publisher(for: Self.selectTab)) { note in
            if let name = note.object as? String, let t = Tab(rawValue: name) { tab = t }
        }
        .onReceive(NotificationCenter.default.publisher(for: Self.reloadNote)) { _ in Task { await reload() } }
        .onReceive(NotificationCenter.default.publisher(for: Self.installOfferNote)) { note in
            if let id = note.object as? String, let e = offers.first(where: { $0.id == id }) { askThenInstall(e) }
        }
        .onReceive(NotificationCenter.default.publisher(for: Self.consentNote)) { note in
            guard let e = confirmOffer else { return }
            confirmOffer = nil
            if (note.object as? Bool) == true { Task { await installOffer(e, consented: true) } }
        }
        .confirmationDialog(confirmOffer.map { consentText($0).title } ?? "", isPresented: Binding(get: { confirmOffer != nil }, set: { if !$0 { confirmOffer = nil } })) {
            Button(confirmOffer?.installedVersion == nil ? "Install" : "Update") { if let e = confirmOffer { Task { await installOffer(e, consented: true) } } }
            Button("Cancel", role: .cancel) {}
        } message: {
            if let e = confirmOffer {
                Text(([consentText(e).lead] + e.consentPermissions.map { "• \($0)" }).joined(separator: "\n"))
            }
        }
        .confirmationDialog(removing.map { "Remove \(PluginsText.title(name: $0.name, id: $0.id))?" } ?? "", isPresented: Binding(get: { removing != nil }, set: { if !$0 { removing = nil } })) {
            Button("Remove, Keep Data") { if let p = removing { Task { await remove(p, deleteData: false) } } }
            Button("Remove and Delete Data", role: .destructive) { if let p = removing { Task { await remove(p, deleteData: true) } } }
            Button("Cancel", role: .cancel) {}
        }
        .confirmationDialog("Install an unverified plugin?", isPresented: Binding(get: { confirmUnverified != nil }, set: { if !$0 { confirmUnverified = nil } })) {
            Button("Install") { if let u = confirmUnverified { Task { await install(u) } } }
            Button("Cancel", role: .cancel) {}
        } message: {
            Text("No signed record: Gantry cannot check who made it.")
        }
        .confirmationDialog("Open an unverified plugin?", isPresented: Binding(get: { confirmOpen != nil }, set: { if !$0 { confirmOpen = nil } })) {
            Button("Open") { if let p = confirmOpen { PluginViewWindow.show(pluginId: p.id, unverified: true); dismiss() } }
            Button("Cancel", role: .cancel) {}
        } message: {
            Text(PluginsText.unverifiedRun)
        }
    }

    /// PLUG-06a part 2: opens the plugin's view in a tab (PLUG-06c); the helper starts then. An
    /// Unverified plugin asks first, each time (no stored "Allow unverified" setting yet).
    private func openPlugin(_ p: InstalledPluginView) {
        if p.tier == "unverified" { confirmOpen = p } else { PluginViewWindow.show(pluginId: p.id, unverified: false); dismiss() }
    }

    @ViewBuilder private var content: some View {
        switch tab {
        case .installed: installedTable
        case .catalogue: catalogueList
        case .updates: updatesTable
        }
    }

    private var installedTable: some View {
        Table(installed, selection: $selected) {
            TableColumn("Plugin") { p in
                let title = PluginsText.title(name: p.name, id: p.id)
                Text(title).help(title == p.id ? p.id : "\(title) (\(p.id))")
            }
            .width(min: 140, ideal: 240)
            TableColumn("Version") { p in Text(p.version) }.width(min: 60, ideal: 80)
            TableColumn("Badge") { p in Text(PluginsText.badge(p.tier)) }.width(min: 70, ideal: 90)
            TableColumn("Status") { p in
                let why = PluginsPage.loadBlock(p)
                Text(why ?? "Allowed").foregroundStyle(why == nil ? Color.secondary : Color.red).help(why ?? "Policy allows it")
            }
            .width(min: 80, ideal: 200)
        }
        .dsTable()
        .overlay { if installed.isEmpty { Text("No plugins installed").foregroundStyle(.secondary) } }
        .accessibilityLabel("Installed plugins")
    }

    /// The catalogue's state over what it offers (signed records only; the name and description
    /// come from the record, else the id shows).
    private var catalogueList: some View {
        VStack(alignment: .leading, spacing: 0) {
            Text(PluginsText.catalogueText(refreshOutcome)).foregroundStyle(.secondary)
                .lineLimit(1).truncationMode(.tail)
                .help("Only signed catalogue entries are offered")
                .accessibilityIdentifier("plugins-catalogue-state")
                .padding(.horizontal, 10).padding(.vertical, 6)
            Table(offers) {
                TableColumn("Plugin") { e in
                    let title = PluginsText.title(name: e.name, id: e.id)
                    Text(title).help(title == e.id ? e.id : "\(title) (\(e.id))")
                }
                .width(min: 120, ideal: 160)
                TableColumn("Description") { e in Text(e.description ?? "").lineLimit(1).truncationMode(.tail).help(e.description ?? "") }
                    .width(min: 140, ideal: 300)
                TableColumn("Version") { e in Text(e.version) }.width(min: 60, ideal: 70)
                TableColumn("Badge") { e in Text(PluginsText.badge(e.tier)) }.width(min: 70, ideal: 80)
                TableColumn("") { e in
                    let action = PluginsText.catalogueAction(version: e.version, installed: e.installedVersion)
                    Button { askThenInstall(e) } label: {
                        Text(action).frame(minWidth: 56, minHeight: 24, alignment: .leading).contentShape(Rectangle())
                    }
                    .buttonStyle(.borderless)
                        .disabled(busy || policy.pluginsDisabled || action == "Installed")
                        .help(action == "Installed" ? "Version \(e.version) is installed" : "\(action) \(PluginsText.title(name: e.name, id: e.id)) \(e.version)")
                        .accessibilityLabel("\(action) \(e.id)")
                }
                .width(min: 80, ideal: 90)
            }
            .dsTable()
            .overlay { if offers.isEmpty { Text("Refresh the catalogue to see signed plugins").foregroundStyle(.secondary) } }
            .accessibilityLabel("Plugin catalogue")
        }
    }

    /// The last action's outcome, under the tabs and over the list it is about (closable).
    private func messageBand(_ text: String) -> some View {
        HStack(spacing: 8) {
            Image(systemName: messageIsError ? "exclamationmark.triangle.fill" : "checkmark.circle.fill")
                .foregroundStyle(messageIsError ? Color.red : Color.green)
                .accessibilityHidden(true)
            Text(text).lineLimit(1).truncationMode(.tail).help(text)
                .frame(maxWidth: .infinity, alignment: .leading)
                .accessibilityIdentifier("plugins-message")
            Button { say(nil) } label: { Image(systemName: "xmark").frame(width: 24, height: 24).contentShape(Rectangle()) }
                .buttonStyle(.borderless).help("Dismiss").accessibilityLabel("Dismiss message")
        }
        .padding(.horizontal, 10).padding(.vertical, 6)
        .background((messageIsError ? Color.red : Color.accentColor).opacity(0.12))
    }

    private func say(_ text: String?, error: Bool = false) {
        message = text
        messageIsError = error
        PluginsPage.lastMessage = text
    }

    private var updatesTable: some View {
        Table(updates) {
            TableColumn("Plugin") { u in Text(u.id).help(u.id) }.width(min: 140, ideal: 240)
            TableColumn("From") { u in Text(u.from) }.width(min: 60, ideal: 80)
            TableColumn("To") { u in Text(u.to) }.width(min: 60, ideal: 80)
            TableColumn("Note") { u in
                Text(u.needsConsent ? "Asks for new permissions" : "").help(u.needsConsent ? "Review before updating" : "")
            }
            .width(min: 80, ideal: 200)
        }
        .dsTable()
        .overlay { if updates.isEmpty { Text("No updates").foregroundStyle(.secondary) } }
        .accessibilityLabel("Plugin updates")
    }

    private var footer: some View {
        HStack(spacing: 8) {
            Spacer(minLength: 8)
            if tab == .installed {
                Button("Open") { if let p = selectedPlugin { openPlugin(p) } }
                    .disabled(busy || selectedPlugin.map { PluginsPage.loadBlock($0) != nil } ?? true)
                    .help("Open the selected plugin")
                Button("Remove…", systemImage: "trash") { removing = selectedPlugin }.disabled(busy || selectedPlugin == nil)
                    .quietIcon("Remove the selected plugin")
            }
            Button("Refresh Catalogue", systemImage: "arrow.clockwise") { Task { await refresh() } }.disabled(busy || policy.pluginsDisabled)
                .quietIcon("Fetch the signed plugin catalogue")
            Button("Install from File…", systemImage: "plus") { pickFile() }.disabled(busy || policy.pluginsDisabled)
                .quietIcon("Install a .gantryplugin file")
            Button("Done") { dismiss() }.keyboardShortcut(.defaultAction).dsPrimaryButton()
        }
        .controlSize(.small)
        .padding(10)
    }

    // MARK: - Actions

    private func reload() async {
        let dir = dataDir
        // Installed plugins' connection types: their library entries open (or stop opening).
        PluginEntries.reload()
        let result = await Task.detached(priority: .userInitiated) {
            Result { (try pluginsInstalled(dataDir: dir), try pluginsUpdates(dataDir: dir), try PluginsPage.offers(dataDir: dir)) }
        }.value
        policy = pluginPolicyState()
        switch result {
        case .success(let (i, u, c)): installed = i; updates = u; offers = c
        case .failure(let e): say("Plugins unavailable: \(e.userMessage)", error: true)
        }
    }

    private func refresh() async {
        busy = true
        defer { busy = false }
        let dir = dataDir, mirror = PluginsPage.mirror
        let result = await Task.detached(priority: .userInitiated) { Result { try pluginsRefresh(dataDir: dir, mirror: mirror) } }.value
        switch result {
        case .success(let outcome): refreshOutcome = outcome; say(nil)
        case .failure(let e): say("Refresh failed: \(e.userMessage)", error: true)
        }
        await reload()
    }

    private func pickFile() {
        let panel = NSOpenPanel()
        panel.allowsMultipleSelection = false
        panel.canChooseDirectories = false
        panel.allowedContentTypes = ["gantryplugin", "bastionplugin"].compactMap { UTType(filenameExtension: $0) }
        guard panel.runModal() == .OK, let url = panel.url else { return }
        // A signed record beside the file (`<name>.sig`) installs it at its tier with no question
        // (PLUG-12). Only the core's "unverified" refusal leads to the unverified question.
        Task { await install(url, allowUnverified: false) }
    }

    private func install(_ url: URL, allowUnverified: Bool = true) async {
        busy = true
        defer { busy = false }
        let dir = dataDir, path = url.path
        let result = await Task.detached(priority: .userInitiated) { Result { try pluginInstallFile(dataDir: dir, path: path, allowUnverified: allowUnverified) } }.value
        switch result {
        case .success(let kind): say(PluginsText.installText(kind, file: url.lastPathComponent))
        case .failure(FfiError.Failed(_, "unverified")) where !allowUnverified:
            if policy.forbidUnverified || policy.officialOnly {
                say("Policy forbids unverified plugins", error: true)
            } else {
                confirmUnverified = url
            }
        case .failure(let e): say("Not installed: \(e.userMessage)", error: true)
        }
        await reload()
    }

    private func consentText(_ e: CatalogueEntryView) -> (title: String, lead: String) {
        PluginsText.consent(title: PluginsText.title(name: e.name, id: e.id), version: e.version, installed: e.installedVersion, permissions: e.consentPermissions)
    }

    /// A first install, or an update that adds permissions, asks first and lists them (review H1);
    /// the core refuses such an install without the answer.
    private func askThenInstall(_ e: CatalogueEntryView) {
        if e.needsConsent {
            confirmOffer = e
            PluginsPage.consentAsked = consentText(e).title + " " + e.consentPermissions.joined(separator: "; ")
        } else {
            Task { await installOffer(e, consented: false) }
        }
    }

    private func installOffer(_ e: CatalogueEntryView, consented: Bool) async {
        busy = true
        defer { busy = false }
        // The token binds the yes to the question shown; the core refuses it if the offer changed since.
        let dir = dataDir, id = e.id, mirror = PluginsPage.mirror, title = PluginsText.title(name: e.name, id: e.id), token = consented ? e.consentToken : nil
        let result = await Task.detached(priority: .userInitiated) { Result { try pluginInstallCatalogue(dataDir: dir, id: id, mirror: mirror, consentToken: token) } }.value
        switch result {
        case .success(let kind): say(PluginsText.catalogueInstallText(kind, title: title))
        case .failure(let err): say("Not installed: \(err.userMessage)", error: true)
        }
        await reload()
    }

    private func remove(_ p: InstalledPluginView, deleteData: Bool) async {
        busy = true
        defer { busy = false }
        let dir = dataDir, id = p.id, title = PluginsText.title(name: p.name, id: p.id)
        let result = await Task.detached(priority: .userInitiated) { Result { try pluginRemove(dataDir: dir, id: id, deleteData: deleteData) } }.value
        switch result {
        case .success: say(deleteData ? "Removed \(title) and its data" : "Removed \(title)")
        case .failure(let e): say("Not removed: \(e.userMessage)", error: true)
        }
        await reload()
    }
}

extension InstalledPluginView: Identifiable {}
extension PluginUpdateView: Identifiable {}
extension CatalogueEntryView: Identifiable {}

/// The page's wording and decisions, kept out of the view so they are testable.
enum PluginsPage {
    /// A catalogue mirror folder for test runs only (`BASTION_PLUGIN_MIRROR`); `nil` in other builds.
    static var mirror: String? { TestHooks.env("BASTION_PLUGIN_MIRROR") }

    /// The message the page shows now (UI driver `plugins-message`).
    @MainActor static var lastMessage: String?
    /// The consent question the page asked last (UI driver `plugins-consent-state`).
    @MainActor static var consentAsked: String?

    /// The core's catalogue offers. Test runs only: `BASTION_UITEST_PLUGIN_CATALOGUE` names a JSON
    /// array of rows to list instead (layout tests; no test key signs an index the app accepts).
    static func offers(dataDir: String) throws -> [CatalogueEntryView] {
        if let file = TestHooks.env("BASTION_UITEST_PLUGIN_CATALOGUE") { return catalogueRows(json: (try? Data(contentsOf: URL(fileURLWithPath: file))) ?? Data()) }
        return try pluginsCatalogue(dataDir: dataDir)
    }

    /// Rows in the C ABI's JSON shape (`{id, name, description, version, tier, installedVersion}`).
    static func catalogueRows(json: Data) -> [CatalogueEntryView] {
        guard let list = try? JSONSerialization.jsonObject(with: json) as? [[String: Any]] else { return [] }
        return list.compactMap { o in
            guard let id = o["id"] as? String, let version = o["version"] as? String else { return nil }
            return CatalogueEntryView(id: id, name: o["name"] as? String, description: o["description"] as? String, version: version,
                                      tier: o["tier"] as? String ?? "external", installedVersion: o["installedVersion"] as? String,
                                      needsConsent: o["needsConsent"] as? Bool ?? true, consentPermissions: o["consentPermissions"] as? [String] ?? [],
                                      consentToken: o["consentToken"] as? String ?? "")
        }
    }

    /// The banner for the policy in force (`PluginsText.policyBanner`).
    static func policyBanner(_ p: PluginPolicyView) -> String? {
        PluginsText.policyBanner(error: p.error, disabled: p.pluginsDisabled, officialOnly: p.officialOnly,
                                 forbidUnverified: p.forbidUnverified, listedOnly: p.allowedIds != nil)
    }

    /// Why the plugin may not load under the policy in force, or `nil`. An Unverified plugin counts
    /// as allowed here because Open asks the user first; Safe mode is off.
    static func loadBlock(_ p: InstalledPluginView) -> String? {
        pluginMayLoad(id: p.id, tier: p.tier, allowUnverified: p.tier == "unverified", safeMode: false)
    }
}
