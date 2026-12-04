import AppKit
import SwiftUI
import BastionCore

/// A Services, Processes or Event Log tab. The core runs fixed read-only commands over one SSH
/// session; this view only polls it, and only while its tab is selected and its window is on
/// screen (not minimised, hidden or fully covered).
struct SystemViewTab: View {
    let system: SystemView
    let isActive: Bool
    /// Opens an SSH terminal on the same connection.
    let openTerminal: () -> Void
    @State private var windowVisible = true

    var body: some View {
        let polling = isActive && windowVisible
        Group {
            switch system.view() {
            case "services": ServicesTable(system: system, active: isActive, polling: polling, openTerminal: openTerminal)
            case "processes": ProcessesTable(system: system, active: isActive, polling: polling, openTerminal: openTerminal)
            default: EventsList(system: system, active: isActive, polling: polling, openTerminal: openTerminal)
            }
        }
        // U111: no alternating stripes, which painted empty bars below the last row.
        .dsTable()
        .background(.background)
        .background(WindowOcclusion(isVisible: $windowVisible))
        .onChange(of: polling, initial: true) { SystemViewProbe.polling(system, polling) }
    }
}

/// Reports whether the hosting window is visible on screen (`NSWindow.occlusionState`).
private struct WindowOcclusion: NSViewRepresentable {
    @Binding var isVisible: Bool

    func makeNSView(context: Context) -> NSView { Probe(report: { isVisible = $0 }) }
    func updateNSView(_ nsView: NSView, context: Context) {}

    final class Probe: NSView {
        let report: (Bool) -> Void
        private var token: NSObjectProtocol?
        init(report: @escaping (Bool) -> Void) {
            self.report = report
            super.init(frame: .zero)
        }
        required init?(coder: NSCoder) { nil }

        override func viewDidMoveToWindow() {
            super.viewDidMoveToWindow()
            token.map(NotificationCenter.default.removeObserver)
            guard let window else { return }
            // Quiet driver runs sit behind the owner's windows on purpose: count them as visible,
            // or the system views would never poll (the pause itself is not what they test).
            if QuietLaunch.isOn { return report(true) }
            report(window.occlusionState.contains(.visible))
            token = NotificationCenter.default.addObserver(forName: NSWindow.didChangeOcclusionStateNotification, object: window, queue: .main) { [weak self] _ in
                guard let self, let w = self.window else { return }
                self.report(w.occlusionState.contains(.visible))
            }
        }

        override func viewWillMove(toWindow newWindow: NSWindow?) {
            super.viewWillMove(toWindow: newWindow)
            if newWindow == nil { token.map(NotificationCenter.default.removeObserver); token = nil }
        }
    }
}

/// Poll `work` every `interval` while `polling`, off the main thread; one request at a time.
private struct Poller: ViewModifier {
    let polling: Bool
    let paused: Bool
    let interval: Duration
    let work: @Sendable () async -> Void

    func body(content: Content) -> some View {
        content.task(id: polling && !paused) {
            guard polling && !paused else { return }
            while !Task.isCancelled {
                await work()
                try? await Task.sleep(for: interval)
            }
        }
    }
}

private enum Poll {
    static let services: Duration = .seconds(15)
    static let processes: Duration = .seconds(2)
    static let events: Duration = .seconds(2)
}

/// Shared header: OS, row count, last refresh or error, Pause, Refresh and Open in Terminal.
private struct SystemHeader<Filters: View>: View {
    let title: String
    let system: SystemView
    let active: Bool
    let count: Int
    let status: String?
    let error: String?
    @Binding var paused: Bool
    @Binding var search: String
    let refresh: () -> Void
    let openTerminal: () -> Void
    @ViewBuilder var filters: Filters

