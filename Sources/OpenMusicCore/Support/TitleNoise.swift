import Foundation
import Observation
import Synchronization

/// Takes the upload noise out of a song title for display: "(Official Video)", "[Lyrics]", "【MV】", "| Official Audio"
/// and the like (C#: `TitleNoise` in `windows/src/OpenMusic.Core/Support/TitleNoise.cs`, the same rules).
/// Display only: `Track.title` stays as the service sent it, so matching, Canvas, search, downloads, sync and
/// everything else keep the original. Settings › Now Playing › Clean Up Song Titles turns it off (`isEnabled`).
///
/// The rules, applied in order (both platforms; every case in
/// `windows/tests/OpenMusic.Core.Tests/Fixtures/title-noise-cases.json` must give the same result in Swift and C#,
/// `TitleNoiseTests` on both sides read it):
/// 1. Bracketed segments — ( ), [ ], 【 】, （ ）, ［ ］, 〔 〕 — innermost first, are removed when every word in them is a
///    noise word and at least one is a strong one ("Official", "Video", "Lyrics", "HD", "MV"…; weak words such as
///    "Music", "with", "new" or a year only count next to a strong one) or they hold "out now". A segment that held
///    only removed segments goes too. So "(Official Remix)", "(Live Video)" and "(feat. X)" stay whole. 「 」 quote a
///    song's name and are never removed.
/// 2. Trailing tails after " | ", " ｜ " or " // " outside brackets that are all noise ("Song | Official Video") are
///    removed, repeatedly, as long as words stay before them. After " - ", " – " or " — " a tail goes only when it has
///    two or more words with a strong one ("Song - Official Video") or another separator stays before it
///    ("Artist - Song - Lyrics"): in "India.Arie - Video" or "Charli XCX - Official" the tail is the song.
/// 3. A trailing run of noise words outside brackets that starts with an "official" word and holds another strong word
///    ("Song Official Music Video") is cut, when words stay before it. Once something went, a trailing run of quality
///    tags ("HD", "Full HD", "4K"…) outside brackets is cut too ("Song [Official Audio] HD").
/// 4. If anything went: spaces next to brackets and double spaces are tidied, and separators left dangling at either
///    end are trimmed. A result without a word gives back the original.
///
/// "Outside brackets" means outside any open/close punctuation pair (Unicode Ps/Pe, so 「 」 and ［ ］ count, but not the
/// German low quotes ‚ „ ⹂, which close with other quotes).
/// Words are runs of letters, digits and combining marks (by Unicode scalar), compared after NFKD, without nonspacing
/// marks and with A–Z lowercased ("VIDÉO" and "ＭＶ" match). "M/V", "M V", "M.V" and "M-V" count as "mv".
public enum TitleNoise {
    /// The setting's UserDefaults key (and its key in a backup, on both platforms).
    public static let defaultsKey = "nowPlaying.cleanTitles"

    /// Settings › Now Playing › Clean Up Song Titles (on by default). Read by `Track.displayTitle`. Observable: a view
    /// that shows `displayTitle` draws again when it changes. Starts from the stored value; the app's model writes it.
    public static var isEnabled: Bool {
        get { TitleNoiseSetting.shared.isEnabled }
        set { TitleNoiseSetting.shared.isEnabled = newValue }
    }

    /// The title as shown: cleaned when `isEnabled`, else as it is.
    public static func display(_ title: String) -> String { isEnabled ? cleaned(title) : title }

    /// `clean` remembered by title: list rows draw again on every player change, and cleaning tokenizes the title.
    private static let memo = Memo()

    private final class Memo: Sendable {
        let map = Mutex<[String: String]>([:])
    }

    private static func cleaned(_ title: String) -> String {
        if let known = memo.map.withLock({ $0[title] }) { return known }
        let result = clean(title)
        memo.map.withLock { map in
            if map.count >= 4096 { map.removeAll(keepingCapacity: true) }
            map[title] = result
        }
        return result
    }

    // Words compare folded (see `fold`). Keep these lists identical to TitleNoise.cs.
    private static let official: Set<String> = [
        "official", "officiel", "officielle", "oficial", "oficiales", "offiziell", "offizielles", "offizielle",
        "offizieller", "oficjalny", "oficjalne", "oficjalna", "ufficiale", "officieel", "officiell",
    ]

