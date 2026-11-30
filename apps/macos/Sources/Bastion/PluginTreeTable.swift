import AppKit
import SwiftUI

/// A plugin tree with columns drawn as a table (WIT `tree`: "With columns it is a tree table"; the first column is the
/// item's label, `cells` fill the rest), and the sortable header shared with `PluginTable`. Before this a tree drew
/// its labels only: Docker's containers showed bare names and PostgreSQL's plan lost its cost and time columns
/// (DOCKER-REDESIGN). A header click sends `sorted` (column, ascending); the plugin sorts and sends the node again,
/// which reloads it.
struct PluginSortHeader: View {
    @ObservedObject var model: PluginViewModel
    let node: Int
    let columns: [[String: Any]]
    @Binding var sort: (column: Int, ascending: Bool)?
    /// Each column's width (the last one takes the rest) and which are numbers (right-aligned), as the grid (#1578).
    var widths: [CGFloat] = []
    var numeric: [Bool] = []

    var body: some View {
        HStack(spacing: 0) {
            ForEach(Array(columns.enumerated()), id: \.offset) { i, c in
                let title = c["title"] as? String ?? ""
                Group {
                    if c["sortable"] as? Bool ?? false {
                        Button {
                            let ascending = !(sort?.column == i && sort?.ascending == true)
                            sort = (i, ascending)
                            model.input(node: node, ["kind": "sorted", "column": i, "ascending": ascending])
                        } label: {
                            HStack(spacing: 4) {
                                Text(title).bold().lineLimit(1)
                                if sort?.column == i {
                                    Image(systemName: sort?.ascending == true ? "chevron.up" : "chevron.down").font(.caption2)
                                }
                            }
                            .contentShape(Rectangle())
                        }
                        .buttonStyle(.plain)
                        .help("Sort by \(title)")
                        .accessibilityIdentifier("plugin-sort-\(node)-\(i)")
                    } else {
                        Text(title).bold().lineLimit(1)
                    }
                }
                .font(.system(size: NSFont.smallSystemFontSize, weight: .semibold))
                .padding(.horizontal, PluginTreeTable.cellInset)
                .modifier(PluginTreeTable.Width(width: i < widths.count && i < columns.count - 1 ? widths[i] : nil,
                                                alignment: i < numeric.count && numeric[i] ? .trailing : .leading))
            }
        }
        .padding(.horizontal, PluginTreeTable.rowInset + PluginTreeTable.listMargin)
        .frame(height: 24)
    }
}

struct PluginTreeTable: View {
    @ObservedObject var model: PluginViewModel
    let node: Int
    let columns: [[String: Any]]
    @State private var open = Set<String>()
    @State private var selection: String?
    @State private var sort: (column: Int, ascending: Bool)?
    /// The pane's width, so the columns can give way to fit it.
    @State private var paneWidth: CGFloat = 0

    /// The room inside a cell and at a row's ends (the List's own inset), and the label's indent per level and disclosure.
    static let cellInset: CGFloat = 4, rowInset: CGFloat = 6, indent: CGFloat = 16, disclosure: CGFloat = 16
    /// The plain List draws each row's content this far in from its edges (AppKit's table cell margin, measured on the
    /// #1608 shots); the header is inset as much, so titles sit over their values.
    static let listMargin: CGFloat = 8

    /// An item's cells as values, as the table's rows are decoded (WIT cells arrive as {kind, value}).
    static func cells(_ item: [String: Any]) -> [Any?] {
        ((item["cells"] as? [Any]) ?? []).map { c in (c as? [String: Any]).flatMap { $0["kind"] != nil ? PluginViewModel.cell($0) : $0 } ?? (c is NSNull ? nil : c) }
    }

    /// A flat list (no item has children): labels draw without the tree's indent and disclosure room (#1608).
    private static func isFlat(_ rows: [Line]) -> Bool {
        rows.allSatisfy { $0.depth == 0 && !($0.item["has-children"] as? Bool ?? false) }
    }