    var body: some View {
        HStack(spacing: DS.Space.s) {
            // Labels never wrap: when the row is short of width, the Filter field and the status text give way first.
            Text(title).font(DS.Font.headline).lineLimit(1).fixedSize().layoutPriority(3)
            Text(system.os() == "windows" ? "Windows" : "Linux").foregroundStyle(.secondary).lineLimit(1).fixedSize().layoutPriority(2)
            Text("\(count)").foregroundStyle(.secondary).monospacedDigit().lineLimit(1).fixedSize().layoutPriority(2).accessibilityIdentifier("sysview-count")
            filters.fixedSize().layoutPriority(2)
            Spacer(minLength: DS.Space.s)
            if let error {
                Text(error).foregroundStyle(.red).lineLimit(1).truncationMode(.tail).help(error).accessibilityIdentifier("sysview-error")
            } else if let status {
                Text(status).foregroundStyle(.secondary).monospacedDigit().lineLimit(1).truncationMode(.tail)
            }
            TextField("Filter", text: $search).textFieldStyle(.roundedBorder).frame(minWidth: 90, idealWidth: 160, maxWidth: 160)
            Toggle("Pause", isOn: $paused).toggleStyle(.button).fixedSize().help("Stop refreshing")
            Button("Refresh", systemImage: "arrow.clockwise", action: refresh).keyboardShortcut(active ? KeyboardShortcut("r", modifiers: .command) : nil).quietIcon("Refresh now (⌘R)")
            Button("Open in Terminal", systemImage: "terminal", action: openTerminal).keyboardShortcut(active ? KeyboardShortcut("t", modifiers: [.command, .option]) : nil).quietIcon("An SSH terminal on this host (⌥⌘T)")
        }
        .controlSize(.small)
        .padding(.horizontal, DS.Space.m)
        .padding(.vertical, DS.Space.xs)
        Divider()
    }
}

private func matches(_ search: String, _ fields: String...) -> Bool {
    let q = search.trimmingCharacters(in: .whitespaces)
    return q.isEmpty || fields.contains { $0.localizedCaseInsensitiveContains(q) }
}

private func clock() -> String { Date.now.formatted(date: .omitted, time: .standard) }

/// What each system view last showed (rows after filtering, refreshes, first row, error), for the
/// UI driver; keyed by the view object.
@MainActor
enum SystemViewProbe {
    struct Snapshot { var rows = 0; var refreshes = 0; var sample = ""; var error: String?; var polling = false }
    static var latest: [ObjectIdentifier: Snapshot] = [:]

    static func polling(_ system: SystemView, _ on: Bool) {
        var s = latest[ObjectIdentifier(system)] ?? Snapshot()
        s.polling = on
        latest[ObjectIdentifier(system)] = s
    }

    static func record(_ system: SystemView, rows: Int, sample: String, error: String?) {
        var s = latest[ObjectIdentifier(system)] ?? Snapshot()
        s.rows = rows
        s.refreshes += 1
        s.sample = sample
        s.error = error
        latest[ObjectIdentifier(system)] = s
    }
}

private struct ServicesTable: View {
    let system: SystemView
    /// The selected tab: only it owns ⌘R and ⌥⌘T (every tab stays mounted).
    let active: Bool
    let polling: Bool
    let openTerminal: () -> Void
    @State private var rows: [SysServiceView] = []
    @State private var error: String?
    @State private var updated: String?
    @State private var paused = false
    @State private var search = ""
    @State private var sort = [KeyPathComparator(\SysServiceView.name)]

    private var shown: [SysServiceView] {
        rows.filter { matches(search, $0.name, $0.description, $0.load, $0.state, $0.sub) }.sorted(using: sort)
    }

    private func state(_ r: SysServiceView) -> some View {
        HStack(spacing: DS.Space.xs) {
            Circle().fill(statusColour(r.state)).frame(width: 7, height: 7).accessibilityHidden(true)
            Text(r.state).lineLimit(1)
        }
    }

