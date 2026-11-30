import AppKit
import SwiftUI

/// The selected row of a SwiftUI sidebar list in the user's accent, as the library tree (`AccentRowView`): a
/// SwiftUI sidebar shows its selection in system grey whenever another control has focus (the Properties sheet's
/// search field), so its category list never showed the accent (design rule SELECTION). Same readable fill
/// (`SelectionContrast`: white text at 4.5:1 or more) and the same inset rounded shape.
struct AccentSelection: ViewModifier {
    let isSelected: Bool
    @Environment(AppearanceSettings.self) private var appearance

    func body(content: Content) -> some View {
        content
            .foregroundStyle(isSelected ? AnyShapeStyle(Color.white) : AnyShapeStyle(.primary))
            .listRowBackground(isSelected ? AnyView(fill) : AnyView(Color.clear))
    }

    private var fill: some View {
        RoundedRectangle(cornerRadius: DS.Size.selectionRadius)
            .fill(Color(nsColor: AccentRowView.readableFill(NSColor(appearance.accent.color))))
            .padding(.horizontal, DS.Size.selectionInset)
    }
}

extension View {
    /// A sidebar list row that shows its selection in the user's accent (see `AccentSelection`).
    func accentSelection(_ isSelected: Bool) -> some View { modifier(AccentSelection(isSelected: isSelected)) }
}
