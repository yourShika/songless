import SwiftUI

/// Where the notes (`AppModel.show`) appear: on the sheet in front while one is open, else on the main page and Now
/// Playing. Under a sheet they couldn't be seen.
@Observable final class ToastHosts {
    static let shared = ToastHosts()
    /// The open sheets that show notes, the one in front last.
    private var sheets: [(id: UUID, givesWay: Bool)] = []

    /// `sheet`: one of the sheets, or nil for the main page and Now Playing.
    func isInFront(_ sheet: UUID?) -> Bool { sheet == nil ? sheets.isEmpty : sheets.last?.id == sheet }

    /// A sheet is open that nothing else may close (`AppModel.isCoverInUse`): also one only its page knows.
    var isInUse: Bool { sheets.contains { !$0.givesWay } }

    func opened(_ sheet: UUID, givesWay: Bool = false) {
        closed(sheet)
        sheets.append((sheet, givesWay))
    }

    func closed(_ sheet: UUID) { sheets.removeAll { $0.id == sheet } }
}

private struct SheetToasts: ViewModifier {
    let givesWay: Bool
    @State private var id = UUID()

    func body(content: Content) -> some View {
        content
            .overlay(alignment: .top) { ToastView(sheet: id).padding(.top, 8) }
            .onAppear { ToastHosts.shared.opened(id, givesWay: givesWay) }
            .onDisappear { ToastHosts.shared.closed(id) }
    }
}

extension View {
    /// On a sheet's content: notes shown while it is open appear on it, not hidden behind it. `givesWay`: the model knows
    /// this one and may close it for something else (`AppModel.closeCovers`).
    func sheetToasts(givesWay: Bool = false) -> some View { modifier(SheetToasts(givesWay: givesWay)) }
}
