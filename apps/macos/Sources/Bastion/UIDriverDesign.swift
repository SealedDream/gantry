#if BASTION_TEST_HOOKS
import AppKit

// Design rules (owner's design audit, U1–U111; memory ui-modern-audit): rule-based checks that run with every
// `fit` in the layout-fit suites, so they survive redesigns. No pixel baselines; each line names the window,
// the control and what was measured. `fit` logs `FAIL DESIGN <name> [window] <RULE> …` per problem and
// captures the window. BASTION_FIT_DESIGN=0 turns them off (to compare a run without them).
//   DEFAULT-BUTTON  a bordered AppKit push/square bezel (SwiftUI's automatic or .bordered style), not a ds* style
//   FOCUS-RING      a button, pop-up or segment holds the focus ring after mouse use (no keyboard step)
//   OFF-CENTRE      controls in one row whose centres are 1–4 pt apart (meant to line up, but do not)
//   LEFT-EDGE       labels stacked in one column whose left edges are 1–3 pt apart
//   HEADER-CELL     a table column's header text and its cells' text start more than 3 pt apart
//   LONE-FOOTER     a sheet's footer holds one button and it does not sit at the right
//   EMPTY-BUTTON    a button with no title, image or name
//   ICON-SMALL      a button's icon smaller than the text size at this zoom
//   ROWS-BELOW      a table draws stripes or grid lines below its last row
//   DOUBLED         the same message (12+ characters) shown twice in one window
//   DEAD-SPACE      a table that ends well above its window with nothing below it
//   HEADER-TONE     a sheet's header band and its body differ in colour
//   SELECTION       a selected table row without an accent fill (its text contrast: `contrast-tree`, nm-fit-contrast)
extension Driver {
    static let designCentreMiss: ClosedRange<CGFloat> = 1.01...4
    static let designEdgeMiss: ClosedRange<CGFloat> = 1.01...3
    static let designHeaderCellSlack: CGFloat = 3
    static let designMinContrast = 4.5
    static let designToneSlack = 8.0 / 255.0
    static let designDoubledMin = 12

    var designOn: Bool { ProcessInfo.processInfo.environment["BASTION_FIT_DESIGN"] != "0" }

    /// Every design problem in one window, as `RULE detail` lines.
    func designProblems(in window: NSWindow) -> [String] {
        // System alerts draw their own buttons.
        if String(describing: type(of: window)).contains("Alert") { return [] }
        let elements = fitElements(in: window).filter { e in e.scroll.map { $0.insetBy(dx: -1, dy: -1).contains(e.frame) } ?? true }
        func at(_ r: NSRect) -> String { "\(Int(r.minX)),\(Int(window.frame.height - r.maxY)) \(Int(r.width))x\(Int(r.height))" }
        func describe(_ e: FitElement) -> String { "\(e.kind) \"\(e.text.prefix(40))\" at \(at(e.frame))" }
        var out: [String] = []
        out += designButtons(elements, describe)
        out += designFocus(window)
        out += designRows(elements, describe)
        out += designTables(window, at)
        out += designFooter(window, elements, describe)
        out += designDoubled(elements, describe)
        out += designColour(window, at)
        return out
    }

    private func designButtons(_ elements: [FitElement], _ describe: (FitElement) -> String) -> [String] {
        var out: [String] = []
        let textSize = NSFont.systemFontSize * CGFloat(UIZoom.shared.percent) / 100
        for e in elements {
            guard let b = e.view as? NSButton, e.kind == "button" || e.kind == "icon-button" else { continue }
            if b.isBordered, [.rounded, .regularSquare, .smallSquare, .shadowlessSquare].contains(b.bezelStyle), !e.inToolbar {
                out.append("DEFAULT-BUTTON bezel \(b.bezelStyle.rawValue): \(describe(e))")
            }
            let name = b.title.isEmpty ? (b.accessibilityLabel() ?? b.toolTip ?? "") : b.title
            // SwiftUI draws its button content in its own views, not in the NSButton's image: empty means nothing drawn.
            if name.isEmpty, b.image == nil, b.attributedTitle.length == 0, Self.drawsNothing(b) { out.append("EMPTY-BUTTON: \(describe(e))") }
            // The title bar is AppKit chrome: it keeps the system size at every in-app zoom.
            let inTitleBar = e.frame.minY >= (b.window?.contentLayoutRect.maxY ?? .greatestFiniteMagnitude) - 1
            if let img = b.image, b.title.isEmpty, !inTitleBar, img.size.height < textSize * 0.75 {
                out.append("ICON-SMALL \(Int(img.size.height)) pt icon, text is \(Int(textSize)) pt: \(describe(e))")
            }
        }
        return out
    }

