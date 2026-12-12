import Foundation

/// A line of text in a picture, as text recognition gives it: its place as a share of the picture (0...1), from the
/// top left corner.
public struct SeenLine: Sendable, Hashable {
    public var text: String
    public var x: Double
    public var y: Double
    public var width: Double
    public var height: Double

    public init(text: String, x: Double, y: Double, width: Double, height: Double) {
        self.text = text
        self.x = x
        self.y = y
        self.width = width
        self.height = height
    }

    var middle: Double { y + height / 2 }
}

/// Songs from text somebody wrote or copied, or from a screenshot of a playlist: "Artist - Title", "Title by Artist",
/// numbered lists, tables, lists with a time per song, links, and the two-line rows of Spotify, YouTube Music and Apple
/// Music. Times, counts and buttons are left out. What comes out is only a guess to search with; the review page shows
/// every match.
///
/// Port: windows/src/OpenMusic.Core/Support/SongListText.cs, with the same cases (Fixtures/song-lists.json).
public enum SongListText {
    public struct Found: Sendable, Equatable {
        /// The list's name, when it says one.
        public var name: String?
        public var songs: [PlaylistFileEntry]

        public init(name: String? = nil, songs: [PlaylistFileEntry] = []) {
            self.name = name
            self.songs = songs
        }
    }

    public static let maxSongs = 1000
    static let maxLength = 400_000

    // MARK: Text

    /// `titleFirst`: "Title - Artist" instead of "Artist - Title".
    public static func parse(_ text: String, titleFirst: Bool = false) -> Found {
        let raw = PlaylistFiles.lines(String(text.prefix(maxLength))).map { SharedPlaylist.clean($0, max: 600, tabs: true) }
        var found = Found()
        var lines = raw
        if let name = heading(raw) {
            found.name = name.text
            lines.removeSubrange(0...name.line)
        }
        // "7 Years" keeps its number, "7 Song / 8 Song / 9 Song" loses it.
        let numbers = lines.compactMap { match(Pattern.bareNumber, $0)?[1] }.compactMap { Int($0) }
        let counted = numbers.count >= 3 && zip(numbers, numbers.dropFirst()).filter { $1 == $0 + 1 }.count >= (numbers.count - 1) * 4 / 5
        let cleaned = lines.map { line -> Line in
            var line = Line(line)
            line.strip(number: counted)
            return line
        }
        let words = cleaned.filter { !$0.isNoise }
        // "by" is in many titles ("Stand by Me"): it only means the artist when the list is written that way.
        let by = words.filter { $0.link.isEmpty && split($0.text) == nil && match(Pattern.by, $0.text) != nil }.count
        let usesBy = by >= 2 && by * 2 >= words.count || (words.count == 1 && by == 1 && "\"“„«".contains(words[0].text.first ?? " "))
        let dashed = words.filter { split($0.text) != nil || $0.text.contains("\t") || !$0.link.isEmpty }.count
        if !usesBy, dashed * 3 < words.count, let pairs = pairs(cleaned) {
            found.songs = pairs
        } else {
            // Songless's own shared text: "Title — Artist link".
            let shared = words.contains { !$0.link.isEmpty && $0.text.contains(sharedDash) }
            found.songs = words.compactMap { song($0, titleFirst: titleFirst, usesBy: usesBy, shared: shared) }
        }
        found.songs = Array(found.songs.prefix(maxSongs))
        return found
    }

    /// The songs as lines to check and correct, the way `parse` reads them.
    public static func text(of songs: [PlaylistFileEntry], titleFirst: Bool = false) -> String {
        songs.map { song in
            let name = song.artist.isEmpty ? song.title : titleFirst ? "\(song.title) - \(song.artist)" : "\(song.artist) - \(song.title)"
            return song.duration.map { "\(name) (\(PlaylistFiles.formatDuration($0)))" } ?? name
        }.joined(separator: "\n")
    }

