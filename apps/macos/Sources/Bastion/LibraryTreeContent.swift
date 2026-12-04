import CoreGraphics
import Observation

/// V13-TREE-150: the Library outline's open-row height and row height (LibraryOutline publishes, LibrarySidebar reads
/// them for SidebarFit.treeFloor). Main-thread only, as the outline and the sidebar.
@MainActor @Observable
final class LibraryTreeContent {
    static let shared = LibraryTreeContent()
    private(set) var rowHeight: CGFloat = 24
    /// The open rows' height, no taller than the most the split can use (`free`).
    private(set) var contentHeight: CGFloat = 0
    /// V13-SPEED-FIX-MAC: the sidebar's free height (the column less the strip above and the bar). The split never
    /// gives the tree more than its want, `max(minRows × rowHeight, share × free)` (`SidebarFit.treeWant`), so a content
    /// height past that changes no cap and is not published: a filter keystroke between two results taller than that
    /// no longer re-runs the sidebar's body and re-measures the column. nil: not measured yet, nothing is held back.
    @ObservationIgnored var free: CGFloat? { didSet { if free != oldValue { publish() } } }
    @ObservationIgnored private var rawContentHeight: CGFloat = 0
    /// V13-SPEED-FIX-MAC-2 (owner, option a): while a filter is on, the tree keeps its full share (the ceiling) whatever
    /// the result's height, so the sections are not re-split on each keystroke. They re-split when the filter clears.
    @ObservationIgnored private var filtering = false

    func update(rowHeight: CGFloat, contentHeight: CGFloat, filtering: Bool = false) {
        if abs(rowHeight - self.rowHeight) >= 0.5 { self.rowHeight = rowHeight }
        rawContentHeight = contentHeight
        self.filtering = filtering
        publish()
    }

    private func publish() {
        let ceiling = free.map {
            SidebarFit.treeCeiling(free: $0, rowHeight: rowHeight, minRows: DS.Size.libraryTreeMinRows, share: DS.Size.libraryTreeMinShare).rounded(.up) + 1
        } ?? .infinity
        let shown = filtering && ceiling.isFinite ? ceiling : min(rawContentHeight, ceiling)
        if abs(shown - contentHeight) >= 0.5 { contentHeight = shown }
    }
}
