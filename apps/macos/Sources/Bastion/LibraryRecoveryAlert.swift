import AppKit
import SwiftUI

/// 1.1: Personal has no device key on this Mac. One line, then: another file, a new library (the
/// old file renamed aside), or Quit (LibraryRecovery.swift).
struct LibraryRecoveryAlert: ViewModifier {
    @Environment(LibraryModel.self) private var model

    func body(content: Content) -> some View {
        content.alert("Can't Open Your Library",
                      isPresented: Binding(get: { model.personalRecovery }, set: { _ in })) {
            Button("Open Another File…") { pickFile() }
            Button("Start New Library") { model.recoverStartNew() }
            Button("Quit", role: .cancel) { NSApp.terminate(nil) }
        } message: { Text("This Mac has no key for it. Start New Library keeps the old file, renamed.") }
    }

    private func pickFile() {
        model.personalRecovery = false
        let panel = NSOpenPanel()
        panel.canChooseDirectories = false
        panel.allowsMultipleSelection = false
        if panel.runModal() == .OK, let url = panel.url {
            model.recoverOpenOther(url)
        } else {
            // Cancelled: bring the alert back, there is still no library.
            DispatchQueue.main.async { model.personalRecovery = true }
        }
    }
}