    /// Songs of another screenshot after the ones before: where the list was scrolled, the same ones show twice.
    public static func joined(_ songs: [PlaylistFileEntry], _ more: [PlaylistFileEntry]) -> [PlaylistFileEntry] {
        func key(_ song: PlaylistFileEntry) -> String { (song.artist + "|" + song.title).lowercased() }
        var seen = Set(songs.map(key))
        return songs + more.filter { seen.insert(key($0)).inserted }
    }

    /// A list's name on its first line: followed by an empty line, and not a song itself while the rest are.
    private static func heading(_ lines: [String]) -> (text: String, line: Int)? {
        guard let first = lines.firstIndex(where: { !$0.isEmpty }), first + 2 < lines.count, lines[first + 1].isEmpty else { return nil }
        let line = Line(lines[first])
        guard !line.isNoise, line.link.isEmpty, split(line.text) == nil, !line.text.contains("\t") else { return nil }
        let rest = lines[(first + 2)...].map(Line.init).filter { !$0.isNoise }
        guard rest.count >= 2, rest.filter({ split($0.text) != nil || match(Pattern.by, $0.text) != nil || !$0.link.isEmpty }).count * 2 >= rest.count else { return nil }
        return (line.text, first)
    }

    /// Title and artist on two lines, told by what stands between the songs (empty lines, times, numbers). Nil when the
    /// lines don't come in twos.
    private static func pairs(_ lines: [Line]) -> [PlaylistFileEntry]? {
        var groups: [[Line]] = []
        var group: [Line] = []
        var times: [Int: TimeInterval] = [:]
        for line in lines {
            if line.isNoise {
                if let time = line.time { times[group.isEmpty ? groups.count - 1 : groups.count] = time }
                if !group.isEmpty { groups.append(group) }
                group = []
            } else {
                group.append(line)
            }
        }
        if !group.isEmpty { groups.append(group) }
        let twos = groups.enumerated().filter { $0.element.count == 2 || $0.element.count == 3 }
        guard twos.count >= 2, twos.count * 10 >= groups.count * 7 else { return nil }
        return twos.map { at, group in
            var (artist, album) = credits(group[1].text)
            if album.isEmpty, group.count == 3 { album = group[2].text }
            artist = unquoted(artist)
            return PlaylistFileEntry(title: unquoted(group[0].text), artist: artist, album: album, duration: times[at] ?? group[0].time)
        }
    }

    /// One line without its bullet, number and times.
    struct Line {
        var text: String
        var link = ""
        /// The song's length: a time at the end (one at the start is where it begins in a mix).
        var time: TimeInterval?
        var isNoise = false

        init(_ raw: String) {
            text = raw.trimmingCharacters(in: .whitespaces)
            if let found = match(Pattern.link, text) {
                link = found[0]
                while let last = link.last, ".,;)]>".contains(last) { link.removeLast() }
                text = text.replacingOccurrences(of: found[0], with: " ").trimmingCharacters(in: .whitespaces)
            }
            strip(number: false)
        }

        mutating func strip(number: Bool) {
            if link.isEmpty, text.isEmpty { isNoise = true; return }
            if let only = match(Pattern.onlyTime, text) {
                time = PlaylistFiles.parseDuration(only[1])
                isNoise = link.isEmpty
                return
            }
            text = replace(Pattern.bullet, text)
            text = replace(Pattern.leadingTime, text)
            text = replace(Pattern.number, text)
            // "01 - Artist - Title"
            if let found = match(Pattern.dashedNumber, text) { text = found[1] }
            if number { text = replace(Pattern.bareNumberStart, text) }
            // "JAY - 4:44" is a title, not a length.
            if let end = match(Pattern.trailingTime, text), match(Pattern.openDash, end[1]) == nil {
                text = end[1].trimmingCharacters(in: .whitespaces)
                time = PlaylistFiles.parseDuration(end[2])
            }
            if text.isEmpty { isNoise = link.isEmpty } else if link.isEmpty { isNoise = SongListText.isNoise(text) }
        }
    }