    /// Widths that fit `available`: while the columns are wider, the widest column other than the last (long text such
    /// as Ports or Image) gives up width, down to the grid's minimum, so the short columns and the last keep theirs
    /// (#1608: Memory was cut at 1280). As Windows' PluginTableFit.ShrinkToFit.
    static func shrinkToFit(_ widths: [CGFloat], _ available: CGFloat) -> [CGFloat] {
        var w = widths
        var over = w.reduce(0, +) - available
        while over > 0.5, w.count > 1 {
            let head = Array(w.indices.dropLast())
            guard let widest = head.max(by: { w[$0] < w[$1] }), w[widest] > PluginGrid.minWidth else { break }
            let next = head.filter { $0 != widest }.map { w[$0] }.max() ?? PluginGrid.minWidth
            var cut = min(over, w[widest] - max(PluginGrid.minWidth, min(next, w[widest] - 1)))
            if cut <= 0 { cut = min(over, w[widest] - PluginGrid.minWidth) }
            w[widest] -= cut
            over -= cut
        }
        return w
    }

    /// A fixed width (or the rest, for the last column) with the column's alignment.
    struct Width: ViewModifier {
        let width: CGFloat?, alignment: Alignment
        func body(content: Content) -> some View {
            if let width { content.frame(width: width, alignment: alignment) } else { content.frame(maxWidth: .infinity, alignment: alignment) }
        }
    }

    /// Column widths as the grid fits them (header and sampled values, capped), the label column with room for the
    /// deepest indent and the disclosure.
    private func fit(_ rows: [Line]) -> (widths: [CGFloat], numeric: [Bool]) {
        let cells = rows.map { PluginTreeTable.cells($0.item) }
        let numeric = [false] + PluginCellView.numericColumns(max(columns.count - 1, 0), cells)
        let font = NSFont.monospacedDigitSystemFont(ofSize: NSFont.systemFontSize, weight: .regular)
        let header = NSFont.systemFont(ofSize: NSFont.smallSystemFontSize, weight: .semibold)
        let deepest = Self.isFlat(rows) ? 0 : CGFloat(rows.map(\.depth).max() ?? 0) * Self.indent + Self.disclosure + 4
        let widths = columns.enumerated().map { i, c -> CGFloat in
            let title = c["title"] as? String ?? ""
            if i == 0 {
                return PluginGrid.fit(title: title, values: rows.prefix(PluginGrid.sampleRows).map { $0.item["label"] }, font: font, headerFont: header) + deepest
            }
            return PluginGrid.fit(title: title, values: cells.prefix(PluginGrid.sampleRows).map { i - 1 < $0.count ? $0[i - 1] : nil }, font: font, headerFont: header)
        }
        return (widths, numeric)
    }

    private struct Line: Identifiable {
        let item: [String: Any], depth: Int
        var id: String { item["key"] as? String ?? "" }
    }

    /// The items shown now: each level in the plugin's order, an open item's children under it.
    private func lines(parent: String?, depth: Int) -> [Line] {
        let items = model.children[PluginViewModel.childKey(node, parent)] ?? []
        return items.flatMap { item -> [Line] in
            let key = item["key"] as? String ?? ""
            let more = (item["has-children"] as? Bool ?? false) && open.contains(key) ? lines(parent: key, depth: depth + 1) : []
            return [Line(item: item, depth: depth)] + more
        }
    }

    private func item(_ key: String?) -> [String: Any]? {
        guard let key else { return nil }
        return model.children.values.lazy.flatMap { $0 }.first { $0["key"] as? String == key }
    }