    private static let strong: Set<String> = official.union([
        "video", "videos", "videoclip", "videoclipe", "clipe", "clip", "klip", "wideoklip", "musikvideo", "musicvideo",
        "teledysk", "visualizer", "visualiser", "audio", "lyrics", "lyric", "letra", "letras", "paroles", "songtext",
        "tekst", "hd", "hq", "uhd", "fhd", "hdr", "4k", "8k", "480p", "720p", "1080p", "1440p", "2160p", "mv",
        "explicit",
    ])

    private static let weak: Set<String> = [
        "music", "musique", "musica", "musical", "musik", "muzyka", "muzyczny", "piosenki", "with", "and", "en", "con",
        "y", "et", "und", "i", "de", "the", "out", "now", "new", "full", "only", "high", "quality",
    ]

    /// Quality tags rule 3 cuts off the end once something else went.
    private static let quality: Set<String> = [
        "hd", "hq", "uhd", "fhd", "hdr", "4k", "8k", "480p", "720p", "1080p", "1440p", "2160p",
    ]

    private static let openers: [Unicode.Scalar] = ["(", "[", "【", "（", "［", "〔"]
    private static let closers: [Unicode.Scalar] = [")", "]", "】", "）", "］", "〕"]
    /// Open punctuation that closes with something other than close punctuation: not a bracket for `depths`.
    private static let lowQuotes: Set<Unicode.Scalar> = ["\u{201A}", "\u{201E}", "\u{2E42}"]
    private static let separators: [[Unicode.Scalar]] =
        [" | ", " ｜ ", " // ", " - ", " – ", " — "].map { Array($0.unicodeScalars) }
    /// `separators[dashSeparators...]` can also part an artist from the song ("India.Arie - Video").
    private static let dashSeparators = 3
    private static let dangling = Set("-–—|｜/:·•,".unicodeScalars)
    private static let mvGaps: Set<String> = ["/", " ", ".", "-"]

    /// A word: its scalar offsets in the text it came from and its folded form.
    private struct Token {
        var start: Int
        var end: Int
        var word: String
    }

    /// The title without upload noise; the title itself when nothing is noise or nothing else would stay.
    public static func clean(_ title: String) -> String {
        if title.isEmpty { return title }
        var removed = false
        var s = removeBrackets(Array(title.unicodeScalars), removed: &removed)
        s = removeTails(s, removed: &removed)
        s = removeTrailingRun(s, removed: &removed)
        if !removed { return title }
        s = removeQualityRun(s)
        let tidy = tidied(s)
        return tokenize(tidy).isEmpty ? title : string(tidy)
    }

    // MARK: Rule 1: bracketed segments

    private struct Frame {
        var opener: Unicode.Scalar
        var text: [Unicode.Scalar] = []
        var removedInside = false
    }

    private static func removeBrackets(_ s: [Unicode.Scalar], removed: inout Bool) -> [Unicode.Scalar] {
        var stack = [Frame(opener: "\0")]
        for c in s {
            if openers.contains(c) {
                stack.append(Frame(opener: c))
                continue
            }
            if let closer = closers.firstIndex(of: c), stack.count > 1,
               openers.firstIndex(of: stack[stack.count - 1].opener) == closer {
                let top = stack.removeLast()
                let words = tokenize(top.text)
                if isNoise(words) || (top.removedInside && words.isEmpty) {
                    stack[stack.count - 1].text.append(" ")
                    stack[stack.count - 1].removedInside = true
                    removed = true
                } else {
                    stack[stack.count - 1].text.append(top.opener)
                    stack[stack.count - 1].text.append(contentsOf: top.text)
                    stack[stack.count - 1].text.append(c)
                }
                continue
            }
            stack[stack.count - 1].text.append(c)
        }
        // Unclosed brackets stay as they were written.
        while stack.count > 1 {
            let top = stack.removeLast()
            stack[stack.count - 1].text.append(top.opener)
            stack[stack.count - 1].text.append(contentsOf: top.text)
        }
        return stack[0].text
    }

    // MARK: Rule 2: " - Official Video" tails