    private static func song(_ line: Line, titleFirst: Bool, usesBy: Bool, shared: Bool) -> PlaylistFileEntry? {
        var entry = PlaylistFileEntry(duration: line.time, link: line.link)
        guard !line.text.isEmpty else { return line.link.isEmpty ? nil : entry }
        if line.text.contains("\t") {
            // A table: title, artist, album, with numbers and times between them.
            let cells = line.text.components(separatedBy: "\t").map { $0.trimmingCharacters(in: .whitespaces) }
                .filter { !$0.isEmpty && match(Pattern.symbols, $0) == nil }
            guard let title = cells.first else { return nil }
            entry.title = unquoted(title)
            if cells.count > 1 { entry.artist = cells[1] }
            if cells.count > 2 { entry.album = cells[2] }
            entry.duration = entry.duration ?? line.text.components(separatedBy: "\t").compactMap { match(Pattern.onlyTime, $0.trimmingCharacters(in: .whitespaces)).flatMap { PlaylistFiles.parseDuration($0[1]) } }.last
            return entry
        }
        if usesBy, split(line.text) == nil, let found = match(Pattern.by, line.text) {
            entry.title = unquoted(found[1])
            entry.artist = found[2].trimmingCharacters(in: .whitespaces)
            return entry
        }
        let ownDash = shared && line.text.contains(sharedDash)
        guard let (first, second) = split(line.text, titleFirst: titleFirst || ownDash, at: ownDash ? [sharedDash] : dashes) else {
            entry.title = unquoted(line.text)
            return entry
        }
        // A part in quotes is the title.
        let titleLeads = isQuoted(first) != isQuoted(second) ? isQuoted(first) : titleFirst || ownDash
        entry.title = unquoted(titleLeads ? first : second)
        entry.artist = unquoted(titleLeads ? second : first)
        return entry
    }

    private static let sharedDash = " — "
    private static let dashes = [" - ", " – ", " — ", " | "]

    /// The two halves at a dash (or bar) with room around it: the first one, or with the title in front the last one
    /// ("Title - Live - Artist").
    static func split(_ text: String, titleFirst: Bool = false, at marks: [String] = dashes) -> (String, String)? {
        var best: Range<String.Index>?
        for mark in marks {
            guard let at = text.range(of: mark, options: titleFirst ? .backwards : []), at.lowerBound > text.startIndex else { continue }
            if let known = best, titleFirst ? at.lowerBound < known.lowerBound : at.lowerBound > known.lowerBound { continue }
            best = at
        }
        guard let at = best else { return nil }
        let a = text[..<at.lowerBound].trimmingCharacters(in: .whitespaces), b = text[at.upperBound...].trimmingCharacters(in: .whitespaces)
        return a.isEmpty || b.isEmpty ? nil : (a, b)
    }

    /// The line under a title: "Song • Artist • Album • 3:45", "E Artist", "Artist". Kinds, times, years and counts go.
    static func credits(_ line: String) -> (artist: String, album: String) {
        let line = replace(Pattern.explicit, line)
        let parts = line.components(separatedBy: CharacterSet(charactersIn: "•·")).map { $0.trimmingCharacters(in: .whitespaces) }
            .filter { !$0.isEmpty && !isNoise($0) && !kinds.contains($0.lowercased()) }
        let artist = replace(Pattern.topic, parts.first ?? "")
        return (artist, parts.count > 1 ? parts[1] : "")
    }

    private static func isQuoted(_ text: String) -> Bool { match(Pattern.quoted, text) != nil }

    private static func unquoted(_ text: String) -> String {
        match(Pattern.quoted, text)?[1].trimmingCharacters(in: .whitespaces) ?? text
    }

    // MARK: Pictures

