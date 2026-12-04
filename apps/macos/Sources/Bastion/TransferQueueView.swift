import AppKit
import SwiftUI
import BastionCore

/// The transfer list under the file browser: one row per file with progress, speed and ETA, the
/// controls its state allows, inline answers for a conflict, and the "if the file exists" rule.
struct TransferQueueView: View {
    @ObservedObject var runner: TransferQueueRunner
    @State private var expanded = true

    var body: some View {
        VStack(spacing: 0) {
            header
            if expanded {
                Divider()
                List(runner.jobs, id: \.id, selection: $runner.selected) { job in
                    TransferRow(job: job, runner: runner)
                }
                .listStyle(.plain)
                .background(QueueAnchor(runner: runner))
                // P pauses or resumes the selected transfer while this list has focus: an AppKit key
                // monitor, since the list's table takes key-downs before SwiftUI's onKeyPress sees them.
                .onAppear { runner.installKeyMonitor() }
                .onDisappear { runner.removeKeyMonitor() }
                .frame(minHeight: 60, idealHeight: rowsHeight, maxHeight: 180)
            }
        }
    }

    /// A borderless text button's label with a 24 pt tall hit target (layout-fit SMALL).
    static func textTarget(_ title: String) -> some View {
        Text(title).frame(minHeight: DS.Size.minHitTarget).contentShape(Rectangle())
    }

    private var rowsHeight: CGFloat { CGFloat(min(runner.jobs.count, 5)) * 30 + 6 }

    private var header: some View {
        HStack(spacing: 8) {
            Button { expanded.toggle() } label: {
                Image(systemName: expanded ? "chevron.down" : "chevron.right").iconHitTarget()
            }
            .help(expanded ? "Hide transfers" : "Show transfers")
            Text("Transfers").font(DS.Font.callout.weight(.semibold))
            Text(summaryText).font(DS.Font.caption).foregroundStyle(.secondary).monospacedDigit()
            Spacer()
            Picker("If the file exists", selection: $runner.rule) {
                ForEach(TransferQueueRunner.rules, id: \.id) { Text($0.title).tag($0.id) }
            }
            .pickerStyle(.menu)
            .controlSize(.regular) // .small draws a 14 pt pop-up, under the bezel minimum
            .fixedSize()
            .help("What a new transfer does when the target already exists")
            Button { runner.clearFinished() } label: { Self.textTarget("Clear Finished") }
                .disabled(!runner.jobs.contains { TransferRow.finished.contains($0.state) && $0.state != "failed" })
        }
        .buttonStyle(.borderless)
        .controlSize(.small)
        .padding(.horizontal, 10)
        .padding(.vertical, 4)
    }

    private var summaryText: String {
        let s = runner.summary
        var parts: [String] = []
        if s.active > 0 { parts.append("\(s.active) running") }
        if s.queued > 0 { parts.append("\(s.queued) queued") }
        if s.failed > 0 { parts.append("\(s.failed) failed") }
        if s.speed > 0 { parts.append(TransferRow.rate(s.speed)) }
        return parts.isEmpty ? "Idle" : parts.joined(separator: " · ")
    }
}

struct TransferRow: View {
    let job: TransferJobView
    @ObservedObject var runner: TransferQueueRunner

    static let finished: Set<String> = ["done", "skipped", "failed", "cancelled"]

    var body: some View {
        HStack(spacing: 8) {
            Image(systemName: job.direction == "upload" ? "arrow.up" : "arrow.down")
                .foregroundStyle(.secondary).frame(width: 14)
            Text((job.source as NSString).lastPathComponent)
                .lineLimit(1).truncationMode(.middle)
                .frame(minWidth: 80, maxWidth: .infinity, alignment: .leading)
                .help("\(job.source) → \(job.target)")
            status
            controls
        }
        .font(DS.Font.callout)
        .contextMenu {
            Button("Copy Source Path") { copy(job.source) }
            Button("Copy Target Path") { copy(job.target) }
        }
    }

    @ViewBuilder private var status: some View {
        switch job.state {
        case "running":
            ProgressView(value: job.total > 0 ? Double(job.done) / Double(job.total) : 0).frame(width: 90)
            Text(detail).font(DS.Font.caption).foregroundStyle(.secondary).monospacedDigit().frame(width: 110, alignment: .trailing)
        case "conflict":
            Text("Already exists").font(DS.Font.caption).foregroundStyle(.orange)
        case "failed":
            Text(job.error ?? "Failed").font(DS.Font.caption).foregroundStyle(.red).lineLimit(1).truncationMode(.tail)
                .frame(maxWidth: 200, alignment: .trailing).help(job.error ?? "")
        default:
            Text(label).font(DS.Font.caption).foregroundStyle(.secondary)
        }
    }

    @ViewBuilder private var controls: some View {
        HStack(spacing: 4) {
            switch job.state {
            case "conflict":
                Button { runner.answer(job.id, rule: "replace") } label: { TransferQueueView.textTarget("Replace") }
                Button { runner.answer(job.id, rule: "rename") } label: { TransferQueueView.textTarget("Keep Both") }
                Button { runner.answer(job.id, rule: "skip") } label: { TransferQueueView.textTarget("Skip") }
            case "queued", "running":
                icon("pause.fill", "Pause (P)") { runner.pause(job.id) }
                icon("xmark", "Cancel") { runner.cancel(job.id) }
            case "paused":
                icon("play.fill", "Resume (P)") { runner.resume(job.id) }
                icon("xmark", "Cancel") { runner.cancel(job.id) }
            case "failed", "cancelled":
                icon("arrow.clockwise", "Retry") { runner.retry(job.id) }
            default:
                EmptyView()
            }
        }
        .buttonStyle(.borderless)
        .controlSize(.small)
    }

    private func icon(_ name: String, _ help: String, action: @escaping () -> Void) -> some View {
        Button(action: action) { Image(systemName: name).iconHitTarget() }.help(help).accessibilityLabel(help)
    }

    private var label: String {
        switch job.state {
        case "queued": return "Queued"
        case "paused": return "Paused"
        case "done": return Self.bytes(job.total)
        case "skipped": return "Skipped"
        case "cancelling": return "Cancelling…"
        case "cancelled": return "Cancelled"
        default: return job.state.capitalized
        }
    }

    private var detail: String {
        guard job.speed > 0 else { return "\(Self.bytes(job.done)) of \(Self.bytes(job.total))" }
        let eta = job.eta.map { " · \(Self.duration($0))" } ?? ""
        return Self.rate(job.speed) + eta
    }

    static func bytes(_ n: UInt64) -> String { ByteCountFormatter.string(fromByteCount: Int64(n), countStyle: .file) }
    static func rate(_ bps: Double) -> String { bytes(UInt64(bps)) + "/s" }
    static func duration(_ secs: UInt64) -> String {
        secs < 60 ? "\(secs)s" : secs < 3600 ? "\(secs / 60)m \(secs % 60)s" : "\(secs / 3600)h \(secs % 3600 / 60)m"
    }

    private func copy(_ s: String) {
        NSPasteboard.general.clearContents()
        NSPasteboard.general.setString(s, forType: .string)
    }
}

/// An AppKit view behind the queue list, so the runner can tell which table is this list (SwiftUI
/// puts no identifier on the table it makes): the table whose frame overlaps the anchor's.
private struct QueueAnchor: NSViewRepresentable {
    let runner: TransferQueueRunner
    func makeNSView(context: Context) -> NSView { let v = NSView(); runner.anchor = v; return v }
    func updateNSView(_ nsView: NSView, context: Context) { runner.anchor = nsView }
}