    var body: some View {
        VStack(spacing: 0) {
            SystemHeader(title: "Services", system: system, active: active, count: shown.count, status: updated.map { "Updated \($0)" }, error: error,
                         paused: $paused, search: $search, refresh: { Task { await load() } }, openTerminal: openTerminal) {}
            if system.os() == "windows" {
                Table(shown, sortOrder: $sort) {
                    TableColumn("Name", value: \.name) { Text($0.name).lineLimit(1).textSelection(.enabled) }.width(min: 120, ideal: 220)
                    TableColumn("Display name", value: \.description) { Text($0.description).lineLimit(1).help($0.description) }
                    TableColumn("Status", value: \.state) { state($0) }.width(min: 80, ideal: 110)
                    TableColumn("Start type", value: \.startType) { Text($0.startType).lineLimit(1) }.width(min: 70, ideal: 110)
                }
            } else {
                // U93: systemd's own columns (systemctl list-units: UNIT LOAD ACTIVE SUB DESCRIPTION), as Windows.
                Table(shown, sortOrder: $sort) {
                    TableColumn("Unit", value: \.name) { Text($0.name).lineLimit(1).textSelection(.enabled) }.width(min: 120, ideal: 240)
                    TableColumn("Description", value: \.description) { Text($0.description).lineLimit(1).help($0.description) }
                    TableColumn("Load", value: \.load) { Text($0.load).lineLimit(1) }.width(min: 60, ideal: 80)
                    TableColumn("Active", value: \.state) { state($0) }.width(min: 80, ideal: 100)
                    TableColumn("Sub", value: \.sub) { Text($0.sub).lineLimit(1) }.width(min: 60, ideal: 90)
                }
            }
        }
        .modifier(Poller(polling: polling, paused: paused, interval: Poll.services) { await load() })
    }

    private func load() async {
        let system = system
        let result = await Task.detached { Result { try system.services() } }.value
        switch result {
        case .success(let r): rows = r; error = nil; updated = clock()
        case .failure(let e): error = SystemViewState.message(system, e)
        }
        SystemViewProbe.record(system, rows: shown.count, sample: shown.prefix(40).map { "\($0.name)=\($0.state)" }.joined(separator: " "), error: error)
    }
}

extension SysServiceView: Identifiable {
    public var id: String { name }
}

extension SysProcessView: Identifiable {
    public var id: UInt32 { pid }
    var cpuSort: Double { cpuPercent ?? cpuSeconds ?? 0 }
}

private struct ProcessesTable: View {
    let system: SystemView
    /// The selected tab: only it owns ⌘R and ⌥⌘T (every tab stays mounted).
    let active: Bool
    let polling: Bool
    let openTerminal: () -> Void
    @State private var rows: [SysProcessView] = []
    @State private var error: String?
    @State private var updated: String?
    @State private var paused = false
    @State private var search = ""
    @State private var sort = [KeyPathComparator(\SysProcessView.cpuSort, order: .reverse)]

    private var shown: [SysProcessView] {
        rows.filter { matches(search, $0.name, $0.user, String($0.pid)) }.sorted(using: sort)
    }

    var body: some View {
        VStack(spacing: 0) {
            SystemHeader(title: "Processes", system: system, active: active, count: shown.count, status: updated.map { "Updated \($0)" }, error: error,
                         paused: $paused, search: $search, refresh: { Task { await load() } }, openTerminal: openTerminal) {}
            if system.os() == "windows" {
            Table(shown, sortOrder: $sort) {
                TableColumn("Name", value: \.name) { Text($0.name).lineLimit(1).textSelection(.enabled) }
                TableColumn("PID", value: \.pid) { Text(String($0.pid)).font(DS.Font.style(.body, design: .monospaced)).frame(maxWidth: .infinity, alignment: .trailing) }.width(min: 50, ideal: 70)
                TableColumn(system.os() == "windows" ? "CPU time" : "CPU", value: \.cpuSort) { p in
                    Text(p.cpuPercent.map { String(format: "%.1f %%", $0) } ?? p.cpuSeconds.map { String(format: "%.0f s", $0) } ?? "–")
                        .monospacedDigit().frame(maxWidth: .infinity, alignment: .trailing)
                }.width(min: 60, ideal: 80)
                TableColumn("Memory", value: \.memBytes) {
                    Text(ByteCountFormatter.string(fromByteCount: Int64($0.memBytes), countStyle: .memory)).monospacedDigit().frame(maxWidth: .infinity, alignment: .trailing)
                }.width(min: 60, ideal: 90)
                TableColumn("User", value: \.user) { Text($0.user).lineLimit(1) }.width(min: 80, ideal: 160)
            }
            } else {
                // U94: ps's own order (PID USER %CPU RSS COMMAND), as Windows.
                Table(shown, sortOrder: $sort) {
                    TableColumn("PID", value: \.pid) { Text(String($0.pid)).monospacedDigit().frame(maxWidth: .infinity, alignment: .trailing) }.width(min: 50, ideal: 70)
                    TableColumn("User", value: \.user) { Text($0.user).lineLimit(1) }.width(min: 70, ideal: 120)
                    TableColumn("CPU", value: \.cpuSort) { p in
                        Text(p.cpuPercent.map { String(format: "%.1f %%", $0) } ?? "–").monospacedDigit().frame(maxWidth: .infinity, alignment: .trailing)
                    }.width(min: 60, ideal: 80)
                    TableColumn("Mem", value: \.memBytes) {
                        Text(ByteCountFormatter.string(fromByteCount: Int64($0.memBytes), countStyle: .memory)).monospacedDigit().frame(maxWidth: .infinity, alignment: .trailing)
                    }.width(min: 60, ideal: 90)
                    TableColumn("Command", value: \.name) { Text($0.name).lineLimit(1).textSelection(.enabled).help($0.name) }
                }
            }
        }
        .modifier(Poller(polling: polling, paused: paused, interval: Poll.processes) { await load() })
    }

