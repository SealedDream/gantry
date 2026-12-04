#if BASTION_TEST_HOOKS
import AppKit

/// `chevron-check <folder row>` (V13-SPEED-FIX-MAC-2): the tree draws its own disclosure chevron
/// instead of AppKit's button. Checks that it behaves as the button did: no AppKit button exists,
/// the chevron sits in AppKit's outline-cell frame and follows the row's state, a click and an
/// ⌥-click in that frame toggle the row (⌥: its subtree), ←/→ still work, and VoiceOver finds a
/// disclosure triangle with the row's state that presses like the button. Leaves the row as found.
extension Driver {
    func chevronCheck(_ name: String) async {
        guard let outline, let start = row(named: name), let item = outline.item(atRow: start), outline.isExpandable(item) else {
            return write("FAIL CHEVRON \(name): no expandable row")
        }
        let wasOpen = outline.isItemExpanded(item)
        var fails: [String] = []
        func rowView() -> AccentRowView? {
            let r = outline.row(forItem: item)
            return r < 0 ? nil : outline.rowView(atRow: r, makeIfNecessary: false) as? AccentRowView
        }
        func check(_ what: String) {
            guard let rv = rowView() else { return fails.append("\(what): no row view") }
            let open = outline.isItemExpanded(item)
            if rv.subviews.contains(where: { $0.identifier == NSOutlineView.disclosureButtonIdentifier }) { fails.append("\(what): AppKit button present") }
            if rv.chevron.isHidden || rv.chevron.isOpen != open { fails.append("\(what): chevron open=\(rv.chevron.isOpen) hidden=\(rv.chevron.isHidden), row open=\(open)") }
            let frame = rv.convert(rv.chevron.frame, to: outline)
            let appKit = outline.chevronFrame(atRow: outline.row(forItem: item))
            if abs(frame.minX - appKit.minX) > 0.5 || abs(frame.width - appKit.width) > 0.5 { fails.append("\(what): chevron x \(frame) vs AppKit \(appKit)") }
            let ax = rv.accessibilityChildren()?.compactMap { $0 as? ChevronAccessibilityElement }.first
            if ax?.accessibilityRole() != .disclosureTriangle { fails.append("\(what): no AX disclosure triangle") }
            if (ax?.accessibilityValue() as? Int) != (open ? 1 : 0) { fails.append("\(what): AX value \(String(describing: ax?.accessibilityValue())) row open=\(open)") }
            if ax?.accessibilityLabel() != (open ? "Collapse" : "Expand") || ax?.isAccessibilityExpanded() != open {
                fails.append("\(what): AX label \(ax?.accessibilityLabel() ?? "-") expanded \(ax?.isAccessibilityExpanded() ?? false), row open=\(open)")
            }
        }
        func click(option: Bool, control: Bool = false) {
            let r = outline.row(forItem: item)
            let f = outline.chevronFrame(atRow: r)
            let p = outline.convert(NSPoint(x: f.midX, y: f.midY), to: nil)
            let flags: NSEvent.ModifierFlags = (option ? NSEvent.ModifierFlags.option : []).union(control ? NSEvent.ModifierFlags.control : [])
            guard let w = outline.window, let e = NSEvent.mouseEvent(with: .leftMouseDown, location: p, modifierFlags: flags,
                                                                    timestamp: ProcessInfo.processInfo.systemUptime, windowNumber: w.windowNumber,
                                                                    context: nil, eventNumber: 0, clickCount: 1, pressure: 1) else { return }
            outline.mouseDown(with: e)
        }
        check("start")
        // Click in AppKit's frame: toggles, does not change the selection.
        let selected = outline.selectedRowIndexes
        click(option: false); await settle()
        if outline.isItemExpanded(item) == wasOpen { fails.append("click did not toggle") }
        if outline.selectedRowIndexes != selected { fails.append("click changed the selection") }
        check("after click")
        click(option: false); await settle()
        if outline.isItemExpanded(item) != wasOpen { fails.append("second click did not toggle back") }
        check("after second click")
        // Control-click is the context menu (a real one would block the driver): the outline must not take it.
        do {
            let r = outline.row(forItem: item)
            let f = outline.chevronFrame(atRow: r)
            let p = NSPoint(x: f.midX, y: f.midY)
            if let e = NSEvent.mouseEvent(with: .leftMouseDown, location: .zero, modifierFlags: .control, timestamp: 0,
                                          windowNumber: 0, context: nil, eventNumber: 0, clickCount: 1, pressure: 1),
               outline.togglesChevron(e, atRow: r, point: p) { fails.append("control-click would toggle the row") }
        }
        // ⌥-click opens the whole subtree, as AppKit's button did.
        if outline.isItemExpanded(item) { outline.collapseItem(item, collapseChildren: true); await settle() }
        click(option: true); await settle()
        let sub = (item as? OutlineNode)?.children.filter { outline.isExpandable($0) } ?? []
        if !outline.isItemExpanded(item) || sub.contains(where: { !outline.isItemExpanded($0) }) { fails.append("option-click did not open the subtree") }
        check("after option-click")
        outline.collapseItem(item, collapseChildren: true); await settle()
        check("collapsed")
        // Keyboard: → opens, ← closes (NSOutlineView), the chevron follows.
        outline.window?.makeFirstResponder(outline)
        outline.selectRowIndexes([outline.row(forItem: item)], byExtendingSelection: false)
        key("right"); await settle()
        if !outline.isItemExpanded(item) { fails.append("right did not open") }
        check("after right")
        key("left"); await settle()
        if outline.isItemExpanded(item) { fails.append("left did not close") }
        check("after left")
        // VoiceOver press.
        if let ax = rowView()?.accessibilityChildren()?.compactMap({ $0 as? ChevronAccessibilityElement }).first {
            _ = ax.accessibilityPerformPress(); await settle()
            if !outline.isItemExpanded(item) { fails.append("AX press did not open") }
            check("after AX press")
        }
        if outline.isItemExpanded(item) != wasOpen {
            if wasOpen { outline.expandItem(item) } else { outline.collapseItem(item) }
            await settle()
        }
        outline.selectRowIndexes(selected, byExtendingSelection: false)
        write(fails.isEmpty ? "CHEVRON \(name) ok" : "FAIL CHEVRON \(name): " + fails.joined(separator: "; "))
    }
}
#endif
