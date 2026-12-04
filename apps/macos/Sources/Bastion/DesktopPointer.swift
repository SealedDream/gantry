import CoreGraphics

/// V13-MAC-MARGIN (Windows ER-W06): which pointer input reaches a remote desktop. A press outside
/// the picture (the letterbox margin) sends nothing, and neither does the drag it starts; a press
/// inside moves the pointer there first and is remembered. While a remembered button is held the
/// pointer follows, clamped to the desktop edge; a release is sent only for a remembered button.
enum DesktopButton { case left, right, middle }

struct DesktopPointerGate {
    private(set) var held: Set<DesktopButton> = []

    /// Desktop pixel under `point`, or nil when it lies outside `rect` (the drawn picture) or no
    /// frame has arrived. `clamp` maps outside points to the nearest edge pixel instead.
    static func toDesktop(_ point: CGPoint, rect: CGRect, size: CGSize, clamp: Bool = false) -> (x: UInt16, y: UInt16)? {
        guard rect.width > 0, rect.height > 0, size.width >= 1, size.height >= 1 else { return nil }
        if !clamp, !(rect.minX..<rect.maxX).contains(point.x) || !(rect.minY..<rect.maxY).contains(point.y) { return nil }
        let x = (point.x - rect.minX) / rect.width * size.width
        let y = (point.y - rect.minY) / rect.height * size.height
        return (UInt16(max(0, min(size.width - 1, x))), UInt16(max(0, min(size.height - 1, y))))
    }

    /// Pointer position to send for a move or drag, or nil to send nothing.
    func move(inside: (x: UInt16, y: UInt16)?, clamped: (x: UInt16, y: UInt16)?) -> (x: UInt16, y: UInt16)? {
        inside ?? (held.isEmpty ? nil : clamped)
    }

    /// True when the press should be sent (it was inside the picture).
    mutating func press(_ button: DesktopButton, inside: Bool) -> Bool {
        guard inside else { return false }
        held.insert(button)
        return true
    }

    /// True when the release should be sent (its press was).
    mutating func release(_ button: DesktopButton) -> Bool {
        held.remove(button) != nil
    }

    /// Every held button, now forgotten (focus lost).
    mutating func releaseAll() -> [DesktopButton] {
        defer { held = [] }
        return Array(held)
    }
}
