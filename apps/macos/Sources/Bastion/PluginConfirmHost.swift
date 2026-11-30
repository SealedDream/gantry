import AppKit
import SwiftUI

/// Shows a plugin's confirmation as an AppKit alert sheet, one at a time. The next confirmation is shown only after
/// the sheet's completion handler has run (the sheet has ended), never while it is still closing: SwiftUI's `.alert`
/// re-presented mid-dismiss and crashed in AppKitDialogBridge (MAC-RC-1.1 B1).
struct PluginConfirmHost: NSViewRepresentable {
    @ObservedObject var model: PluginViewModel

    func makeNSView(context: Context) -> HostView { HostView() }

    func updateNSView(_ view: HostView, context: Context) {
        view.model = model
        view.sync()
    }

    final class HostView: NSView {
        weak var model: PluginViewModel?
        private var alert: NSAlert?
        private var shownId: Int?

        override func viewDidMoveToWindow() {
            super.viewDidMoveToWindow()
            sync()
        }

        /// Presents the current confirmation, or ends a sheet whose confirmation was answered elsewhere.
        func sync() {
            guard let model else { return }
            if let alert, let window = alert.window.sheetParent, model.confirm?.id != shownId {
                window.endSheet(alert.window)
                return
            }
            guard alert == nil, let c = model.confirm, let window, window.attachedSheet == nil else { return }
            present(c, on: window, model: model)
        }

        private func present(_ c: PluginViewModel.Confirm, on window: NSWindow, model: PluginViewModel) {
            let a = NSAlert()
            a.messageText = c.title
            // Design audit U90: the title is the plugin's question, the button its verb; the body is what follows.
            a.informativeText = [c.detail, c.entry ?? ""].filter { !$0.isEmpty }.joined(separator: "\n")
            let ok = a.addButton(withTitle: c.action)
            ok.hasDestructiveAction = true
            a.addButton(withTitle: "Cancel").keyEquivalent = "\u{1b}"
            alert = a; shownId = c.id
            model.confirmSheetBusy = true
            a.beginSheetModal(for: window) { [weak self, weak model] response in
                guard let model else { return }
                model.answer(c, confirmed: response == .alertFirstButtonReturn)
                self?.alert = nil; self?.shownId = nil
                // The sheet has ended; let AppKit finish this turn of the run loop before the next one is shown.
                DispatchQueue.main.async { model.confirmSheetEnded() }
            }
        }
    }
}