    private func designFocus(_ window: NSWindow) -> [String] {
        guard !keyboardUsedSinceFit, let v = window.firstResponder as? NSView, v.focusRingType != .none else { return [] }
        guard v is NSButton || v is NSPopUpButton || v is NSSegmentedControl else { return [] }
        return ["FOCUS-RING on \(type(of: v)) \"\((v as? NSButton)?.title ?? "")\" after mouse use"]
    }

    /// Near misses: things 1–4 pt off a shared centre line, or 1–3 pt off a shared left edge.
    private func designRows(_ elements: [FitElement], _ describe: (FitElement) -> String) -> [String] {
        var out: [String] = []
        let controls = elements.filter { $0.isControl && !$0.inToolbar }
        for (i, a) in controls.enumerated() {
            for b in controls[(i + 1)...] {
                let gap = max(a.frame.minX, b.frame.minX) - min(a.frame.maxX, b.frame.maxX)
                let d = abs(a.frame.midY - b.frame.midY)
                guard gap >= 0, gap < 40, Self.designCentreMiss.contains(d), abs(a.frame.height - b.frame.height) < 12 else { continue }
                out.append("OFF-CENTRE \(String(format: "%.1f", d)) pt: \(describe(a)) | \(describe(b))")
            }
        }
        let labels = elements.filter { $0.kind == "label" && !$0.text.isEmpty && $0.view.enclosingScrollView?.documentView as? NSTableView == nil }
        for (i, a) in labels.enumerated() {
            for b in labels[(i + 1)...] {
                let vgap = max(a.frame.minY, b.frame.minY) - min(a.frame.maxY, b.frame.maxY)
                let d = abs(a.frame.minX - b.frame.minX)
                guard vgap >= 0, vgap < max(a.frame.height, b.frame.height) * 1.5, Self.designEdgeMiss.contains(d) else { continue }
                out.append("LEFT-EDGE \(String(format: "%.1f", d)) pt: \(describe(a)) | \(describe(b))")
            }
        }
        return out
    }