    private static func removeTails(_ text: [Unicode.Scalar], removed: inout Bool) -> [Unicode.Scalar] {
        var s = text
        while true {
            let depth = depths(s)
            let (cut, length, kind) = lastSeparator(s, depth, end: s.count)
            if cut < 0 { return s }
            let head = Array(s[..<cut])
            let tail = tokenize(Array(s[(cut + length)...]))
            if !isNoise(tail) || tokenize(head).isEmpty { return s }
            if kind >= dashSeparators, !(tail.count >= 2 && tail.contains(where: { strong.contains($0.word) })),
               lastSeparator(s, depth, end: cut).position < 0 {
                return s
            }
            s = head
            removed = true
        }
    }

    /// The last separator outside brackets that ends by `end`: its position (-1 when there is none), length and index
    /// in `separators`.
    private static func lastSeparator(_ s: [Unicode.Scalar], _ depth: [Int], end: Int)
        -> (position: Int, length: Int, kind: Int) {
        var p = end - 1
        while p >= 0 {
            if depth[p] == 0 {
                for (k, separator) in separators.enumerated() where p + separator.count <= end
                    && Array(s[p..<(p + separator.count)]) == separator {
                    return (p, separator.count, k)
                }
            }
            p -= 1
        }
        return (-1, 0, -1)
    }

    // MARK: Rule 3: "Song Official Music Video"

    private static func removeTrailingRun(_ s: [Unicode.Scalar], removed: inout Bool) -> [Unicode.Scalar] {
        let words = tokenize(s)
        var start = words.count
        while start > 0, isNoiseWord(words[start - 1].word) { start -= 1 }
        guard let first = (start..<words.count).first(where: { official.contains(words[$0].word) }), first > 0
        else { return s }
        let another = words[(first + 1)...].contains { strong.contains($0.word) && !official.contains($0.word) }
        if !another || depths(s)[words[first].start] != 0 { return s }
        removed = true
        return Array(s[..<words[first].start])
    }

    private static func removeQualityRun(_ s: [Unicode.Scalar]) -> [Unicode.Scalar] {
        let words = tokenize(s)
        var start = words.count
        while start > 0, quality.contains(words[start - 1].word) || words[start - 1].word == "full" { start -= 1 }
        let hasQuality = words[start...].contains { quality.contains($0.word) }
        if start == 0 || !hasQuality || depths(s)[words[start].start] != 0 { return s }
        return Array(s[..<words[start].start])
    }

    // MARK: Rule 4: tidying

    private static func tidied(_ s: [Unicode.Scalar]) -> [Unicode.Scalar] {
        var b: [Unicode.Scalar] = []
        b.reserveCapacity(s.count)
        var i = 0
        while i < s.count {
            if s[i].properties.isWhitespace {
                var j = i + 1
                while j < s.count, s[j].properties.isWhitespace { j += 1 }
                let before = b.last.map { openers.contains($0) } ?? false
                let after = j < s.count && closers.contains(s[j])
                if !before && !after { b.append(" ") }
                i = j
                continue
            }
            b.append(s[i])
            i += 1
        }
        var start = 0
        var end = b.count
        while start < end, b[start] == " " || dangling.contains(b[start]) { start += 1 }
        while end > start, b[end - 1] == " " || dangling.contains(b[end - 1]) { end -= 1 }
        return Array(b[start..<end])
    }

    // MARK: Words

    private static func isNoiseWord(_ word: String) -> Bool {
        strong.contains(word) || weak.contains(word) || isYear(word)
    }

    private static func isYear(_ word: String) -> Bool {
        let u = Array(word.unicodeScalars)
        return u.count == 4 && (word.hasPrefix("19") || word.hasPrefix("20")) && u.allSatisfy { $0.value >= 0x30 && $0.value <= 0x39 }
    }

    /// Every word is noise and at least one is a strong noise word, or "out" "now" stand in it.
    private static func isNoise(_ words: [Token]) -> Bool {
        guard !words.isEmpty, words.allSatisfy({ isNoiseWord($0.word) }) else { return false }
        return words.indices.contains { i in
            strong.contains(words[i].word) || (words[i].word == "out" && i + 1 < words.count && words[i + 1].word == "now")
        }
    }

