import SwiftUI
import BastionCore

/// The Application section (Tasks, Triggers) pinned under the library, above Credentials (owner 2026-11-27): it used to
/// sit in the middle of the library outline. Like Credentials it folds from its heading; its heading menu closes it and
/// View › Show or Hide Application Section brings it back. Native Windows draws the same section (MainWindow.ApplicationPane.cs).
struct ApplicationSection: View {
    @Environment(LibraryModel.self) private var model
    @Environment(AppRouter.self) private var router
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    /// For the task rows' menu (Run on the selected connection, Run on…, Edit…), the one the outline's task rows had.
    let commands: Commands
    let sel: LibrarySelection
    /// V13-TREE-150: the most the rows may take (nil: all of them); past it they scroll (LibrarySidebar, SidebarFit).
    var bodyCap: CGFloat? = nil
    /// Reports the header's and the rows' natural heights for the split.
    var report: (SidebarSectionSize) -> Void = { _ in }
    @State private var size = SidebarSectionSize()
    @AppStorage("sidebar.application.expanded") private var expanded = true
    @AppStorage("sidebar.application.tasks-expanded") private var tasksExpanded = false
    @AppStorage(ApplicationSection.shownKey) private var shown = true

    static let shownKey = "sidebar.application.shown"

    var body: some View {
        if shown {
            VStack(spacing: 0) {
                VStack(spacing: 0) { Divider(); header }
                    .background(SizeReporter { s in update { $0.header = s.height } })
                    .background { if TestHooks.isScripted { DriverFrame(name: "application-header") } }
                if expanded {
                    rowsArea(cap: bodyCap).transition(reduceMotion ? .opacity : .move(edge: .bottom).combined(with: .opacity))
                }
            }
            .clipped()
            .onChange(of: expanded, initial: true) { _, open in if !open { update { $0.body = 0 } } }
            .background { if TestHooks.isScripted { DriverFrame(name: "application-section") } }
            .accessibilityElement(children: .contain)
            .accessibilityLabel("Application section")
        }
    }

    private var header: some View {
        HStack(spacing: DS.Space.xs) {
            Button { withAnimation(DS.Motion.spring(reduced: reduceMotion)) { expanded.toggle() } } label: {
                Label("Application", systemImage: expanded ? "chevron.down" : "chevron.right")
                    .font(DS.Font.subheadline.weight(.semibold))
                    .foregroundStyle(.secondary)
            }
            .buttonStyle(.plain)
            Spacer()
        }
        .padding(.horizontal, DS.Space.s)
        // V13-SECTION-HEADER (parity with Windows): a section header is as tall as a Library outline row, never under
        // the 24 pt hit target (the Credentials "+").
        .frame(height: DS.Size.sectionHeader)
        .contentShape(Rectangle())
        .contextMenu {
            Button("Open Tasks") { router.open("tasks-page") }
            Button("Open Triggers…") { router.open("triggers") }
            Divider()
            Button("Hide Application Section") { shown = false }
        }
    }

    /// The rows at their natural height, or scrolling inside the cap when they do not fit (never below one row).
    @ViewBuilder private func rowsArea(cap: CGFloat?) -> some View {
        let measured = rows.background(SizeReporter { s in
            let count = CGFloat(2 + (tasksExpanded ? model.tasks.count : 0))
            update { $0.body = s.height; $0.row = s.height / count }
        })
        if let cap, size.body > 0, cap < size.body {
            ScrollView(.vertical) { measured }.frame(height: max(cap, size.row))
        } else {
            measured
        }
    }

    private func update(_ change: (inout SidebarSectionSize) -> Void) {
        var next = size
        change(&next)
        guard next != size else { return }
        size = next
        report(next)
    }

    private var rows: some View {
        VStack(alignment: .leading, spacing: 0) {
            row(title: "Tasks", icon: .tasks, disclosure: true, help: "Tasks: checks and commands to run against a connection") {
                router.open("tasks-page")
            }
            if tasksExpanded {
                ForEach(model.tasks, id: \.id) { task in
                    taskRow(task)
                }
            }
            row(title: "Triggers", icon: .triggers, disclosure: false, help: "Triggers: rules that run on terminal output") {
                router.open("triggers")
            }
        }
        .padding(.bottom, DS.Space.xxs)
    }

    private func row(title: String, icon: AppIcons, disclosure: Bool, help: String, open: @escaping () -> Void) -> some View {
        HStack(spacing: DS.Space.xs) {
            if disclosure {
                Button { tasksExpanded.toggle() } label: {
                    Image(systemName: tasksExpanded ? "chevron.down" : "chevron.right").font(.caption2).frame(width: 12)
                }
                .buttonStyle(.plain)
                .foregroundStyle(.secondary)
                .accessibilityLabel(tasksExpanded ? "Collapse Tasks" : "Expand Tasks")
            } else {
                Color.clear.frame(width: 12, height: 1)
            }
            Button(action: open) {
                HStack(spacing: DS.Space.xs) {
                    // A SwiftUI symbol in the secondary style: the AppKit image drawn through Image(nsImage:) came out
                    // almost invisible in this row (parity audit row 8).
                    Image(systemName: icon.rawValue).font(.system(size: 14)).foregroundStyle(.secondary)
                        .accessibilityLabel(icon.label)
                    Text(title).frame(maxWidth: .infinity, alignment: .leading)
                }
                .contentShape(Rectangle())
            }
            .buttonStyle(.plain)
            .help(help)
        }
        .padding(.horizontal, DS.Space.s)
        .frame(minHeight: 24)
        .background { if TestHooks.isScripted && title == "Tasks" { DriverFrame(name: "application-first-row") } }
        .accessibilityIdentifier("application-\(title.lowercased())")
    }

    private func taskRow(_ task: TaskView) -> some View {
        Button { router.open("tasks-page") } label: {
            HStack(spacing: DS.Space.xs) {
                Image(systemName: task.builtin ? "bolt.horizontal" : "terminal").foregroundStyle(.secondary)
                Text(task.name).lineLimit(1).truncationMode(.tail)
                Spacer(minLength: 0)
            }
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .background(TaskMenuHost(task: task, connectionId: sel.isConnection ? sel.id : nil, commands: commands))
        .padding(.leading, DS.Space.s + 12 + DS.Space.xs + 18)
        .padding(.trailing, DS.Space.s)
        .frame(minHeight: 24)
        .help("Task \(task.name): opens the Tasks page; right-click to run or edit it")
        .accessibilityIdentifier("application-task-\(task.name)")
    }
}

/// A right-click on a task row shows the task menu the library outline's task rows had (TaskMenus.fillTaskMenu).
private struct TaskMenuHost: NSViewRepresentable {
    let task: TaskView
    let connectionId: String?
    let commands: Commands

    func makeNSView(context: Context) -> MenuView { MenuView() }

    func updateNSView(_ view: MenuView, context: Context) {
        view.fill = { [task, connectionId, commands] menu in
            TaskMenus.fillTaskMenu(menu, task: task, connectionId: connectionId, commands: commands)
        }
    }

    final class MenuView: NSView {
        var fill: ((NSMenu) -> Void)?
        override func menu(for event: NSEvent) -> NSMenu? {
            let menu = NSMenu()
            fill?(menu)
            return menu.items.isEmpty ? nil : menu
        }
    }
}
