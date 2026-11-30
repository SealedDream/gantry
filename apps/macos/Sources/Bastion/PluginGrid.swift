import AppKit
import SwiftUI

/// A plugin table drawn by AppKit's NSTableView (#1578): SwiftUI's Table split spare width evenly, so a
/// one-digit id column took half the grid. Here each column is as wide as its header and sampled values (capped),
/// the last column takes the rest, numbers are right-aligned under right-aligned headers in tabular digits, rows
/// alternate, columns have rules, headers sort when the plugin marks the column sortable, and columns resize.
struct PluginGrid: NSViewRepresentable {
    let node: Int
    let columns: [[String: Any]]
    let rows: [[Any?]]
    /// The model's selection: drawn with the native highlight, also when the UI driver or a reload sets it.
    var selected: Set<Int> = []
    let onSelect: (Set<Int>) -> Void
    let onSort: (Int, Bool) -> Void

    /// Rows read to size a column, the room around a value, and the width limits.
    static let sampleRows = 200
    static let padding: CGFloat = 16
    static let minWidth: CGFloat = 40
    /// A long text column (Ports, Command) stops here with an ellipsis and its value in a tooltip, so the short columns
    /// after it stay on screen (#1608).
    static let maxWidth: CGFloat = 240
    /// Values longer than this get a tooltip with the whole text.
    static let tooltipChars = 24

    func makeCoordinator() -> Coordinator { Coordinator() }

    func makeNSView(context: Context) -> NSScrollView {
        let table = NSTableView()
        table.usesAlternatingRowBackgroundColors = false  // U111: no stripes or grid past the last row
        table.gridStyleMask = []
        table.allowsMultipleSelection = true
        table.allowsColumnResizing = true
        table.allowsColumnReordering = false
        table.columnAutoresizingStyle = .lastColumnOnlyAutoresizingStyle
        table.style = .fullWidth
        table.rowSizeStyle = .default
        table.dataSource = context.coordinator
        table.delegate = context.coordinator
        table.setAccessibilityIdentifier("plugin-table-\(node)")
        let scroll = NSScrollView()
        scroll.documentView = table
        scroll.hasVerticalScroller = true
        scroll.hasHorizontalScroller = true
        scroll.autohidesScrollers = true
        scroll.borderType = .bezelBorder
        context.coordinator.table = table
        // The last column takes the rest whenever the grid's width changes (window or split resize).
        scroll.contentView.postsFrameChangedNotifications = true
        context.coordinator.frameObserver = NotificationCenter.default.addObserver(
            forName: NSView.frameDidChangeNotification, object: scroll.contentView, queue: .main) { [weak table] _ in
            table?.sizeLastColumnToFit()
        }
        return scroll
    }

    func updateNSView(_ scroll: NSScrollView, context: Context) {
        let c = context.coordinator
        c.parent = self
        guard let table = c.table else { return }
        let titles = columns.map { $0["title"] as? String ?? "" }
        let numeric = PluginCellView.numericColumns(titles.count, rows)
        if titles != c.titles || numeric != c.numeric {
            c.titles = titles
            c.numeric = numeric
            c.userResized = false
            rebuild(table, titles: titles, numeric: numeric)
            c.fittedRows = rows.count
        } else if rows.count != c.fittedRows, !c.userResized {
            // Rows usually come after the columns: fit again to the values, unless the user has sized a column.
            fitColumns(table, c)
            c.fittedRows = rows.count
        }
        c.rows = rows
        table.reloadData()
        let want = IndexSet(selected.filter { $0 < rows.count })
        if table.selectedRowIndexes != want {
            c.syncing = true
            table.selectRowIndexes(want, byExtendingSelection: false)
            c.syncing = false
        }
        // The last column takes the rest; at rebuild the table may not know its width yet, so this runs each update
        // and after layout.
        table.sizeLastColumnToFit()
        let fitted = c.fittedRows
        DispatchQueue.main.async { [weak scroll] in
            table.sizeLastColumnToFit()
            // Columns wider than the pane scroll sideways, but the overlay scroller stays hidden until a scroll; show it
            // once per fit so the cut-off columns read as "more to the right" (Mac audit U109, 900 pt K8s).
            guard let scroll, fitted != c.flashedFit, table.frame.width > scroll.contentView.bounds.width + 1 else { return }
            c.flashedFit = fitted
            scroll.flashScrollers()
        }
    }

    private func rebuild(_ table: NSTableView, titles: [String], numeric: [Bool]) {
        for col in table.tableColumns { table.removeTableColumn(col) }
        let font = NSFont.monospacedDigitSystemFont(ofSize: NSFont.systemFontSize, weight: .regular)
        let headerFont = NSFont.systemFont(ofSize: NSFont.smallSystemFontSize, weight: .semibold)
        for (i, title) in titles.enumerated() {
            let col = NSTableColumn(identifier: NSUserInterfaceItemIdentifier("\(i)"))
            col.title = title
            col.headerCell.alignment = numeric[i] ? .right : .left
            col.minWidth = Self.minWidth
            col.maxWidth = 10_000
            // The last column also autoresizes, so sizeLastColumnToFit can widen it to the grid's edge.
            col.resizingMask = i == titles.count - 1 ? [.userResizingMask, .autoresizingMask] : .userResizingMask
            if columns[i]["sortable"] as? Bool ?? false {
                col.sortDescriptorPrototype = NSSortDescriptor(key: "\(i)", ascending: true)
            }
            col.width = Self.fit(title: title, values: rows.prefix(Self.sampleRows).map { i < $0.count ? $0[i] : nil },
                                 font: font, headerFont: headerFont)
            table.addTableColumn(col)
        }
        table.sizeLastColumnToFit()
    }

