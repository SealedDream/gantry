import SwiftUI
import BastionCore

/// Terminal themes from the core (`termthemes`): the bundled set and the user's own in
/// `terminal-themes.json`. `revision` moves on every edit so open terminals re-apply colours.
@MainActor @Observable
final class ThemesModel {
    private(set) var items: [TerminalThemeView] = []
    private(set) var revision = 0
    var error: String?
    /// UI driver: the theme the open editor should select.
    var scriptedSelection: String?
    private let library: ThemeLibrary?

    init(dataDir: URL) {
        do {
            library = try ThemeLibrary.open(dataDir: dataDir.path)
        } catch {
            library = nil
            self.error = "Your terminal themes could not be read: \(errorText(error))"
        }
        reload()
    }

    func reload() {
        items = library?.list() ?? []
        revision += 1
    }

    func theme(_ id: String) -> TerminalThemeView? { items.first { $0.id == id } }

    func apply(_ id: String, to terminal: Terminal) { library?.apply(id: id, terminal: terminal) }

    @discardableResult
    func duplicate(_ id: String) -> TerminalThemeView? {
        do {
            let t = try library?.duplicate(id: id)
            reload()
            return t
        } catch { self.error = errorText(error); return nil }
    }

    @discardableResult
    func save(_ theme: TerminalThemeView) -> Bool {
        do { try library?.save(theme: theme); error = nil; reload(); return true } catch { self.error = errorText(error); return false }
    }

    func remove(_ id: String) {
        do { try library?.remove(id: id); reload() } catch { self.error = errorText(error) }
    }
}

/// Theme editor: pick any theme to preview it; duplicate to make an editable copy; edit the name and all 18 colours
/// (hex) with live preview and a contrast check; use one as the app default. Same sections, order and labels as the
/// Windows Edit themes page (V13-B6, #1684); a sheet with Done on the Mac.
struct ThemeEditorView: View {
    @Environment(ThemesModel.self) private var themes
    @Environment(SettingsModel.self) private var settings
    private var dismiss = PanelDismiss()
    @Environment(\.colorScheme) private var colorScheme
    @State private var selection: String?
    @State private var name = ""
    /// Foreground, background, then ANSI 0–15, as typed.
    @State private var hex: [String] = Array(repeating: "", count: 18)
    @State private var status = ""

    private static let minContrast = 4.5
    private static let ansiNames = ["Black", "Red", "Green", "Yellow", "Blue", "Magenta", "Cyan", "White"]
    private static let labels = ["Foreground", "Background"] + ansiNames + ansiNames.map { "Bright " + $0.lowercased() }

    private var selected: TerminalThemeView? { themes.theme(selection ?? "") }

    var body: some View {
        VStack(spacing: 0) {
            Text("Terminal Themes").font(DS.Font.bodyStrong)
                .frame(maxWidth: .infinity, alignment: .leading)
                .padding(.horizontal, DS.Space.m).padding(.vertical, DS.Space.s)
            Divider()
            HStack(spacing: 0) {
                List(selection: $selection) {
                    Section("Bundled") { ForEach(themes.items.filter(\.bundled), id: \.id) { row($0) } }
                    let mine = themes.items.filter { !$0.bundled }
                    if !mine.isEmpty { Section("Custom") { ForEach(mine, id: \.id) { row($0) } } }
                }
                .listStyle(.sidebar)
                .frame(width: 210)
                Divider()
                detail.frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
            }
            Divider()
            HStack {
                Spacer()
                Button("Done") { dismiss() }.keyboardShortcut(.cancelAction).dsSecondaryButton()
            }
            .padding(DS.Space.s)
        }
        .panelFrame(width: 780, height: 560)
        .onAppear {
            selection = selection ?? AppearanceSettings.terminalThemeId(settings.value("terminal.theme"), appIsDark: colorScheme == .dark)
            load()
            if let e = themes.error { status = e }
        }
        .onChange(of: selection) { _, _ in load(); status = "" }
        .onChange(of: themes.scriptedSelection) { _, id in if let id { selection = id } }
    }

    private func row(_ t: TerminalThemeView) -> some View {
        HStack(spacing: DS.Space.xs) {
            ThemeSwatch(theme: t)
            Text(t.name).lineLimit(1)
            if settings.value("terminal.theme") == t.id { Spacer(); Image(systemName: "checkmark").foregroundStyle(.secondary).help("App default") }
        }
        .tag(t.id)
    }