    /// Bracket depth before each scalar offset: any open punctuation (Ps, but not `lowQuotes`) opens, any close
    /// punctuation (Pe) closes, never below 0.
    private static func depths(_ s: [Unicode.Scalar]) -> [Int] {
        var result = [Int](repeating: 0, count: s.count + 1)
        var depth = 0
        for (i, c) in s.enumerated() {
            result[i] = depth
            let category = c.properties.generalCategory
            if category == .openPunctuation, !lowQuotes.contains(c) {
                depth += 1
            } else if category == .closePunctuation, depth > 0 {
                depth -= 1
            }
        }
        result[s.count] = depth
        return result
    }

    private static func isWordScalar(_ c: Unicode.Scalar) -> Bool {
        switch c.properties.generalCategory {
        case .uppercaseLetter, .lowercaseLetter, .titlecaseLetter, .modifierLetter, .otherLetter, .decimalNumber,
             .nonspacingMark, .spacingMark:
            true
        default:
            false
        }
    }

    private static func tokenize(_ s: [Unicode.Scalar]) -> [Token] {
        var words: [Token] = []
        var start = -1
        for (i, c) in s.enumerated() {
            let word = isWordScalar(c)
            if word && start < 0 {
                start = i
            } else if !word && start >= 0 {
                words.append(Token(start: start, end: i, word: fold(s[start..<i])))
                start = -1
            }
        }
        if start >= 0 { words.append(Token(start: start, end: s.count, word: fold(s[start...]))) }
        // "M/V", "M V", "M.V", "M-V" are one word, "mv".
        var k = words.count - 2
        while k >= 0 {
            if words[k].word == "m", words[k + 1].word == "v",
               mvGaps.contains(string(Array(s[words[k].end..<words[k + 1].start]))) {
                words[k] = Token(start: words[k].start, end: words[k + 1].end, word: "mv")
                words.remove(at: k + 1)
            }
            k -= 1
        }
        return words
    }

    /// NFKD, nonspacing marks dropped, A–Z lowercased (only ASCII: noise words are ASCII).
    private static func fold(_ scalars: ArraySlice<Unicode.Scalar>) -> String {
        var out = String.UnicodeScalarView()
        for c in string(Array(scalars)).decomposedStringWithCompatibilityMapping.unicodeScalars
        where c.properties.generalCategory != .nonspacingMark {
            if c.value >= 0x41, c.value <= 0x5A, let lower = Unicode.Scalar(c.value + 32) {
                out.append(lower)
            } else {
                out.append(c)
            }
        }
        return String(out)
    }

    private static func string(_ scalars: [Unicode.Scalar]) -> String {
        var view = String.UnicodeScalarView()
        view.append(contentsOf: scalars)
        return String(view)
    }
}

/// The observable flag behind `TitleNoise.isEnabled`. Sendable: the value sits in a mutex, so any thread may read it,
/// and SwiftUI views that read it (through `Track.displayTitle`) are told when it changes.
public final class TitleNoiseSetting: Observable, Sendable {
    public static let shared = TitleNoiseSetting()

    private let registrar = ObservationRegistrar()
    private let value: Mutex<Bool>

    init(defaults: UserDefaults = .standard) {
        value = Mutex(defaults.object(forKey: TitleNoise.defaultsKey) as? Bool ?? true)
    }

    public var isEnabled: Bool {
        get {
            registrar.access(self, keyPath: \.isEnabled)
            return value.withLock { $0 }
        }
        set {
            guard newValue != value.withLock({ $0 }) else { return }
            registrar.withMutation(of: self, keyPath: \.isEnabled) {
                value.withLock { $0 = newValue }
            }
        }
    }
}

extension Track {
    /// The title as the listener reads it: without upload noise such as "(Official Video)" while Settings › Now Playing ›
    /// Clean Up Song Titles is on (`TitleNoise`). Display only: matching, Canvas, search, downloads and everything
    /// stored keep `title`.
    public var displayTitle: String { TitleNoise.display(title) }
}

extension MediaItem {
    /// `title` as the listener reads it: a song's `Track.displayTitle`; albums, artists and playlists as they are.
    public var displayTitle: String {
        if case .track(let track) = self { return track.displayTitle }
        return title
    }
}