    /// The songs in a screenshot. The rows share a left edge; whether a song has one line or two shows in the distances.
    public static func parse(_ seen: [SeenLine]) -> Found {
        let lines = seen.map { line in
            var line = line
            line.text = SharedPlaylist.clean(line.text, max: 300)
            return line
        }.filter { !$0.text.isEmpty && $0.height > 0 }
        let texts = lines.filter { line in
            line.text.count > 1 && match(Pattern.count, line.text) == nil
                && (match(Pattern.symbols, line.text) == nil || match(Pattern.numberTitle, line.text) != nil)
        }
        guard !texts.isEmpty else { return Found() }
        // The left edge most lines share: titles and artists. Albums and lengths stand further right, numbers left of it.
        var edge = 0.0, most = 0
        for x in texts.map(\.x).sorted() {
            let count = texts.filter { abs($0.x - x) <= 0.025 }.count
            if count > most { (edge, most) = (x, count) }
        }
        // An explicit mark before the artist moves the name a little to the right.
        let column = texts.filter { $0.x >= edge - 0.03 && $0.x <= edge + 0.09 }.sorted { $0.middle < $1.middle }
        let times: [(y: Double, time: TimeInterval)] = lines.compactMap { line in
            guard let found = match(Pattern.onlyTime, line.text), let time = PlaylistFiles.parseDuration(found[1]) else { return nil }
            return (line.middle, time)
        }
        let limit = rowGap(column)
        var groups: [[SeenLine]] = []
        for line in column {
            if limit > 0, let last = groups.last?.last, line.middle - last.middle < limit { groups[groups.count - 1].append(line) } else { groups.append([line]) }
        }
        let heights = groups.map { $0[0].height }.sorted()
        let usual = heights[heights.count / 2]
        var found = Found()
        var top = 1.0
        for group in groups {
            let words = group.filter { !isNoise($0.text) || match(Pattern.numberTitle, $0.text) != nil }
            guard let first = words.first else { continue }
            // Much larger than the songs: the playlist's name.
            if first.height > usual * 1.5 { continue }
            let row = (group[0].y - group[0].height * 0.5)...(group[group.count - 1].y + group[group.count - 1].height * 1.5)
            var song: PlaylistFileEntry
            if limit > 0 {
                // Alone between rows of two: a heading or a button.
                guard words.count > 1 else { continue }
                song = Self.song(title: words.dropLast().map(\.text).joined(separator: " "), credits: words[words.count - 1].text)
            } else {
                let beside = texts.filter { $0.x > edge + 0.09 && abs($0.middle - first.middle) < first.height * 0.6 }.sorted { $0.x < $1.x }
                if let artist = beside.first {
                    song = PlaylistFileEntry(title: first.text, artist: artist.text, album: beside.count > 1 ? beside[1].text : "")
                } else if let one = parse(first.text).songs.first {
                    song = one
                } else {
                    continue
                }
            }
            if song.duration == nil { song.duration = times.first { row.contains($0.y) }?.time }
            found.songs.append(song)
            top = min(top, first.y)
        }
        found.name = texts.filter { $0.y < top && $0.height > usual * 1.5 && !isNoise($0.text) }.max { $0.height < $1.height }?.text
        found.songs = Array(found.songs.prefix(maxSongs))
        return found
    }

    /// A row's two lines. A YouTube video's title often holds the artist already, under it stands the channel.
    private static func song(title: String, credits line: String) -> PlaylistFileEntry {
        let (artist, album) = credits(line)
        if let (first, second) = split(title) {
            let channel = artist.lowercased().filter { $0.isLetter || $0.isNumber }, name = first.lowercased().filter { $0.isLetter || $0.isNumber }
            if !name.isEmpty, channel.hasPrefix(name) || name.hasPrefix(channel) || channel.hasSuffix("vevo") || channel.hasSuffix("official") {
                return PlaylistFileEntry(title: unquoted(second), artist: first, album: "")
            }
        }
        return PlaylistFileEntry(title: title, artist: artist, album: album)
    }