    private func designTables(_ window: NSWindow, _ at: (NSRect) -> String) -> [String] {
        var out: [String] = []
        for table in allViews(window).compactMap({ $0 as? NSTableView }) where table.window == window && !table.isHiddenOrHasHiddenAncestor {
            guard let clip = table.enclosingScrollView?.contentView else { continue }
            let visible = clip.documentVisibleRect
            let rowsBottom = table.numberOfRows > 0 ? table.rect(ofRow: table.numberOfRows - 1).maxY : 0
            let name = table.identifier?.rawValue ?? table.tableColumns.map(\.title).prefix(3).joined(separator: "/")
            let place = at(clip.convert(clip.bounds, to: nil))
            if visible.maxY - rowsBottom > table.rowHeight * 1.5, table.usesAlternatingRowBackgroundColors || !table.gridStyleMask.isEmpty {
                out.append("ROWS-BELOW table \(name) at \(place): \(table.usesAlternatingRowBackgroundColors ? "stripes" : "grid lines") drawn in \(Int(visible.maxY - rowsBottom)) pt below the last row")
            }
            // Header text against the first visible row's text, per column.
            if let header = table.headerView, table.numberOfRows > 0 {
                let row = max(0, table.rows(in: visible).location)
                for (c, col) in table.tableColumns.enumerated() where !col.isHidden && !col.title.isEmpty {
                    guard let cell = table.view(atColumn: c, row: row, makeIfNecessary: false),
                          let text = firstLabel(in: cell) else { continue }
                    let headerRect = header.headerRect(ofColumn: c)
                    let titleWidth = (col.title as NSString).size(withAttributes: [.font: col.headerCell.font ?? NSFont.systemFont(ofSize: 11)]).width
                    // Where the ink starts, from each view's own drawing: a header cell's titleRect leaves out the
                    // padding a custom header draws with (8 pt off in the plugin tables, which line up on screen).
                    guard let headerX = Self.firstInk(header, in: headerRect.insetBy(dx: 3, dy: 3)),
                          let cellX = Self.firstInk(text, in: text.bounds) else { continue }
                    let rightAligned = col.headerCell.alignment == .right
                    if !rightAligned, titleWidth > 0, abs(headerX - cellX) > Self.designHeaderCellSlack {
                        out.append("HEADER-CELL column \"\(col.title)\" of \(name): header text at x=\(Int(headerX)), cells at x=\(Int(cellX))")
                    }
                }
            }
            // A table that ends well above the window with nothing below it should fill.
            let tableBottomInWindow = clip.convert(clip.bounds, to: nil).minY
            if let content = window.contentView, tableBottomInWindow > content.frame.height * 0.25 {
                let scroller = table.enclosingScrollView
                let below = allViews(window).filter { v in
                    guard v.subviews.isEmpty, !v.isHiddenOrHasHiddenAncestor, v.alphaValue > 0.01, scroller.map({ !v.isDescendant(of: $0) }) ?? true,
                          let f = v.superview?.convert(v.frame, to: nil), f.width > 2, f.height > 2 else { return false }
                    return f.maxY <= tableBottomInWindow - 2 && f.minY > 8
                }
                if below.isEmpty { out.append("DEAD-SPACE table \(name) at \(place) ends \(Int(tableBottomInWindow)) pt above the window bottom, nothing below") }
            }
        }
        return out
    }

    private func designFooter(_ window: NSWindow, _ elements: [FitElement], _ describe: (FitElement) -> String) -> [String] {
        guard window.sheetParent != nil, let content = window.contentView else { return [] }
        let buttons = elements.filter { ($0.kind == "button" || $0.kind == "icon-button") && $0.frame.minY < 70 }
        guard let lowest = buttons.map(\.frame.midY).min() else { return [] }
        let row = buttons.filter { abs($0.frame.midY - lowest) < 6 }
        guard row.count == 1, let lone = row.first, content.frame.width - lone.frame.maxX > 40 else { return [] }
        return ["LONE-FOOTER button sits \(Int(content.frame.width - lone.frame.maxX)) pt from the right edge: \(describe(lone))"]
    }

    private func designDoubled(_ elements: [FitElement], _ describe: (FitElement) -> String) -> [String] {
        let labels = elements.filter { $0.kind == "label" && $0.text.count >= Self.designDoubledMin && $0.view.enclosingScrollView?.documentView as? NSTableView == nil }
        var seen: [String: FitElement] = [:]
        var out: [String] = []
        for l in labels {
            if let first = seen[l.text] { out.append("DOUBLED \"\(l.text.prefix(60))\": \(describe(first)) and \(describe(l))") } else { seen[l.text] = l }
        }
        return out
    }

    // MARK: colour

