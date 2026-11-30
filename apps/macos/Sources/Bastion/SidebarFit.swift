import CoreGraphics

/// Short windows (the Mac's 362 pt minimum height): the Credentials list under the Library outline gives way so the
/// outline keeps a usable height. Pure, so it has a unit test (tests/sidebar-fit).
enum SidebarFit {
    /// The new squeeze: more when the outline shows less than `minimum`, less (never below 0) when it has room to spare.
    /// Capped at `limit` (the list's largest height), so a list already at zero never stores more squeeze.
    static func squeeze(current: CGFloat, visible: CGFloat, minimum: CGFloat, limit: CGFloat) -> CGFloat {
        min(limit, max(0, current + (minimum - visible)))
    }
}
