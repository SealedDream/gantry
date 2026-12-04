import AppKit

/// V13-ACTIVITY-ADAPTIVE (Native Mac): the Activity table's column widths come from the measured text (headers and the
/// rows shown), not fixed numbers, so no header or value is cut. When all seven do not fit the table's width, User and
/// Duration are left out; the Started and Connection cells' tooltips still give them, and Export… writes them.
struct ActivityColumns: Hashable {
    /// Natural (minimum) width per column, in table order: Started, Connection, Protocol, Host, User, Duration, Result.
    var widths: [CGFloat]
    var compact: Bool

    /// Connection and Host.
    static let flexible: Set<Int> = [1, 3]
    static let titles = ["Started", "Connection", "Protocol", "Host", "User", "Duration", "Result"]
    /// Cell inset (NSTableView's 3 px each side, rounded up) plus room for the header's sort arrow.
    private static let headerChrome: CGFloat = 26
    private static let cellChrome: CGFloat = 12
    /// The Result cell's status icon and its spacing; a transcript icon adds the same again.
    private static let resultIcon: CGFloat = 20
    /// NSTableView's intercell spacing and the inset style's outer padding, per column and per table.
    private static let columnGap: CGFloat = 17
    private static let tableChrome: CGFloat = 40

    static func width(_ text: String) -> CGFloat {
        ceil((text as NSString).size(withAttributes: [.font: NSFont.systemFont(ofSize: NSFont.systemFontSize)]).width)
    }

    static func startedText(_ r: ActivityRecord) -> String {
        r.startDate.formatted(.dateTime.month(.abbreviated).day().hour().minute())
    }

    /// Natural widths of the rows shown (headers alone when there are none). Measured when the rows change, memoised
    /// by ActivityView; a resize only runs `init(natural:available:)` (review M1).
    static func natural(rows: [ActivityRecord]) -> [CGFloat] {
        var w = titles.map { width($0) + headerChrome }
        let cells: [(ActivityRecord) -> String] = [startedText, \.connectionName, \.protocolLabel, \.target,
                                                    { $0.username ?? "" }, \.durationText, \.resultText]
        for (i, cell) in cells.enumerated() {
            let extra = i == 6 ? resultIcon * 2 : 0
            let measured = Set(rows.map(cell)).map { width($0) + cellChrome + extra }.sorted()
            guard !measured.isEmpty else { continue }
            // Connection and Host trim with a tooltip: they size from the typical (median) value, so one long name
            // neither hides User and Duration nor pushes the table wider than the panel. The others take their widest.
            w[i] = max(w[i], flexible.contains(i) ? measured[measured.count / 2] : measured[measured.count - 1])
        }
        return w
    }

    init(natural: [CGFloat], available: CGFloat) {
        let w = natural.count == Self.titles.count ? natural : Self.titles.map { Self.width($0) + Self.headerChrome }
        widths = w
        let all = w.reduce(0, +) + Self.columnGap * CGFloat(w.count) + Self.tableChrome
        compact = all > available
    }
}