    /// Where the distance between two lines says a new song begins; 0 when every line is one.
    private static func rowGap(_ lines: [SeenLine]) -> Double {
        let gaps = zip(lines, lines.dropFirst()).map { $1.middle - $0.middle }.sorted()
        guard gaps.count >= 1 else { return 0 }
        // One song: its two lines stand closer than two rows would.
        if gaps.count == 1 { return gaps[0] < lines[0].height * 2.2 ? gaps[0] * 1.5 : 0 }
        var best = (ratio: 1.22, limit: 0.0)
        for i in 1..<gaps.count where gaps[i - 1] > 0 {
            let share = Double(i) / Double(gaps.count)
            guard share >= 0.34, share <= 0.8 else { continue }
            let ratio = gaps[i] / gaps[i - 1]
            if ratio > best.ratio { best = (ratio, (gaps[i] * gaps[i - 1]).squareRoot()) }
        }
        return best.limit
    }

    // MARK: What isn't a song

    /// Buttons, headings, counts and bare numbers of the services' pages, in the app's three languages.
    static func isNoise(_ text: String) -> Bool {
        let text = text.trimmingCharacters(in: .whitespaces)
        return text.count < 2 || match(Pattern.symbols, text) != nil || match(Pattern.count, text) != nil || match(Pattern.views, text) != nil
            || words.contains(text.lowercased())
    }

    /// What the services write before the artist.
    static let kinds: Set<String> = ["song", "songs", "video", "music video", "single", "ep", "titel", "lied", "musikvideo", "utwór", "teledysk", "wideo",
                                     "explicit", "lyrics", "songtext", "tekst", "youtube music", "spotify", "soundcloud", "apple music"]

    static let words: Set<String> = [
        "shuffle", "shuffle play", "play", "play all", "pause", "download", "downloaded", "add", "add songs", "add to this playlist", "follow", "following", "share", "edit",
        "sort", "lyrics", "explicit", "songs", "video", "search", "library", "your library", "premium", "browse", "listen now", "explore", "samples", "up next",
        "now playing", "queue", "playlist", "public playlist", "private playlist", "title", "artist", "album", "date added", "duration", "time", "find in playlist",
        "recommended songs", "see all", "show more", "save", "saved", "more",
        "zufällige wiedergabe", "zufall", "zufallswiedergabe", "abspielen", "wiedergabe", "wiedergeben", "herunterladen", "heruntergeladen", "hinzufügen", "folgen", "teilen",
        "bearbeiten", "sortieren", "songtext", "titel", "startseite", "suche", "suchen", "mediathek", "bibliothek", "deine bibliothek", "entdecken", "warteschlange",
        "öffentliche playlist", "private playlist", "interpret", "künstler", "künstler:in", "hinzugefügt am", "dauer", "jetzt hören", "empfohlene songs", "mehr anzeigen", "speichern",
        "odtwórz", "odtwarzaj losowo", "losowo", "odtwarzanie losowe", "pobierz", "pobrano", "dodaj", "obserwuj", "udostępnij", "edytuj", "sortuj", "tekst", "utwór", "utwory", "szukaj", "biblioteka",
        "twoja biblioteka", "strona główna", "eksploruj", "kolejka", "playlista", "publiczna playlista", "prywatna playlista", "tytuł", "wykonawca", "data dodania", "czas", "zapisz",
    ]

