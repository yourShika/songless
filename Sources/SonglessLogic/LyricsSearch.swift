import Foundation

// Finding a song by a line of its lyrics, in the lyrics this device has kept: local only. Port:
// windows/src/OpenMusic.Core/Library/LyricsSearch.cs, the same rules; both run Fixtures/lyrics-search.json.

/// One song's lyrics as the search reads them: folded to plain lowercase letters, with where each line starts. About as
/// large as the text itself (1 to 3 KB a song).
public struct LyricsSearchEntry: Sendable {
    public let id: String
    /// All lines in one, a space before, between and after the words.
    let text: [UInt8]
    /// Where each line starts in `text`, and its place in the lyrics (lines without a letter are left out).
    let starts: [(offset: Int, line: Int)]

    public init?(id: String, lyrics: Lyrics) {
        var text: [UInt8] = [0x20]
        var starts: [(offset: Int, line: Int)] = []
        for (i, line) in lyrics.lines.enumerated() {
            let folded = LyricsSearch.fold(line.text)
            guard !folded.isEmpty else { continue }
            starts.append((text.count, i))
            text.append(contentsOf: folded.utf8)
            text.append(0x20)
        }
        // "Instrumental" alone is nothing to look for.
        guard starts.count > 1 else { return nil }
        self.id = id
        self.text = text
        self.starts = starts
    }
}

public enum LyricsSearch {
    /// At most this many songs for one query.
    public static let maxHits = 20

    /// Lowercase without accents and marks, one space between words: "Don't Stop, Believin'" is "dont stop believin".
    public static func fold(_ text: String) -> String {
        var out = String.UnicodeScalarView()
        var gap = false
        func add(_ scalar: Unicode.Scalar) {
            if gap, !out.isEmpty { out.append(" ") }
            gap = false
            out.append(scalar)
        }
        for scalar in text.lowercased().decomposedStringWithCompatibilityMapping.unicodeScalars {
            switch scalar {
            case "ς": add("σ")
            case "ł": add("l")
            case "ø": add("o")
            case "đ": add("d")
            case "ß": add("s"); add("s")
            case "æ": add("a"); add("e")
            case "œ": add("o"); add("e")
            case "'", "’", "‘", "`", "´", "ʼ": continue
            default:
                switch scalar.properties.generalCategory {
                case .nonspacingMark, .enclosingMark, .spacingMark: continue
                case .uppercaseLetter, .lowercaseLetter, .titlecaseLetter, .modifierLetter, .otherLetter, .decimalNumber: add(scalar)
                default: gap = true
                }
            }
        }
        return String(out)
    }

    /// Whether a query is worth looking for in lyrics: three words, two longer ones, or a few characters of a script
    /// without spaces. Less would find every second song.
    public static func isWorthIt(_ query: String) -> Bool {
        let words = fold(query).split(separator: " ")
        let letters = words.reduce(0) { $0 + $1.unicodeScalars.count }
        if words.contains(where: { $0.unicodeScalars.contains(where: isSpaceless) }) { return letters >= 4 }
        return words.count >= 3 || (words.count == 2 && letters >= 9)
    }

    /// A letter of a script written without spaces (Thai, Japanese, Chinese, Korean): a word may start anywhere there.
    private static func isSpaceless(_ scalar: Unicode.Scalar) -> Bool { (0x0E00..<0x0E80).contains(scalar.value) || scalar.value >= 0x3040 }

    /// What to look for: the text at the start of a word.
    private static func needle(_ text: String) -> [UInt8] {
        Array(((text.unicodeScalars.first.map(isSpaceless) ?? false ? "" : " ") + text).utf8)
    }

    /// Where the lyrics hold the query: its first line. First as it was typed (it may run over into the next line; the
    /// last word may be unfinished), then with all its words in any order within two lines.
    static func line(of words: [String], in entry: LyricsSearchEntry) -> (line: Int, exact: Bool)? {
        guard !words.isEmpty else { return nil }
        if let offset = find(needle(words.joined(separator: " ")), in: entry.text[...]) {
            return (entry.line(at: offset + 1), true)
        }
        let needles = words.map(needle)
        for (i, start) in entry.starts.enumerated() {
            let end = i + 2 < entry.starts.count ? entry.starts[i + 2].offset : entry.text.count
            let two = entry.text[(start.offset - 1)..<end]
            if needles.allSatisfy({ find($0, in: two) != nil }) {
                // The second line alone, when it has them all.
                if i + 1 < entry.starts.count {
                    let second = entry.text[(entry.starts[i + 1].offset - 1)..<end]
                    if needles.allSatisfy({ find($0, in: second) != nil }) { return (entry.starts[i + 1].line, false) }
                }
                return (start.line, false)
            }
        }
        return nil
    }

    private static func find(_ needle: [UInt8], in text: ArraySlice<UInt8>) -> Int? {
        guard let first = needle.first, text.count >= needle.count else { return nil }
        return text.withUnsafeBufferPointer { hay in
            needle.withUnsafeBufferPointer { needle in
                let last = hay.count - needle.count
                var i = 0
                while i <= last {
                    if hay[i] == first {
                        var k = 1
                        while k < needle.count, hay[i + k] == needle[k] { k += 1 }
                        if k == needle.count { return text.startIndex + i }
                    }
                    i += 1
                }
                return nil
            }
        }
    }

    public struct Hit: Hashable, Sendable {
        public let id: String
        /// The line's place in the lyrics.
        public let line: Int

        public init(id: String, line: Int) {
            self.id = id
            self.line = line
        }
    }

    /// The songs whose lyrics hold the query, as typed first, each once, in the entries' order.
    public static func hits(_ query: String, in entries: [LyricsSearchEntry], max: Int = maxHits) -> [Hit] {
        guard isWorthIt(query) else { return [] }
        let words = fold(query).split(separator: " ").map(String.init)
        var exact: [Hit] = [], loose: [Hit] = []
        for entry in entries {
            guard let found = line(of: words, in: entry) else { continue }
            if found.exact { exact.append(Hit(id: entry.id, line: found.line)) } else { loose.append(Hit(id: entry.id, line: found.line)) }
            if exact.count >= max { break }
        }
        return Array((exact + loose).prefix(max))
    }
}

extension LyricsSearchEntry {
    /// The lyrics' line at a place in `text`.
    func line(at offset: Int) -> Int {
        var low = 0, high = starts.count
        while low < high {
            let mid = (low + high) / 2
            if starts[mid].offset <= offset { low = mid + 1 } else { high = mid }
        }
        return starts[max(0, low - 1)].line
    }
}
