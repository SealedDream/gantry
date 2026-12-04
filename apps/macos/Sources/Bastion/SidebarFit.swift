import CoreGraphics

/// V13-TREE-150: how the Library column splits its free height (the column minus the search/document strip above and
/// the bottom bar) between the outline and the Application and Credentials sections under it. Pure, so it has a unit
/// test (tests/sidebar-fit). Native Windows has the same rule (SidebarSplit.cs). When the column is short:
///   1. every visible section keeps its header and one item row (it scrolls the rest), and never disappears;
///   2. the outline keeps its floor (the Library heading and five connections, or half the column), limited to its rows;
///   3. the sections share what is left; one that fits its share keeps its full height.
/// The outline's floor yields to (1): in a very short column it has fewer rows, never the sections none.
/// A section's measured sizes for the split: its divider and header, its body's natural height (all rows), one row.
struct SidebarSectionSize: Equatable {
    var header: CGFloat = 0
    var body: CGFloat = 0
    var row: CGFloat = 0
}

enum SidebarFit {
    struct Split: Equatable {
        /// The outline's minimum height.
        var treeFloor: CGFloat
        /// Each section's height cap, header included (nil: uncapped).
        var caps: [CGFloat?]
    }

    /// The outline's floor before the sections' minimums: enough for its open rows, up to the larger of `minRows` rows
    /// and `share` of `free`; at least `tokenFloor` (an empty library still shows its message), never above `free`.
    /// The most the outline ever asks for: the larger of `minRows` rows and `share` of `free`. A content height past it
    /// changes nothing in the split (`LibraryTreeContent` publishes no more than this).
    static func treeCeiling(free: CGFloat, rowHeight: CGFloat, minRows: CGFloat = 6, share: CGFloat = 0.5) -> CGFloat {
        max(minRows * rowHeight, share * max(0, free))
    }

    static func treeWant(free: CGFloat, rowHeight: CGFloat, contentHeight: CGFloat, tokenFloor: CGFloat,
                         minRows: CGFloat = 6, share: CGFloat = 0.5) -> CGFloat {
        let free = max(0, free)
        let want = treeCeiling(free: free, rowHeight: rowHeight, minRows: minRows, share: share)
        let need = min(max(contentHeight, rowHeight), want)
        return min(free, max(tokenFloor, need))
    }

    /// Split `free` between the outline and sections of the given natural heights, each with a minimum (its header and
    /// one row; a section shorter than that keeps its natural height).
    static func split(free: CGFloat, rowHeight: CGFloat, contentHeight: CGFloat, tokenFloor: CGFloat,
                      natural: [CGFloat], minimum: [CGFloat], minRows: CGFloat = 6, share: CGFloat = 0.5) -> Split {
        let free = max(0, free)
        let mins = zip(natural, minimum).map { min($0, max(0, $1)) }
        let want = treeWant(free: free, rowHeight: rowHeight, contentHeight: contentHeight, tokenFloor: tokenFloor, minRows: minRows, share: share)
        let tree = max(0, min(want, free - mins.reduce(0, +)))
        return Split(treeFloor: tree, caps: caps(natural: natural, minimum: mins, room: free - tree))
    }

    /// Heights for sections sharing `room`: uncapped when all fit; otherwise a water level L with
    /// cap = min(natural, max(minimum, L)) summing to the room. With less room than the minimums, each gets its minimum.
    static func caps(natural: [CGFloat], minimum: [CGFloat], room: CGFloat) -> [CGFloat?] {
        if natural.reduce(0, +) <= room { return natural.map { _ in nil } }
        let mins = zip(natural, minimum).map { min($0, $1) }
        if mins.reduce(0, +) >= room { return mins }
        func total(_ level: CGFloat) -> CGFloat { zip(natural, mins).reduce(0) { $0 + min($1.0, max($1.1, level)) } }
        var lo: CGFloat = 0, hi = natural.max() ?? 0
        for _ in 0..<60 { let mid = (lo + hi) / 2; if total(mid) > room { hi = mid } else { lo = mid } }
        return zip(natural, mins).map { min($0.0, max($0.1, lo)) }
    }
}
