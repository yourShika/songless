import Foundation

// The songs of a long DJ set, read from the description its uploader wrote ("12:34 Artist - Title"). Port:
// windows/src/OpenMusic.Core/Support/Tracklist.cs, the same rules; both run Fixtures/tracklists.json.

/// One song of a set.
public struct TracklistEntry: Codable, Hashable, Sendable {
    /// Where it starts in the set, seconds.
    public let start: TimeInterval
    public let title: String
    public let artist: String?

    public init(start: TimeInterval, title: String, artist: String? = nil) {
        self.start = start
        self.title = title
        self.artist = artist
    }

    /// "Artist - Title", or the title alone.
    public var text: String { artist.map { "\($0) - \(title)" } ?? title }

    /// What to search a service for: without the label and other notes in square brackets. Nil for a song the uploader
    /// doesn't know either ("ID - ID") and for an intro.
    public var searchText: String? {
        let clean = text.replacingOccurrences(of: #"\s*\[[^\]]*\]"#, with: "", options: .regularExpression).trimmingCharacters(in: .whitespaces)
        func unknown(_ part: String) -> Bool { ["id", "???", "??", "?", "unknown", "unreleased", "unreleased id"].contains(part.lowercased()) }
        let name = title.replacingOccurrences(of: #"\s*\[[^\]]*\]"#, with: "", options: .regularExpression).trimmingCharacters(in: .whitespaces)
        if unknown(name) || (artist == nil && ["intro", "outro"].contains(name.lowercased())) { return nil }
        return clean.isEmpty ? nil : clean
    }
}

public struct Tracklist: Codable, Hashable, Sendable {
    public let entries: [TracklistEntry]

    public init(entries: [TracklistEntry]) { self.entries = entries }

    /// Shorter songs are no sets.
    public static let minLength: TimeInterval = 15 * 60
    public static let maxEntries = 300
    /// Back goes to the song before only this soon after a song's start, as the player's own Previous does.
    static let restart: TimeInterval = 3

    /// Reads a description. Nil unless it lists at least three songs at times that rise and reach well into the set:
    /// nothing shown is better than wrong marks.
    public static func parse(_ description: String, duration: TimeInterval?) -> Tracklist? {
        if let duration, duration < minLength { return nil }
        guard description.utf8.count <= 200_000 else { return nil }
        var entries: [TracklistEntry] = []
        var dropped = 0
        /// A line with nothing but a time: the song is on the next one.
        var waiting: TimeInterval?
        func add(_ start: TimeInterval, _ text: String) {
            guard entries.count < maxEntries else { return }
            if let last = entries.last, start <= last.start { dropped += 1; return }
            if let duration, start >= duration { dropped += 1; return }
            let short = String(text.prefix(200))
            if let (artist, title) = SongListText.split(short, at: [" - ", " – ", " — "]) {
                entries.append(TracklistEntry(start: start, title: title, artist: artist))
            } else {
                entries.append(TracklistEntry(start: start, title: short))
            }
        }
        for raw in description.components(separatedBy: .newlines) {
            let line = replace(link, raw, with: " ").trimmingCharacters(in: .whitespaces)
            guard !line.isEmpty else { continue }
            guard let (start, rest) = time(in: line) else {
                if let time = waiting {
                    let text = clean(line)
                    if hasLetters(text) { add(time, text) }
                }
                waiting = nil
                continue
            }
            let text = clean(rest)
            if hasLetters(text) {
                add(start, text)
                waiting = nil
            } else {
                waiting = start
            }
        }
        guard entries.count >= 3, dropped * 4 <= entries.count, let last = entries.last else { return nil }
        let length = duration ?? last.start
        guard length >= minLength, last.start >= length * 0.25 else { return nil }
        return Tracklist(entries: entries)
    }

    // MARK: Where the set is

    /// The song at `time`. Nil before the first one starts.
    public func index(at time: TimeInterval) -> Int? {
        var low = 0, high = entries.count
        while low < high {
            let mid = (low + high) / 2
            if entries[mid].start <= time + 0.25 { low = mid + 1 } else { high = mid }
        }
        return low > 0 ? low - 1 : nil
    }

    /// Where the next song starts; nil in the last one.
    public func next(after time: TimeInterval) -> TimeInterval? {
        let next = (index(at: time) ?? -1) + 1
        return next < entries.count ? entries[next].start : nil
    }

    /// Where this song starts, or the one before when this one just started; the set's start in the first one.
    public func previous(before time: TimeInterval) -> TimeInterval {
        guard let index = index(at: time) else { return 0 }
        if time - entries[index].start > Self.restart { return entries[index].start }
        return index > 0 ? entries[index - 1].start : 0
    }

    /// Where song `index` ends: where the next one starts, or the end of the set.
    public func end(of index: Int, duration: TimeInterval?) -> TimeInterval? {
        index + 1 < entries.count ? entries[index + 1].start : duration
    }

    // MARK: Reading a line

    /// The line's first time, and the line without it (and without the end, in "00:00 - 03:45").
    static func time(in line: String) -> (start: TimeInterval, rest: String)? {
        let whole = NSRange(line.startIndex..., in: line)
        for found in clock.matches(in: line, range: whole) {
            func number(_ i: Int) -> Int? { Range(found.range(at: i), in: line).flatMap { Int(line[$0]) } }
            guard let minutes = number(2), let seconds = number(3) else { continue }
            let hours = number(1)
            if hours != nil, minutes > 59 { continue }
            guard let range = Range(found.range, in: line) else { continue }
            return (TimeInterval((hours ?? 0) * 3600 + minutes * 60 + seconds), line[..<range.lowerBound] + " " + line[range.upperBound...])
        }
        return nil
    }

    /// Without the number in front, bullets, and what is left over at either end.
    static func clean(_ text: String) -> String {
        var text = text.trimmingCharacters(in: .whitespaces)
        text = replace(edge, text, with: "")
        text = replace(number, text, with: "")
        text = replace(edge, text, with: "")
        text = replace(tail, text, with: "")
        return replace(spaces, text, with: " ").trimmingCharacters(in: .whitespaces)
    }

    private static func hasLetters(_ text: String) -> Bool { text.unicodeScalars.contains { $0.properties.isAlphabetic || ("0"..."9").contains($0) } || text.contains("?") }

    private static func replace(_ pattern: NSRegularExpression, _ text: String, with new: String) -> String {
        pattern.stringByReplacingMatches(in: text, range: NSRange(text.startIndex..., in: text), withTemplate: new)
    }

    // The patterns are constants, and the tests use every one.
    private static func regex(_ pattern: String) -> NSRegularExpression { try! NSRegularExpression(pattern: pattern) }
    private static let timePattern = #"(?:(\d{1,2}):)?(\d{1,3}):([0-5]\d)"#
    /// A time with its brackets, and the end of a range.
    private static let clock = regex(#"[\[(<{]?\s*(?<![\d:.,])"# + timePattern + #"(?![\d:])(?:\s*[-–—]\s*(?:\d{1,2}:)?\d{1,3}:[0-5]\d(?![\d:]))?\s*[\])>}]?"#)
    private static let link = regex(#"https?://\S+"#)
    private static let edge = regex(#"^[\s\-–—|:.,~>•·●▪‣◦*►▶♪♫✓]+"#)
    private static let number = regex(#"^(?:#\s?\d{1,3}[.):]?\s*|\d{1,3}\s?[.)\]:]\s*|\d{1,3}\s+[-–—]\s+|0\d\s+)"#)
    private static let tail = regex(#"[\s\-–—|:,~•·]+$"#)
    private static let spaces = regex(#"\s+"#)
}
