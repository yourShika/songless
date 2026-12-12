import SwiftUI

/// An error or warning line: the triangle is orange, the text stays at full contrast (orange text on white is
/// about 2.3:1).
struct WarningText: View {
    let text: Text
    var symbol = "exclamationmark.triangle.fill"

    /// A message made in code (an error's description, already in the listener's language), shown as it is.
    @_disfavoredOverload
    init(_ text: String, symbol: String = "exclamationmark.triangle.fill") {
        self.text = Text(verbatim: text)
        self.symbol = symbol
    }

    /// A message written here: looked up in Localizable.strings.
    init(_ key: LocalizedStringKey, symbol: String = "exclamationmark.triangle.fill") {
        self.text = Text(key)
        self.symbol = symbol
    }

    var body: some View {
        Label {
            text.foregroundStyle(.primary)
        } icon: {
            Image(systemName: symbol).foregroundStyle(.orange)
        }
    }
}