    private func load() async {
        let system = system
        let result = await Task.detached { Result { try system.processes() } }.value
        switch result {
        case .success(let r): rows = r; error = nil; updated = clock()
        case .failure(let e): error = SystemViewState.message(system, e)
        }
        SystemViewProbe.record(system, rows: shown.count, sample: shown.prefix(40).map { "\($0.pid):\($0.name)" }.joined(separator: " "), error: error)
    }
}

private struct EventRowItem: Identifiable {
    let id: Int
    let event: SysEventView
    var time: String { event.time }
    var level: String { event.level }
    var levelRank: Int { levelKind(event.level).rawValue }
    var source: String { event.source }
    var eventId: Int { Int(event.eventId) ?? -1 }
    var message: String { event.message }
}

/// Windows LevelDisplayName or a journald priority, folded to error, warning or info.
private enum LevelKind: Int { case error, warning, info }
private func levelKind(_ l: String) -> LevelKind {
    switch l.lowercased() {
    case "emerg", "alert", "crit", "critical", "err", "error": .error
    case "warning", "warn": .warning
    default: .info
    }
}

private func statusColour(_ state: String) -> Color {
    switch state.lowercased() {
    case "running", "active": .green
    case "failed": .red
    case "stopped", "inactive", "dead", "exited": .secondary
    default: .orange
    }
}

/// ISO UTC from the core in local time to the second.
private func eventTime(_ iso: String) -> String {
    if let d = try? Date(iso, strategy: .iso8601.year().month().day().time(includingFractionalSeconds: true)) {
        return d.formatted(.dateTime.year().month(.twoDigits).day(.twoDigits).hour(.twoDigits(amPM: .omitted)).minute(.twoDigits).second(.twoDigits))
    }
    return String(iso.replacingOccurrences(of: "T", with: " ").prefix(19))
}

private func oneLine(_ s: String) -> String {
    s.split(whereSeparator: \.isNewline).map { $0.trimmingCharacters(in: .whitespaces) }.filter { !$0.isEmpty }.joined(separator: " ")
}

private let linuxPriorities = ["emerg", "alert", "crit", "err", "warning", "notice", "info", "debug"]
private let windowsLevels = ["Critical", "Error", "Warning", "Information", "Verbose"]

private struct EventsList: View {
    let system: SystemView
    /// The selected tab: only it owns ⌘R and ⌥⌘T (every tab stays mounted).
    let active: Bool
    let polling: Bool
    let openTerminal: () -> Void
    @State private var events: [EventRowItem] = []
    @State private var next = 0
    @State private var error: String?
    @State private var paused = false
    @State private var search = ""
    @State private var unit = ""
    @State private var appliedUnit = ""
    @State private var priority = -1
    @State private var log = "System"
    @State private var level = 0
    @State private var follow = true
    @State private var selected: Set<Int> = []
    @State private var sort = [KeyPathComparator(\EventRowItem.id)]
    @State private var snippetStatus: (message: String, isError: Bool)?
    private let limit = Int(sysViewLimits().maxEventsKept)

    private var isWindows: Bool { system.os() == "windows" }