    enum Pattern {
        static let time = #"(?:\d{1,2}:)?\d{1,2}:\d{2}"#
        static let onlyTime = regex(#"^[\[(]?(\#(time))[\])]?$"#)
        static let leadingTime = regex(#"^[\[(]?\#(time)[\])]?\s*(?:[-–—|.]\s)?\s*(?=\S)"#)
        static let trailingTime = regex(#"^(.*\S)\s*[\s\[(•·|]\s*[\[(]?(\#(time))[\])]?$"#)
        static let openDash = regex(#"[-–—|]$"#)
        static let bullet = regex(#"^(?:[•·●▪‣◦*>►▶♪♫☐✓]+|[-–—](?=\s))\s*"#)
        static let number = regex(#"^(?:#\d{1,4}[.):]?\s+|\d{1,4}\s?[.)\]:](?:\s+|(?=[^\s\d])))"#)
        static let dashedNumber = regex(#"^\d{1,3}\s*[-–—]\s+(.+\s[-–—|]\s.+)$"#)
        static let bareNumber = regex(#"^\s*(\d{1,4})[\s\t]+\S"#)
        static let bareNumberStart = regex(#"^\d{1,4}[\s\t]+(?=\S)"#)
        static let by = regex(#"^(.+)\s+(?:by|von|autorstwa)\s+(.+)$"#)
        static let link = regex(#"https?://\S+"#)
        static let quoted = regex(#"^["“”„«»']\s*(.+?)\s*["“”„«»']$"#)
        static let explicit = regex(#"^(?:\[E\]|E|🅴)\s+(?=\S)"#)
        static let topic = regex(#"\s+-\s+Topic$"#)
        /// No letters at all.
        static let symbols = regex(#"^[^\p{L}]+$"#)
        /// "1979": in a picture a title, in a text the place in the list.
        static let numberTitle = regex(#"^\d{2,4}$"#)
        static let count = regex(#"^(?:ca\. |about )?\d[\d.,\s]*\s*(?:songs?|titel|titles?|tracks?|utwor\w*|utwór|piosen\w*|lieder|min\b|std\b|godz\b|hrs?\b|h\b|likes?|saves?|followers?|gefällt).*$"#)
        static let views = regex(#"^(?:\d[\d.,\s]*\s*(?:[KMB]|Tsd\.|Mio\.|Mrd\.|tys\.|mln|mld)?\s*(?:views?|aufrufe|wyświetle\w*)\b.*|vor \d+ \S+|\d+ \S+ (?:ago|temu))$"#)
    }

    struct Expression: @unchecked Sendable { let expression: NSRegularExpression }

    private static func regex(_ pattern: String) -> Expression {
        // The patterns are constants, and the tests use every one.
        Expression(expression: try! NSRegularExpression(pattern: pattern, options: [.caseInsensitive]))
    }

    /// The whole match and its groups; nil without one.
    static func match(_ pattern: Expression, _ text: String) -> [String]? {
        guard let found = pattern.expression.firstMatch(in: text, range: NSRange(text.startIndex..., in: text)) else { return nil }
        return (0..<found.numberOfRanges).map { Range(found.range(at: $0), in: text).map { String(text[$0]) } ?? "" }
    }

    static func replace(_ pattern: Expression, _ text: String) -> String {
        pattern.expression.stringByReplacingMatches(in: text, range: NSRange(text.startIndex..., in: text), withTemplate: "")
    }
}

extension Track {
    private static let textPrefix = "text:"
    private static let linkedKey = "listedID"

    /// A song from a list to look up (a file, a text, a screenshot), not from a service: `ConvertSession` searches for it,
    /// first on the service its link names, and remembers the choice by its artist and title.
    public init(listed entry: PlaylistFileEntry, service: ProviderID) {
        self.init(providerID: Self.textPrefix + (entry.artist + "|" + entry.title).lowercased() + (entry.title.isEmpty ? entry.link : ""),
                  provider: entry.linkedService ?? service, title: entry.title.isEmpty ? entry.link : entry.title, artists: entry.artists,
                  album: entry.album.isEmpty ? nil : AlbumRef(title: entry.album), duration: entry.duration,
                  extra: entry.linkedID.map { [Self.linkedKey: $0] } ?? [:])
    }

    public var isListed: Bool { providerID.hasPrefix(Self.textPrefix) }

    /// The song's id on its service, when the list's link names one.
    public var listedID: String? { isListed ? extra[Self.linkedKey] : nil }

    /// Only a name so far, from a list or an imported history: it has to be looked up before it can play or go into a
    /// playlist.
    public var isNameOnly: Bool { isListed || isImportedName }

    /// The song as Convert Playlist gets it: one of an imported history that has only a name is looked up like a list's,
    /// first on `service`; any other is on its service already and stays as it is.
    public func lookedUp(on service: ProviderID) -> Track {
        guard isImportedName else { return self }
        var entry = PlaylistFileEntry(self)
        entry.link = ""
        return Track(listed: entry, service: service)
    }

    /// The list only has a link for it: there is nothing to search with.
    public var isOnlyLink: Bool { isListed && title.hasPrefix("http") && artists.isEmpty }
}