    private func fitColumns(_ table: NSTableView, _ c: Coordinator) {
        let font = NSFont.monospacedDigitSystemFont(ofSize: NSFont.systemFontSize, weight: .regular)
        let headerFont = NSFont.systemFont(ofSize: NSFont.smallSystemFontSize, weight: .semibold)
        c.fitting = true
        for (i, col) in table.tableColumns.enumerated() where i < table.tableColumns.count - 1 {
            col.width = Self.fit(title: col.title, values: rows.prefix(Self.sampleRows).map { i < $0.count ? $0[i] : nil },
                                 font: font, headerFont: headerFont)
        }
        c.fitting = false
        table.sizeLastColumnToFit()
    }

    /// Room a status dot (7 pt and 6 pt spacing) or a meter bar (60 pt and 6 pt) takes beside its text.
    static let dotRoom: CGFloat = 13, meterRoom: CGFloat = 66

    /// A column as wide as its header or its widest sampled value, within the limits.
    static func fit(title: String, values: [Any?], font: NSFont, headerFont: NSFont) -> CGFloat {
        let header = (title as NSString).size(withAttributes: [.font: headerFont]).width + padding + 12
        let widest = values.map { v -> CGFloat in
            let text = (PluginCellView.text(v) as NSString).size(withAttributes: [.font: font]).width
            guard let rec = v as? [String: Any] else { return text }
            if rec["tone"] != nil { return text + dotRoom }
            if rec["fraction"] != nil { return text + meterRoom }
            return text
        }.max() ?? 0
        return min(maxWidth, max(minWidth, max(header, widest + padding)))
    }

    final class Coordinator: NSObject, NSTableViewDataSource, NSTableViewDelegate {
        var parent: PluginGrid?
        weak var table: NSTableView?
        /// Set while the grid applies the model's selection, so that change is not sent back as the user's.
        var syncing = false
        var frameObserver: NSObjectProtocol?
        deinit { if let frameObserver { NotificationCenter.default.removeObserver(frameObserver) } }
        var titles: [String] = []
        /// The row count whose overflow the scrollers were last flashed for.
        var flashedFit: Int?
        var numeric: [Bool] = []
        var rows: [[Any?]] = []
        var fittedRows = 0
        var userResized = false
        var fitting = false

        func tableViewColumnDidResize(_ notification: Notification) {
            // A drag on a header edge (not the fit, not the last column filling) keeps the user's widths.
            guard !fitting, let table, table.headerView?.resizedColumn ?? -1 >= 0 else { return }
            userResized = true
        }

        func numberOfRows(in tableView: NSTableView) -> Int { rows.count }

        func tableView(_ tableView: NSTableView, viewFor tableColumn: NSTableColumn?, row: Int) -> NSView? {
            guard let tableColumn, let i = Int(tableColumn.identifier.rawValue), row < rows.count else { return nil }
            let id = NSUserInterfaceItemIdentifier("plugin-grid-cell")
            // The text sits centred in the row, as the hosted dot and meter cells do (they sat 5 pt lower before).
            let box = (tableView.makeView(withIdentifier: id, owner: nil) as? NSTableCellView) ?? {
                let b = NSTableCellView()
                b.identifier = id
                let f = NSTextField(labelWithString: "")
                f.lineBreakMode = .byTruncatingTail
                f.font = NSFont.monospacedDigitSystemFont(ofSize: NSFont.systemFontSize, weight: .regular)
                f.translatesAutoresizingMaskIntoConstraints = false
                f.setContentCompressionResistancePriority(.defaultLow, for: .horizontal)
                b.addSubview(f)
                b.textField = f
                NSLayoutConstraint.activate([
                    f.leadingAnchor.constraint(equalTo: b.leadingAnchor, constant: 2),
                    f.trailingAnchor.constraint(equalTo: b.trailingAnchor, constant: -2),
                    f.centerYAnchor.constraint(equalTo: b.centerYAnchor),
                ])
                return b
            }()
            guard let field = box.textField else { return box }
            let cells = rows[row]
            let value: Any? = i < cells.count ? cells[i] : nil
            // Status dots and meters (API 1.6 cells): drawn by the SwiftUI cell view the list renderer used, so VM
            // State and pod Status keep their dots (#1578).
            if let rec = value as? [String: Any], rec["tone"] != nil || rec["fraction"] != nil {
                let hostId = NSUserInterfaceItemIdentifier("plugin-grid-rich")
                let host = (tableView.makeView(withIdentifier: hostId, owner: nil) as? NSHostingView<AnyView>) ?? {
                    let h = NSHostingView(rootView: AnyView(EmptyView()))
                    h.identifier = hostId
                    return h
                }()
                host.rootView = AnyView(PluginCellView(value: value).padding(.horizontal, 2)
                    .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .leading).opacity(PluginTone.isDimmed(cells) ? 0.5 : 1))
                host.setAccessibilityLabel(PluginCellView.text(value))
                return host
            }
            field.stringValue = PluginCellView.text(value)
            field.toolTip = field.stringValue.count > PluginGrid.tooltipChars ? field.stringValue : nil
            field.alignment = i < numeric.count && numeric[i] ? .right : .left
            field.textColor = value == nil || value is NSNull ? .secondaryLabelColor : .labelColor
            field.alphaValue = PluginTone.isDimmed(cells) ? 0.5 : 1
            return box
        }

        func tableViewSelectionDidChange(_ notification: Notification) {
            guard let table, !syncing else { return }
            parent?.onSelect(Set(table.selectedRowIndexes))
        }

        func tableView(_ tableView: NSTableView, sortDescriptorsDidChange oldDescriptors: [NSSortDescriptor]) {
            guard let first = tableView.sortDescriptors.first, let key = first.key, let column = Int(key) else { return }
            parent?.onSort(column, first.ascending)
        }
    }
}