    private func designColour(_ window: NSWindow, _ at: (NSRect) -> String) -> [String] {
        // Screen pixels (WindowCapture, as `capture`): a view cache draws vibrant sheets and source lists without their
        // material. A window under a sheet is dimmed and inactive, so its colours are not measured.
        guard window.attachedSheet == nil, let root = window.contentView?.superview, let picture = WindowCapture.take(window) else { return [] }
        let rep = NSBitmapImageRep(cgImage: picture.image)
        let scale = CGFloat(rep.pixelsWide) / max(root.bounds.width, 1)
        func pixel(_ x: CGFloat, _ yFromBottom: CGFloat) -> NSColor? {
            let px = Int(x * scale), py = Int((root.bounds.height - yFromBottom) * scale)
            guard px >= 0, py >= 0, px < rep.pixelsWide, py < rep.pixelsHigh else { return nil }
            return rep.colorAt(x: px, y: py)?.usingColorSpace(.sRGB)
        }
        var out: [String] = []
        if window.sheetParent != nil, let content = window.contentView {
            let h = content.frame.height, w = content.frame.width
            // Samples only in empty padding: points inside a control, label or field are not the surface colour.
            let occupied = fitElements(in: window).map { $0.frame.insetBy(dx: -2, dy: -2) }
                + allViews(window).filter { $0 is NSTextField || $0 is NSTextView }.compactMap { v in v.superview?.convert(v.frame, to: nil).insetBy(dx: -2, dy: -2) }
            // Both samples in the sheet's right margin (4–18 pt from the edge): outside a grouped form's section boxes,
            // a sidebar list and titles, which are not the surface (Run Ansible's sections, the Properties sheet's list).
            func band(_ y: CGFloat) -> NSColor? {
                Self.mode(stride(from: w - 18, to: w - 4, by: 2).filter { x in !occupied.contains { $0.contains(NSPoint(x: x, y: y)) } }.compactMap { pixel($0, y) })
            }
            let bodyY = h * 0.5
            if let top = band(h - 14), let body = band(bodyY), Self.colourDistance(top, body) > Self.designToneSlack {
                out.append("HEADER-TONE header \(Self.hex(top)) vs body \(Self.hex(body)) in \(at(content.frame))")
            }
        }
        for table in allViews(window).compactMap({ $0 as? NSTableView }) where table.window == window && !table.isHiddenOrHasHiddenAncestor {
            out += designSelection(table, window, at)
        }
        return out
    }

    /// The selected row, rendered by its own row view (fill and cells), as `contrast-tree` does: a screen capture is
    /// tagged with a colour profile that does not match the display here, which lightened every colour (white on the
    /// readable accent measured 3.6:1 on screen, 4.64:1 drawn).
    private func designSelection(_ table: NSTableView, _ window: NSWindow, _ at: (NSRect) -> String) -> [String] {
        let selected = table.selectedRowIndexes.first ?? -1
        guard selected >= 0, table.rows(in: table.visibleRect).contains(selected),
              let rowView = table.rowView(atRow: selected, makeIfNecessary: false),
              let rep = rowView.bitmapImageRepForCachingDisplay(in: rowView.bounds) else { return [] }
        rowView.cacheDisplay(in: rowView.bounds, to: rep)
        let scale = CGFloat(rep.pixelsWide) / max(rowView.bounds.width, 1)
        func pixel(_ p: NSPoint) -> NSColor? {
            let px = Int(p.x * scale), py = Int((rowView.isFlipped ? p.y : rowView.bounds.height - p.y) * scale)
            guard px >= 0, py >= 0, px < rep.pixelsWide, py < rep.pixelsHigh else { return nil }
            return rep.colorAt(x: px, y: py)?.usingColorSpace(.sRGB)
        }
        let b = rowView.bounds
        let topY = rowView.isFlipped ? b.minY + 3 : b.maxY - 3
        guard let fill = Self.mode(stride(from: b.minX, to: b.maxX, by: 2).compactMap { pixel(NSPoint(x: $0, y: topY)) }), fill.alphaComponent >= 0.5 else { return [] }
        let name = table.identifier?.rawValue ?? table.tableColumns.first?.title ?? "table"
        let rowRect = table.convert(table.rect(ofRow: selected), to: nil)
        var out: [String] = []
        // The quiet (unfocused) selection is a pale accent tint (HSB saturation about 0.1): grey is under 0.04.
        if fill.saturationComponent < 0.05, window.isKeyWindow {
            out.append("SELECTION row \(selected) of \(name) at \(at(rowRect)): fill \(Self.hex(fill)) is not an accent colour")
        }
        // Text contrast on the selection is `contrast-tree`'s (nm-fit-contrast: every accent, light and dark, focused and
        // not). Measured here from a capture it came out low against the same drawing (a profile mismatch, then a cached
        // render without the emphasized text style), so this rule checks the fill only.
        return out
    }

