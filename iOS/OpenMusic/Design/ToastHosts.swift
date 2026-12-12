import SwiftUI

/// Where the notes (`AppModel.show`) appear: on the sheet in front while one is open, else on the main page and Now
/// Playing. Under a sheet they couldn't be seen.
@Observable final class ToastHosts {
    static let shared = ToastHosts()
    /// The open sheets that show notes, the one in front last.
    private var sheets: [UUID] = []

    /// `sheet`: one of the sheets, or nil for the main page and Now Playing.
    func isInFront(_ sheet: UUID?) -> Bool { sheet == nil ? sheets.isEmpty : sheets.last == sheet }

    func opened(_ sheet: UUID) {
        closed(sheet)
        sheets.append(sheet)
    }

    func closed(_ sheet: UUID) { sheets.removeAll { $0 == sheet } }
}

private struct SheetToasts: ViewModifier {
    @State private var id = UUID()

    func body(content: Content) -> some View {
        content
            .overlay(alignment: .top) { ToastView(sheet: id).padding(.top, 8) }
            .onAppear { ToastHosts.shared.opened(id) }
            .onDisappear { ToastHosts.shared.closed(id) }
    }
}

extension View {
    /// On a sheet's content: notes shown while it is open appear on it, not hidden behind it.
    func sheetToasts() -> some View { modifier(SheetToasts()) }
}