    private var filter: SysEventFilter {
        isWindows
            ? SysEventFilter(unit: nil, priority: nil, log: log, level: level > 0 ? UInt8(level) : nil)
            : SysEventFilter(unit: appliedUnit.isEmpty ? nil : appliedUnit, priority: priority >= 0 ? UInt8(priority) : nil, log: nil, level: nil)
    }

    private var shown: [EventRowItem] {
        events.filter { matches(search, $0.event.message, $0.event.source, $0.event.level, $0.event.eventId) }.sorted(using: sort)
    }

    var body: some View {
        VStack(spacing: 0) {
            SystemHeader(title: isWindows ? "Event Log" : "Journal", system: system, active: active, count: shown.count,
                         status: polling && !paused ? "Live" : "Paused", error: error,
                         paused: $paused, search: $search, refresh: { Task { await load() } }, openTerminal: openTerminal) {
                if isWindows {
                    Picker("Log", selection: $log) { ForEach(sysWindowsLogs, id: \.self) { Text($0) } }.frame(width: 150)
                    Picker("Level", selection: $level) {
                        Text("All levels").tag(0)
                        ForEach(windowsLevels.indices, id: \.self) { Text("\(windowsLevels[$0]) and worse").tag($0 + 1) }
                    }.frame(width: 190)
                } else {
                    TextField("Unit", text: $unit, prompt: Text("all units")).textFieldStyle(.roundedBorder).frame(width: 140)
                        .onSubmit { appliedUnit = unit.trimmingCharacters(in: .whitespaces) }
                    Picker("Priority", selection: $priority) {
                        Text("All priorities").tag(-1)
                        ForEach(linuxPriorities.indices, id: \.self) { Text("\(linuxPriorities[$0]) and worse").tag($0) }
                    }.frame(width: 190)
                }
                Toggle("Follow", isOn: $follow).toggleStyle(.checkbox).fixedSize().help("Keep the newest event in view")
                Button("Save Snippet…", systemImage: "square.and.arrow.down") { saveSnippet(selectedOrVisible) }
                    .disabled(shown.isEmpty)
                    .quietIcon("Save the selected events, or all shown events, to a text file")
            }
            if let snippetStatus {
                Text(snippetStatus.message).font(DS.Font.caption).foregroundStyle(snippetStatus.isError ? .red : .secondary)
                    .frame(maxWidth: .infinity, alignment: .leading).padding(.horizontal, DS.Space.m).padding(.vertical, DS.Space.xs)
                    .accessibilityIdentifier("log-snippet-status")
            }
            ScrollViewReader { proxy in
                Table(shown, selection: $selected, sortOrder: $sort) {
                    TableColumn("Time", value: \.id) { Text(eventTime($0.time)).monospacedDigit().foregroundStyle(.secondary) }.width(min: 110, ideal: 150)
                    TableColumn("Level", value: \.levelRank) { e in
                        HStack(spacing: DS.Space.xs) {
                            Image(systemName: levelGlyph(e.level)).foregroundStyle(levelColour(e.level)).accessibilityHidden(true)
                            Text(e.level).lineLimit(1)
                        }
                    }.width(min: 70, ideal: 110)
                    TableColumn("Source", value: \.source) { Text($0.source).lineLimit(1).help($0.source) }.width(min: 80, ideal: 180)
                    TableColumn("Event ID", value: \.eventId) { Text($0.event.eventId).font(DS.Font.style(.body, design: .monospaced)) }.width(min: 50, ideal: 70)
                        .defaultVisibility(isWindows ? .visible : .hidden)
                    TableColumn("Message", value: \.message) { Text(oneLine($0.message)).lineLimit(1) }
                }
                .accessibilityIdentifier("sysview-events")
                .contextMenu(forSelectionType: Int.self) { ids in
                    Button(ids.count > 1 ? "Copy \(ids.count) Lines" : "Copy Line") { LogSnippet.copy(lines(ids)) }
                        .disabled(ids.isEmpty)
                    Button("Copy All Shown") { LogSnippet.copy(lines(nil)) }
                    Divider()
                    Button("Save Snippet…") { saveSnippet(ids.isEmpty ? lines(nil) : lines(ids)) }
                }
                .onCopyCommand { selected.isEmpty ? [] : [NSItemProvider(object: cleanLogSnippet(text: lines(selected).joined(separator: "\n"), stripAnsi: true) as NSString)] }
                .onChange(of: next) {
                    if follow, let last = shown.last { proxy.scrollTo(last.id, anchor: .bottom) }
                }
            }
            EventDetail(event: selected.count == 1 ? shown.first { selected.contains($0.id) }?.event : nil)
        }
        // A new filter starts the tail again from the newest events (the core resets its cursor).
        .onChange(of: log) { restart() }
        .onChange(of: level) { restart() }
        .onChange(of: priority) { restart() }
        .onChange(of: appliedUnit) { restart() }
        .modifier(Poller(polling: polling, paused: paused, interval: Poll.events) { await load() })
        .onReceive(NotificationCenter.default.publisher(for: .logCopyVisible)) { _ in if active { LogSnippet.copy(lines(nil)) } }
        .onReceive(NotificationCenter.default.publisher(for: .logSaveSnippet)) { _ in if active { saveSnippet(selectedOrVisible) } }
    }