    /// The window x where `v` first draws something other than its background inside `rect` (v's coordinates).
    static func firstInk(_ v: NSView, in rect: NSRect) -> CGFloat? {
        guard rect.width > 2, rect.height > 2, let rep = v.bitmapImageRepForCachingDisplay(in: v.bounds) else { return nil }
        v.cacheDisplay(in: v.bounds, to: rep)
        let scale = CGFloat(rep.pixelsWide) / max(v.bounds.width, 1)
        func px(_ x: CGFloat, _ y: CGFloat) -> NSColor? {
            let ix = Int(x * scale), iy = Int((v.isFlipped ? y : v.bounds.height - y) * scale)
            guard ix >= 0, iy >= 0, ix < rep.pixelsWide, iy < rep.pixelsHigh else { return nil }
            return rep.colorAt(x: ix, y: iy)?.usingColorSpace(.sRGB)
        }
        guard let bg = px(rect.minX + 0.5, rect.midY) else { return nil }
        for x in stride(from: rect.minX, to: rect.maxX, by: 0.5) {
            for y in stride(from: rect.minY, to: rect.maxY, by: 1) {
                if let c = px(x, y), colourDistance(c, bg) > 0.25 { return v.convert(NSPoint(x: x, y: y), to: nil).x }
            }
        }
        return nil
    }

    private func allViews(_ window: NSWindow) -> [NSView] {
        var out: [NSView] = []
        func walk(_ v: NSView) { out.append(v); v.subviews.forEach(walk) }
        if let root = window.contentView?.superview { walk(root) }
        return out
    }

    private func firstLabel(in v: NSView) -> NSTextField? {
        if let t = v as? NSTextField, !t.isHidden, !t.stringValue.isEmpty { return t }
        for s in v.subviews { if let t = firstLabel(in: s) { return t } }
        return nil
    }

    /// The most common colour (to 4 bits a channel) among samples.
    nonisolated static func mode(_ samples: [NSColor]) -> NSColor? {
        var counts: [Int: (Int, NSColor)] = [:]
        for c in samples {
            let k = (Int(c.redComponent * 15) << 8) | (Int(c.greenComponent * 15) << 4) | Int(c.blueComponent * 15)
            counts[k] = ((counts[k]?.0 ?? 0) + 1, c)
        }
        return counts.values.max { $0.0 < $1.0 }?.1
    }

    /// The view draws a single colour (no glyph, no text): rendered and every pixel matches the centre.
    static func drawsNothing(_ v: NSView) -> Bool {
        guard let rep = v.bitmapImageRepForCachingDisplay(in: v.bounds) else { return false }
        v.cacheDisplay(in: v.bounds, to: rep)
        guard rep.pixelsWide > 4, rep.pixelsHigh > 4, let c0 = rep.colorAt(x: rep.pixelsWide / 2, y: rep.pixelsHigh / 2) else { return false }
        for x in stride(from: rep.pixelsWide / 5, to: rep.pixelsWide * 4 / 5, by: 2) {
            for y in stride(from: rep.pixelsHigh / 5, to: rep.pixelsHigh * 4 / 5, by: 2) {
                if let c = rep.colorAt(x: x, y: y), abs(c.alphaComponent - c0.alphaComponent) > 0.1 || colourDistance(c.usingColorSpace(.sRGB) ?? c, c0.usingColorSpace(.sRGB) ?? c0) > 0.1 { return false }
            }
        }
        return true
    }

    nonisolated static func luminance(_ c: NSColor) -> Double {
        func lin(_ v: CGFloat) -> Double { let d = Double(v); return d <= 0.03928 ? d / 12.92 : pow((d + 0.055) / 1.055, 2.4) }
        return 0.2126 * lin(c.redComponent) + 0.7152 * lin(c.greenComponent) + 0.0722 * lin(c.blueComponent)
    }
    nonisolated static func contrast(_ a: NSColor, _ b: NSColor) -> Double {
        let la = luminance(a), lb = luminance(b)
        return (max(la, lb) + 0.05) / (min(la, lb) + 0.05)
    }
    nonisolated static func colourDistance(_ a: NSColor, _ b: NSColor) -> Double {
        Double(max(abs(a.redComponent - b.redComponent), abs(a.greenComponent - b.greenComponent), abs(a.blueComponent - b.blueComponent)))
    }
    nonisolated static func hex(_ c: NSColor) -> String {
        String(format: "#%02X%02X%02X", Int(c.redComponent * 255), Int(c.greenComponent * 255), Int(c.blueComponent * 255))
    }
}
#endif
