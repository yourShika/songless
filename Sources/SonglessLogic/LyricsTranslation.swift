import Foundation

// Translated lyrics: what is kept of a translation, how it finds its lines again, and translations that came with the
// lyrics. Nothing here translates. Port: windows/src/OpenMusic.Core/Support/LyricsTranslation.cs, the same rules; both
// run Fixtures/lyrics.json.

public enum LyricsTranslation {
    /// The languages lyrics can be translated into (Apple's Translation framework), offered by both apps.
    public static let languages = ["ar", "de", "en", "es", "fr", "hi", "id", "it", "ja", "ko", "nl", "pl", "pt", "ru", "th", "tr", "uk", "vi",
                                   "zh-Hans", "zh-Hant"]

    /// A translated line is found by its text, not its place: another version of the same lyrics, and a chorus that comes
    /// back, get it as well. FNV-1a (64 bit) of the text with single spaces, in hex. Nil for a line without a letter.
    public static func key(_ line: String) -> String? {
        let words = line.unicodeScalars.split { $0.properties.isWhitespace }
        guard words.contains(where: { $0.contains { $0.properties.isAlphabetic } }) else { return nil }
        var hash: UInt64 = 0xcbf2_9ce4_8422_2325
        func add(_ byte: UInt8) {
            hash ^= UInt64(byte)
            hash = hash &* 0x100_0000_01b3
        }
        for (i, word) in words.enumerated() {
            if i > 0 { add(0x20) }
            String(String.UnicodeScalarView(word)).utf8.forEach(add)
        }
        let hex = String(hash, radix: 16)
        return String(repeating: "0", count: 16 - hex.count) + hex
    }

    /// The lines to translate, each text once, in the order they are sung.
    public static func texts(of lyrics: Lyrics) -> [(key: String, text: String)] {
        var seen = Set<String>()
        return lyrics.lines.compactMap { line in
            guard let key = key(line.text), seen.insert(key).inserted else { return nil }
            return (key, line.text.trimmingCharacters(in: .whitespacesAndNewlines))
        }
    }

    /// What to show below each line: nil where there is no translation, or it says the same as the line.
    public static func below(_ lyrics: Lyrics, translations: [String: String]) -> [String?] {
        lyrics.lines.map { line in
            guard let key = key(line.text), let text = translations[key]?.trimmingCharacters(in: .whitespacesAndNewlines), !text.isEmpty,
                  text.lowercased() != line.text.trimmingCharacters(in: .whitespacesAndNewlines).lowercased() else { return nil }
            return text
        }
    }

    /// Whether `translations` cover enough of these lyrics to be about them (half of the lines that can have one): else the
    /// song got other lyrics since, and they are translated again.
    public static func covers(_ lyrics: Lyrics, translations: [String: String]) -> Bool {
        let keys = texts(of: lyrics).map(\.key)
        guard !keys.isEmpty else { return false }
        return keys.count(where: { translations[$0] != nil }) * 2 >= keys.count
    }

    /// Lyrics that bring their translation along: some synced lyrics hold each line twice, at the very same time, the
    /// second one translated. They come back as the sung lines and the text below each. Nil when they aren't that way:
    /// less than three pairs, or lines that stand alone in more than a third of the cases.
    public static func included(in lyrics: Lyrics) -> (lyrics: Lyrics, below: [String?])? {
        var lines: [LyricLine] = []
        var below: [String?] = []
        var pairs = 0, alone = 0
        var i = 0
        while i < lyrics.lines.count {
            let line = lyrics.lines[i]
            let next = i + 1 < lyrics.lines.count ? lyrics.lines[i + 1] : nil
            lines.append(line)
            if let next, let time = line.time, next.time == time, key(line.text) != nil, key(next.text) != nil {
                // Three at one time (text, translation, how it is spoken): not for us to tell apart.
                if i + 2 < lyrics.lines.count, lyrics.lines[i + 2].time == time { return nil }
                below.append(key(line.text) == key(next.text) ? nil : next.text)
                pairs += 1
                i += 2
            } else {
                below.append(nil)
                if key(line.text) != nil { alone += 1 }
                i += 1
            }
        }
        guard pairs >= 3, alone * 2 <= pairs else { return nil }
        var sung = lyrics
        sung.lines = lines
        return (sung, below)
    }
}