    /// The theme as typed (custom) or stored (bundled); colours that do not parse keep the stored value.
    private func shown(_ base: TerminalThemeView) -> TerminalThemeView {
        guard !base.bundled else { return base }
        var t = base
        t.name = name.trimmingCharacters(in: .whitespaces)
        if let c = Self.parse(hex[0]) { t.foreground = c }
        if let c = Self.parse(hex[1]) { t.background = c }
        for i in 0..<16 { if let c = Self.parse(hex[i + 2]) { t.ansi[i] = c } }
        return t
    }

    @ViewBuilder private var detail: some View {
        if let base = selected {
            let t = shown(base)
            ScrollView {
                VStack(alignment: .leading, spacing: DS.Space.s) {
                    HStack(spacing: DS.Space.xs) {
                        Text(base.name).font(DS.Font.bodyStrong).lineLimit(1).truncationMode(.tail)
                        Spacer()
                        Button("Duplicate") { duplicate(base) }.dsSecondaryButton().help("Make an editable copy")
                        Button("Use as Default") { settings.set("terminal.theme", base.id); status = "\(base.name) is the default theme." }
                            .dsSecondaryButton()
                    }
                    let source = sourceText(base)
                    if !source.isEmpty { Text(source).font(DS.Font.caption).foregroundStyle(.secondary) }
                    ThemePreview(theme: t)
                    contrastNote(t)
                    if !base.bundled {
                        VStack(alignment: .leading, spacing: DS.Space.xxs) {
                            Text("Name").font(DS.Font.caption).foregroundStyle(.secondary)
                            TextField("Name", text: $name).labelsHidden().textFieldStyle(.roundedBorder).frame(maxWidth: 260)
                        }
                        colourList
                        HStack(spacing: DS.Space.xs) {
                            Button("Save") { save(base) }.keyboardShortcut(.defaultAction).dsPrimaryButton()
                            Button("Delete") { delete(base) }.dsSecondaryButton()
                        }
                    }
                    if !status.isEmpty { Text(status).font(DS.Font.caption).fixedSize(horizontal: false, vertical: true) }
                }
                .padding(DS.Space.m)
            }
        } else {
            Text("Choose a theme.").foregroundStyle(.secondary).padding(DS.Space.m)
        }
    }

    private func sourceText(_ t: TerminalThemeView) -> String {
        let parts = [t.source, t.license].filter { !$0.trimmingCharacters(in: .whitespaces).isEmpty }
        let joined = parts.joined(separator: " · ")
        guard t.bundled else { return joined }
        return joined + (parts.isEmpty ? "" : ". ") + "Duplicate it to change colours."
    }

    private func contrastNote(_ t: TerminalThemeView) -> some View {
        let ok = t.contrast >= Self.minContrast
        return Text(String(format: ok ? "✓ Text contrast %.1f:1" : "⚠ Text contrast %.1f:1, below 4.5:1", t.contrast))
            .font(DS.Font.caption)
            .foregroundStyle(ok ? AnyShapeStyle(.secondary) : AnyShapeStyle(.orange))
    }

    /// 18 rows: colour picker (the swatch), name, hex field (#rrggbb), as Windows plus the Mac picker.
    private var colourList: some View {
        Grid(alignment: .leading, horizontalSpacing: DS.Space.s, verticalSpacing: DS.Space.xxs) {
            ForEach(0..<18, id: \.self) { i in
                GridRow {
                    // The system colour picker, kept in sync with the hex field (both edit the same value).
                    ColorPicker(Self.labels[i], selection: Binding(
                        get: { Color(rgb: Self.parse(hex[i]) ?? 0) },
                        set: { hex[i] = Self.format($0.rgb) }), supportsOpacity: false)
                        .labelsHidden()
                    Text(Self.labels[i])
                    TextField("#rrggbb", text: $hex[i])
                        .labelsHidden().textFieldStyle(.roundedBorder)
                        .font(DS.Font.style(.body, design: .monospaced))
                        .frame(width: 120)
                        .accessibilityLabel(Self.labels[i] + " colour")
                        .onChange(of: hex[i]) { _, v in if v.count > 7 { hex[i] = String(v.prefix(7)) } }
                }
            }
        }
    }

