import Foundation

/// The texts of the Discord status. Discord takes at least 2 characters and at most 128 bytes of
/// UTF-8: "♪" is three, a Polish "ł" two.
/// Windows and Android: DiscordText.cs.
public enum DiscordText {
    public static let maxBytes = 128

    /// The text as Discord takes it: one too long ends with "…", at a word where one ends nearby; one of a single
    /// letter gets a space.
    public static func clip(_ text: String, maxBytes: Int = maxBytes) -> String {
        let units = text.utf16.count
        if units < 2 { return text + String(repeating: " ", count: 2 - units) }
        guard text.utf8.count > maxBytes else { return text }
        var kept = ""
        var bytes = "…".utf8.count
        for character in text {
            bytes += String(character).utf8.count
            if bytes > maxBytes { break }
            kept.append(character)
        }
        // Back to the last whole word, unless that takes off more than a quarter (one very long word).
        let cutsWord = text[text.index(text.startIndex, offsetBy: kept.count)...].first.map { !$0.isWhitespace } ?? false
        if cutsWord, let space = kept.lastIndex(where: \.isWhitespace), kept[..<space].utf8.count * 4 >= maxBytes * 3 {
            kept = String(kept[..<space])
        }
        while let last = kept.last, last.isWhitespace || ",;:·-–".contains(last) { kept.removeLast() }
        return kept + "…"
    }
}
