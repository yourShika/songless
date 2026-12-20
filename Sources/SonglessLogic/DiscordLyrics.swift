import Foundation

/// The song's lyrics in the Discord status, the way Overtone shows them: the line sung now under the title ("♪ …"), while
/// the artist moves to the cover's text. Discord takes one update about every 4 s and fast songs change lines every 2, so
/// the lines one update has to cover are joined with " · " when they fit together; a line is cut
/// only when it is too long for Discord by itself (`DiscordText.clip`, when it is sent), and nothing is joined across a line without words (a break). Windows and Android: DiscordLyrics.cs.
public enum DiscordLyrics {
    /// What fits beside "♪ " in Discord's 128 bytes (UTF-8, as Discord counts: `DiscordText`).
    public static let maxBytes = 124

    /// A line stands at most this long (the last one, or one before a long break without a mark).
    public static let longestHold: TimeInterval = 12

    public static let separator = " · "

    /// What to show at one moment: the text (nil for none: the artist shows) and when the first line not in it starts, in
    /// song seconds (nil when no line follows).
    public struct View: Hashable, Sendable {
        public var text: String?
        public var next: TimeInterval?

        public init(text: String?, next: TimeInterval?) {
            self.text = text
            self.next = next
        }
    }

    /// The view at `seconds`, joining the lines that start within `reach` seconds of it.
    public static func at(_ lyrics: Lyrics, seconds: TimeInterval, reach: TimeInterval) -> View {
        let lines = lyrics.lines
        // A quarter second early, as the lyrics on screen.
        let at = seconds + 0.25
        guard let first = lineIndex(lines, at) else { return View(text: nil, next: after(lines, -1)) }
        let text = trimmed(lines[first].text)
        let next = after(lines, first)
        if text.isEmpty || at - lines[first].time! > longestHold { return View(text: nil, next: next) }
        var last = first
        var length = text.utf8.count
        var joined = [text]
        while let k = following(lines, last) {
            if lines[k].time! >= at + reach { break }
            let more = trimmed(lines[k].text)
            if more.isEmpty || length + separator.utf8.count + more.utf8.count > maxBytes { break }
            joined.append(more)
            length += separator.utf8.count + more.utf8.count
            last = k
        }
        return View(text: joined.joined(separator: separator), next: after(lines, last))
    }

    /// The first moment after `seconds` (song seconds) at which `at(_:seconds:reach:)` may give another text: the line
    /// after the one sung now starts, the line sung now has stood its longest, or the next line comes within reach. nil
    /// when nothing changes any more. The iPhone has no clock ticking a few times a second for the status, so it wakes
    /// then (a little after: the change is strict).
    public static func nextChange(_ lyrics: Lyrics, seconds: TimeInterval, reach: TimeInterval) -> TimeInterval? {
        let lines = lyrics.lines
        let at = seconds + 0.25
        var moments: [TimeInterval] = []
        if let first = lineIndex(lines, at) {
            if let following = after(lines, first) { moments.append(following) }
            let start = lines[first].time!
            if !trimmed(lines[first].text).isEmpty, at - start <= longestHold { moments.append(start + longestHold) }
            let view = Self.at(lyrics, seconds: seconds, reach: reach)
            if view.text != nil, let next = view.next { moments.append(next - reach) }
        } else if let firstLine = after(lines, -1) {
            moments.append(firstLine)
        }
        return moments.filter { $0 > at }.min().map { $0 - 0.25 }
    }

    /// The last synced line that started at or before `seconds` (Windows `Lyrics.LineIndex`).
    private static func lineIndex(_ lines: [LyricLine], _ seconds: TimeInterval) -> Int? {
        var found: Int?
        for (i, line) in lines.enumerated() {
            guard let time = line.time else { continue }
            if time <= seconds { found = i } else { break }
        }
        return found
    }

    private static func following(_ lines: [LyricLine], _ index: Int) -> Int? {
        var i = index + 1
        while i < lines.count {
            if lines[i].time != nil { return i }
            i += 1
        }
        return nil
    }

    private static func after(_ lines: [LyricLine], _ index: Int) -> TimeInterval? {
        following(lines, index).flatMap { lines[$0].time }
    }

    /// The line's text, or empty for one without words ("♪", "..."): a break, as on Discord "♪ ♪" says nothing.
    private static func trimmed(_ text: String) -> String {
        let trimmed = text.trimmingCharacters(in: .whitespacesAndNewlines)
        return trimmed.contains { $0.isLetter || $0.isNumber } ? trimmed : ""
    }
}