    private func load() {
        guard let t = selected else { return }
        name = t.name
        hex = [t.foreground, t.background].map(Self.format) + t.ansi.prefix(16).map(Self.format)
        while hex.count < 18 { hex.append("") }
    }

    private func duplicate(_ base: TerminalThemeView) {
        guard let copy = themes.duplicate(base.id) else { status = themes.error ?? ""; return }
        selection = copy.id
        DispatchQueue.main.async { status = "Duplicated as \(copy.name)." }
    }

    private func save(_ base: TerminalThemeView) {
        guard hex.allSatisfy({ Self.parse($0) != nil }) else { status = "Colours must be #rrggbb."; return }
        status = themes.save(shown(base)) ? "Saved." : (themes.error ?? "")
        load()
    }

    private func delete(_ base: TerminalThemeView) {
        themes.remove(base.id)
        if let e = themes.error { status = e; return }
        selection = "bastion-dark"
        DispatchQueue.main.async { status = "Deleted \(base.name)." }
    }

    static func format(_ c: UInt32) -> String { String(format: "#%06x", c & 0xffffff) }

    static func parse(_ s: String) -> UInt32? {
        let h = s.trimmingCharacters(in: .whitespaces)
        guard h.count == 7, h.hasPrefix("#"), h.dropFirst().allSatisfy(\.isHexDigit) else { return nil }
        return UInt32(h.dropFirst(), radix: 16)
    }
}

/// Four colour chips: background with foreground, red, green and blue on it.
struct ThemeSwatch: View {
    let theme: TerminalThemeView
    var body: some View {
        HStack(spacing: 1) {
            ForEach([theme.foreground, theme.ansi[1], theme.ansi[2], theme.ansi[4]], id: \.self) { Rectangle().fill(Color(rgb: $0)).frame(width: 4, height: 10) }
        }
        .padding(3)
        .background(RoundedRectangle(cornerRadius: 3).fill(Color(rgb: theme.background)))
    }
}

/// A short shell session in the theme's colours, monospaced like the terminal.
struct ThemePreview: View {
    let theme: TerminalThemeView
    var body: some View {
        let c = { (i: Int) in Color(rgb: theme.ansi[i]) }
        VStack(alignment: .leading, spacing: 2) {
            (Text("ops@web-01").foregroundColor(c(2)) + Text(":").foregroundColor(Color(rgb: theme.foreground)) + Text("~/deploy").foregroundColor(c(4)) + Text("$ ls -l").foregroundColor(Color(rgb: theme.foreground)))
            (Text("drwxr-xr-x  ").foregroundColor(Color(rgb: theme.foreground)) + Text("releases/").foregroundColor(c(12)) + Text("  ").foregroundColor(c(0)) + Text("run.sh").foregroundColor(c(10)))
            (Text("error: ").foregroundColor(c(1)) + Text("disk 91% full  ").foregroundColor(Color(rgb: theme.foreground)) + Text("warning: ").foregroundColor(c(3)) + Text("restart pending").foregroundColor(c(11)))
            (Text("magenta ").foregroundColor(c(5)) + Text("cyan ").foregroundColor(c(6)) + Text("white ").foregroundColor(c(7)) + Text("grey ").foregroundColor(c(8)) + Text("bright magenta ").foregroundColor(c(13)) + Text("bright cyan").foregroundColor(c(14)))
            HStack(spacing: 2) { ForEach(0..<16, id: \.self) { i in Rectangle().fill(c(i)).frame(width: 18, height: 12) } }
                .padding(.top, 4)
        }
        .font(DS.Font.size(12, design: .monospaced))
        .padding(DS.Space.s)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(RoundedRectangle(cornerRadius: 4).fill(Color(rgb: theme.background)))
    }
}

extension Color {
    init(rgb: UInt32) {
        self.init(red: Double(rgb >> 16 & 0xff) / 255, green: Double(rgb >> 8 & 0xff) / 255, blue: Double(rgb & 0xff) / 255)
    }

    /// sRGB 0xRRGGBB (alpha dropped).
    var rgb: UInt32 {
        let ns = NSColor(self).usingColorSpace(.sRGB) ?? .black
        let v = { (x: CGFloat) in UInt32(max(0, min(255, (x * 255).rounded()))) }
        return v(ns.redComponent) << 16 | v(ns.greenComponent) << 8 | v(ns.blueComponent)
    }
}