    var body: some View {
        let rows = lines(parent: nil, depth: 0)
        let root = model.children[PluginViewModel.childKey(node, nil)]
        let natural = fit(rows)
        let fitted = (widths: paneWidth > 0 ? Self.shrinkToFit(natural.widths, paneWidth - 2 * (Self.rowInset + Self.listMargin)) : natural.widths,
                      numeric: natural.numeric)
        let flat = Self.isFlat(rows)
        VStack(alignment: .leading, spacing: 0) {
            PluginSortHeader(model: model, node: node, columns: columns, sort: $sort, widths: fitted.widths, numeric: fitted.numeric)
            Divider()
            List(rows, selection: $selection) { line in
                row(line, fitted.widths, fitted.numeric, flat: flat).tag(line.id)
                    .padding(.horizontal, Self.rowInset)
                    .listRowInsets(EdgeInsets())
            }
            // No alternating stripes: they ran on below the last row, as the grid had them before #1610 (U111).
            .listStyle(.plain)
            .contextMenu(forSelectionType: String.self) { keys in
                let key = keys.first ?? ""
                let menu = (item(key)?["menu"] as? [[String: Any]]) ?? []
                ForEach(Array(menu.enumerated()), id: \.offset) { _, m in
                    Button(m["title"] as? String ?? "") {
                        model.input(node: node, ["kind": "menu", "key": key, "item": m["id"] as? String ?? ""])
                    }
                }
            } primaryAction: { keys in
                // Double-click or Return: the item's `open` action when it has one (API 1.3).
                guard let key = keys.first, let menu = item(key)?["menu"] as? [[String: Any]], menu.contains(where: { $0["id"] as? String == "open" }) else { return }
                model.input(node: node, ["kind": "menu", "key": key, "item": "open"])
            }
            .accessibilityIdentifier("plugin-treetable-\(node)")
            if root?.isEmpty == true {
                Text("Nothing to show.").foregroundStyle(.secondary).padding(.horizontal, 6)
                    .accessibilityIdentifier("plugin-table-empty-\(node)")
            }
        }
        // Wider than the pane, the columns clip at the right edge rather than pushing the whole view left.
        .frame(minWidth: 0, maxWidth: .infinity, alignment: .leading)
        .clipped()
        .background(GeometryReader { g in
            Color.clear
                .onAppear { paneWidth = g.size.width }
                .onChange(of: g.size.width) { _, w in paneWidth = w }
        })
        .onAppear { if root == nil { model.askChildren(node: node, parent: nil) } }
        .onChange(of: selection) { _, key in if let key, !key.isEmpty, key != model.treeSelection[node] { model.selectTreeItem(node: node, key: key) } }
        // A selection made elsewhere (a test driver, a reload) shows on the row.
        .onChange(of: model.treeSelection[node]) { _, key in if key != selection { selection = key } }
        .onAppear { if selection == nil { selection = model.treeSelection[node] } }
    }

    @ViewBuilder private func row(_ line: Line, _ widths: [CGFloat], _ numeric: [Bool], flat: Bool) -> some View {
        let key = line.id
        let cells = PluginTreeTable.cells(line.item)
        let dimmed = cells.contains { ($0 as? [String: Any])?["tone"] as? String == "off" }
        HStack(spacing: 0) {
            HStack(spacing: 4) {
                if !flat { Color.clear.frame(width: CGFloat(line.depth) * Self.indent, height: 1) }
                if flat {
                    EmptyView()
                } else if line.item["has-children"] as? Bool ?? false {
                    Button {
                        if open.contains(key) { open.remove(key) } else {
                            open.insert(key)
                            if model.children[PluginViewModel.childKey(node, key)] == nil { model.askChildren(node: node, parent: key) }
                        }
                    } label: {
                        Image(systemName: open.contains(key) ? "chevron.down" : "chevron.right").frame(width: 16, height: 16).contentShape(Rectangle())
                    }
                    .buttonStyle(.plain)
                    .accessibilityLabel(open.contains(key) ? "Collapse" : "Expand")
                } else {
                    Color.clear.frame(width: 16, height: 1)
                }
                Text(line.item["label"] as? String ?? key).lineLimit(1)
            }
            .padding(.horizontal, Self.cellInset)
            .modifier(Width(width: widths.first.flatMap { columns.count > 1 ? $0 : nil }, alignment: .leading))
            ForEach(Array(cells.prefix(max(columns.count - 1, 0)).enumerated()), id: \.offset) { j, c in
                let i = j + 1
                let text = PluginCellView.text(c)
                PluginCellView(value: c).lineLimit(1).monospacedDigit()
                    .help(text.count > PluginGrid.tooltipChars ? text : "")
                    .padding(.horizontal, Self.cellInset)
                    .modifier(Width(width: i < widths.count && i < columns.count - 1 ? widths[i] : nil,
                                    alignment: i < numeric.count && numeric[i] ? .trailing : .leading))
            }
        }
        .frame(minHeight: 22)
        .opacity(dimmed ? 0.5 : 1)
        .accessibilityElement(children: .combine)
    }
}