    /// One plain line per event, as it is shown: time, level, source, message.
    private func lines(_ ids: Set<Int>?) -> [String] {
        shown.filter { ids?.contains($0.id) ?? true }.map { e in
            "\(e.event.time.replacingOccurrences(of: "T", with: " ").prefix(23))  \(e.event.level)  \(e.event.source)  \(e.event.message)"
        }
    }

    private var selectedOrVisible: [String] { lines(selected.isEmpty ? nil : selected) }

    private func saveSnippet(_ text: [String]) {
        let title = isWindows ? "Event Log \(log)" : "Journal"
        if let r = LogSnippet.save(text, name: title, header: LogSnippet.header(title)) { snippetStatus = r }
    }

    private func levelColour(_ l: String) -> Color {
        switch levelKind(l) { case .error: .red; case .warning: .orange; case .info: .secondary }
    }

    private func levelGlyph(_ l: String) -> String {
        switch levelKind(l) { case .error: "xmark.octagon.fill"; case .warning: "exclamationmark.triangle.fill"; case .info: "info.circle" }
    }

    private func restart() {
        events = []
        Task { await load() }
    }

    private func load() async {
        let system = system, filter = filter
        let result = await Task.detached { Result { try system.tail(filter: filter) } }.value
        switch result {
        case .success(let new):
            error = nil
            events.append(contentsOf: new.enumerated().map { EventRowItem(id: next + $0.offset, event: $0.element) })
            next += new.count
            if events.count > limit { events.removeFirst(events.count - limit) }
        case .failure(let e):
            error = SystemViewState.message(system, e)
        }
        SystemViewProbe.record(system, rows: shown.count, sample: shown.suffix(20).map { "[\($0.event.level) \($0.event.source)] \($0.event.message)" }.joined(separator: " | "), error: error)
    }
}

private let sysWindowsLogs = ["System", "Application", "Security", "Setup"]

/// The selected event's full message under the table, selectable; a hint until one row is chosen.
private struct EventDetail: View {
    let event: SysEventView?

    var body: some View {
        Divider()
        VStack(alignment: .leading, spacing: DS.Space.xs) {
            if let event {
                Text([event.level, event.source, event.eventId.isEmpty ? nil : "ID \(event.eventId)", eventTime(event.time)].compactMap { $0 }.joined(separator: " · "))
                    .font(DS.Font.caption).foregroundStyle(.secondary)
                ScrollView {
                    Text(event.message.trimmingCharacters(in: .whitespacesAndNewlines)).textSelection(.enabled)
                        .frame(maxWidth: .infinity, alignment: .leading)
                }
                .frame(maxHeight: 160)
            } else {
                Text("Select an event to see its message.").foregroundStyle(.tertiary)
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .padding(.horizontal, DS.Space.m)
        .padding(.vertical, DS.Space.s)
        .accessibilityIdentifier("sysview-event-detail")
    }
}

/// B9 review: a view whose connection is gone (its terminal closed or reconnected) says so plainly
/// instead of showing an SSH error from a dead view.
enum SystemViewState {
    static let closed = "Session closed. Reopen this view to connect again."
    static func message(_ system: SystemView, _ e: Error) -> String {
        system.isClosed() ? closed : "\(e)"
    }
}
