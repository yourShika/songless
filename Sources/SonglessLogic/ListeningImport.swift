import Foundation

/// Reads what Spotify and Google hand out when somebody asks for their data, and makes plays of it:
/// Spotify's account data (`StreamingHistory*.json`), Spotify's extended streaming history
/// (`Streaming_History_Audio_*.json`, `endsong_*.json`) and YouTube Music's history from Google Takeout
/// (`watch-history.json` or `.html`). What a file is shows in what it holds, not in its name.
///
/// `add` takes one file after the other, `history` makes the import of them. The same in C#
/// (windows/src/OpenMusic.Core/Library/ListeningImport.cs, Fixtures/listening-import.json).
public struct ListeningImport: Sendable {
    /// Plays shorter than this aren't counted, as Songless does it with its own.
    static let shortest = 30
    /// YouTube doesn't say how long something played: three minutes, as for a song of unknown length, or less when the
    /// next one started sooner.
    static let unknownLength = 180
    static let longest = 600
    /// Nobody heard more than this; past it a file isn't what it says it is.
    public static let maxPlays = 2_000_000

    /// Entries left out: under 30 seconds, not a song (podcasts, audiobooks, videos on YouTube), heard in one of
    /// Spotify's or Songless' own private sessions, and ones that can't be read.
    public private(set) var short = 0
    public private(set) var notSongs = 0
    public private(set) var hidden = 0
    public private(set) var unreadable = 0
    /// Files that held a listening history.
    public private(set) var files = 0
    /// There were more plays than `maxPlays`.
    public private(set) var isFull = false

    private struct Heard { var song: Int, start: Int64, seconds: Int }
    /// Something seen on YouTube: a song's, or nil for anything else (it still says when the song before it ended).
    private struct Watched { var at: Int64, song: Int? }

    private var songs: [ImportedSong] = []
    private var indexes: [ImportedSong: Int] = [:]
    private var heard: [Heard] = []
    private var watched: [Watched] = []

    /// Songless' own private times, start and end in Unix seconds: what started in one isn't counted.
    private let privateTimes: [(start: Double, end: Double)]

    public init(privateTimes: [(start: Double, end: Double)] = []) { self.privateTimes = privateTimes }

    private func isPrivate(_ start: Int64) -> Bool {
        privateTimes.contains { Double(start) >= $0.start && Double(start) <= $0.end }
    }

    private mutating func index(_ song: ImportedSong) -> Int {
        if let known = indexes[song] { return known }
        songs.append(song)
        indexes[song] = songs.count - 1
        return songs.count - 1
    }

    /// Reads a file's plays. Returns whether it is a listening history at all.
    /// - Parameter zone: for times whose zone the file names in a way Songless doesn't know (only in Takeout's HTML).
    public mutating func add(_ data: Data, zone: TimeZone = .current) -> Bool {
        let found = Self.isHTML(data) ? addHTML(data, zone: zone) : addJSON(data)
        if found { files += 1 }
        return found
    }

    private static func isHTML(_ data: Data) -> Bool {
        data.first { $0 > 0x20 && $0 != 0xEF && $0 != 0xBB && $0 != 0xBF } == UInt8(ascii: "<")
    }

    // MARK: JSON

    /// The values of one entry that matter, whichever of the files it is from.
    struct Entry {
        // Spotify, extended
        var ts: String?, ms: Double?, track: String?, artist: String?, album: String?, uri: String?, incognito = false
        // Spotify, account data
        var endTime: String?, msPlayed: Double?, artistName: String?, trackName: String?
        // Takeout
        var header: String?, title: String?, titleUrl: String?, channel: String?, time: String?
    }

    private mutating func addJSON(_ data: Data) -> Bool {
        var found = false
        let complete = JSONEntries.read(data) { entry in
            guard take(entry) else { return true }
            found = true
            if heard.count + watched.count >= Self.maxPlays { isFull = true }
            return !isFull
        }
        if found, !complete, !isFull { unreadable += 1 }
        return found
    }

    /// Whether the entry is one of a listening history (also one that is left out).
    private mutating func take(_ e: Entry) -> Bool {
        if let ts = e.ts, let ms = e.ms {
            guard let end = Self.seconds(ts) else { unreadable += 1; return true }
            guard let title = e.track, !title.isEmpty, let artist = e.artist, !artist.isEmpty else { notSongs += 1; return true }
            if e.incognito { hidden += 1; return true }
            add(title: title, artist: artist, album: e.album, id: Self.spotifyID(e.uri), end: end, played: ms)
            return true
        }
        if let ended = e.endTime, let ms = e.msPlayed {
            guard let end = Self.seconds(ended) else { unreadable += 1; return true }
            guard let title = e.trackName, !title.isEmpty, let artist = e.artistName, !artist.isEmpty else { notSongs += 1; return true }
            add(title: title, artist: artist, album: nil, id: nil, end: end, played: ms)
            return true
        }
        if let time = e.time, let title = e.title, e.header != nil || e.titleUrl != nil {
            guard let at = Self.seconds(time) else { unreadable += 1; return true }
            addWatched(title: Self.withoutWatched(title), url: e.titleUrl, channel: e.channel, header: e.header, at: at)
            return true
        }
        return false
    }

    private mutating func add(title: String, artist: String, album: String?, id: String?, end: Int64, played ms: Double) {
        // "Unknown Track" of "Unknown Artist" is what Spotify writes for a song it has no name for any more.
        if title == "Unknown Track", artist == "Unknown Artist" { unreadable += 1; return }
        guard ms >= Double(Self.shortest * 1000) else { short += 1; return }
        let seconds = Int(min(ms / 1000, 86_400))
        if isPrivate(end - Int64(seconds)) { hidden += 1; return }
        heard.append(Heard(song: index(ImportedSong(provider: .spotify, trackID: id, title: title, artist: artist, album: album)),
                           start: end - Int64(seconds), seconds: min(Self.longest, seconds)))
    }

    /// The id in `spotify:track:<id>`.
    static func spotifyID(_ uri: String?) -> String? {
        guard let uri, uri.hasPrefix("spotify:track:") else { return nil }
        let id = uri.dropFirst("spotify:track:".count)
        return id.count == 22 && id.utf8.allSatisfy(isAlphanumeric) ? String(id) : nil
    }

    private static func isAlphanumeric(_ c: UInt8) -> Bool { (48...57).contains(c) || (65...90).contains(c) || (97...122).contains(c) }

    // MARK: Takeout

    private static let channelEndings = [" - Topic", " - Thema", " - Temat"]

    private mutating func addWatched(title: String, url: String?, channel: String?, header: String?, at: Int64) {
        let ending = channel.flatMap { name in Self.channelEndings.first { name.hasSuffix($0) } }
        let isMusic = header == "YouTube Music" || url?.contains("://music.youtube.com/") == true || ending != nil
        guard isMusic, let id = Self.videoID(url), let channel, !channel.isEmpty, !title.isEmpty, !title.hasPrefix("http") else {
            notSongs += 1
            watched.append(Watched(at: at, song: nil))
            return
        }
        if isPrivate(at) {
            hidden += 1
            watched.append(Watched(at: at, song: nil))
            return
        }
        let artist = ending.map { String(channel.dropLast($0.count)) } ?? channel
        watched.append(Watched(at: at, song: index(ImportedSong(provider: .youtubeMusic, trackID: id, title: title, artist: artist, album: nil))))
    }

    static func videoID(_ url: String?) -> String? {
        guard let url, let start = url.range(of: "watch?v=") else { return nil }
        let id = url[start.upperBound...].prefix { $0 != "&" && $0 != "#" }
        return id.count == 11 && id.utf8.allSatisfy { isAlphanumeric($0) || $0 == UInt8(ascii: "-") || $0 == UInt8(ascii: "_") } ? String(id) : nil
    }

    /// The song's name in "Watched Song", "Song angesehen" and "Obejrzano: Song".
    static func withoutWatched(_ title: String) -> String {
        for ending in [" wurde angesehen", " angesehen"] where title.hasSuffix(ending) { return String(title.dropLast(ending.count)) }
        for start in ["Watched ", "Obejrzano: ", "Obejrzano "] where title.hasPrefix(start) { return String(title.dropFirst(start.count)) }
        return title
    }

    /// Takeout's HTML: one `outer-cell` per entry with the service's name, the link to the song, the channel and the time
    /// in words.
    private mutating func addHTML(_ data: Data, zone: TimeZone) -> Bool {
        let marker = Data("<div class=\"outer-cell".utf8)
        guard var start = data.range(of: marker)?.lowerBound else { return false }
        var found = false
        while start < data.endIndex, !isFull {
            let next = data.range(of: marker, in: (start + marker.count)..<data.endIndex)?.lowerBound ?? data.endIndex
            if next - start < 64 * 1024 { found = takeCell(String(decoding: data[start..<next], as: UTF8.self), zone: zone) || found }
            start = next
            if watched.count >= Self.maxPlays { isFull = true }
        }
        return found
    }

    private mutating func takeCell(_ cell: String, zone: TimeZone) -> Bool {
        guard let content = Self.part(of: cell, from: "mdl-typography--body-1\">", to: "</div>") else { return false }
        let header = Self.part(of: cell, from: "mdl-typography--title\">", to: "</p>").map { Self.plain($0) }
        // "Watched <a href="…">Song</a><br><a href="…">Artist - Topic</a><br>Jan 5, 2022, 10:11:12 PM CET<br>"
        let lines = content.components(separatedBy: "<br>")
        guard lines.count >= 2 else { return false }
        let times = lines.dropFirst().map { Self.plain($0) }.filter { !$0.isEmpty }
        guard let at = times.lazy.compactMap({ Self.seconds(words: $0, zone: zone) }).first else {
            guard header != nil else { return false }
            unreadable += 1
            return true
        }
        let url = Self.part(of: lines[0], from: "href=\"", to: "\"").map { Self.plain($0) }
        let link = Self.part(of: lines[0], from: "<a ", to: "</a>").flatMap { tag in
            tag.firstIndex(of: ">").map { String(tag[tag.index(after: $0)...]) }
        } ?? ""
        let title = link.isEmpty ? Self.withoutWatched(Self.plain(lines[0])) : Self.plain(link)
        let channel = lines[1].contains("<a ") ? Self.plain(lines[1]) : nil
        addWatched(title: title, url: url, channel: channel, header: header, at: at)
        return true
    }

    private static func part(of text: String, from start: String, to end: String) -> String? {
        guard let a = text.range(of: start), let b = text.range(of: end, range: a.upperBound..<text.endIndex) else { return nil }
        return String(text[a.upperBound..<b.lowerBound])
    }

    /// Without tags, with the characters that HTML writes as entities.
    static func plain(_ html: String) -> String {
        var text = "", inTag = false
        for c in html {
            if c == "<" { inTag = true } else if c == ">", inTag { inTag = false } else if !inTag { text.append(c) }
        }
        if text.contains("&") {
            for (entity, character) in [("&nbsp;", " "), ("&lt;", "<"), ("&gt;", ">"), ("&quot;", "\""), ("&#39;", "'"), ("&#x27;", "'"), ("&amp;", "&")] {
                text = text.replacingOccurrences(of: entity, with: character)
            }
        }
        return text.trimmingCharacters(in: .whitespacesAndNewlines)
    }

    // MARK: Times

    /// Unix seconds of "2021-03-04T05:06:07Z", "2021-03-04T05:06:07.123Z", "2021-03-04T05:06:07+01:00" and
    /// "2021-03-04 05:06" (UTC). Nil for anything else, and before 2005 or after 2099.
    static func seconds(_ text: String) -> Int64? {
        let c = Array(text.utf8)
        func number(_ at: Int, _ count: Int) -> Int? {
            guard at + count <= c.count else { return nil }
            var value = 0
            for i in at..<(at + count) {
                guard (48...57).contains(c[i]) else { return nil }
                value = value * 10 + Int(c[i] - 48)
            }
            return value
        }
        guard c.count >= 16, c[4] == 45, c[7] == 45, c[10] == 84 || c[10] == 32, c[13] == 58,
              let year = number(0, 4), let month = number(5, 2), let day = number(8, 2), let hour = number(11, 2), let minute = number(14, 2)
        else { return nil }
        var second = 0, i = 16
        if i < c.count, c[i] == 58 {
            guard let s = number(17, 2) else { return nil }
            second = s
            i = 19
            if i < c.count, c[i] == 46 {
                i += 1
                while i < c.count, (48...57).contains(c[i]) { i += 1 }
            }
        }
        var offset = 0
        if i < c.count, c[i] == 43 || c[i] == 45 {
            guard let h = number(i + 1, 2) else { return nil }
            offset = (h * 3600 + (number(i + 4, 2) ?? 0) * 60) * (c[i] == 43 ? 1 : -1)
        }
        return seconds(year: year, month: month, day: day, hour: hour, minute: minute, second: second).map { $0 - Int64(offset) }
    }

    /// Unix seconds of a UTC date, counted by hand: a calendar is far too slow for hundreds of thousands.
    static func seconds(year: Int, month: Int, day: Int, hour: Int, minute: Int, second: Int) -> Int64? {
        guard (2005...2099).contains(year), (1...12).contains(month), (1...31).contains(day), (0...23).contains(hour), (0...59).contains(minute),
              (0...60).contains(second) else { return nil }
        let y = month <= 2 ? year - 1 : year
        let era = y / 400, yoe = y - era * 400
        let doy = (153 * (month + (month > 2 ? -3 : 9)) + 2) / 5 + day - 1
        let doe = yoe * 365 + yoe / 4 - yoe / 100 + doy
        let days = era * 146_097 + doe - 719_468
        return Int64(days) * 86_400 + Int64(hour * 3600 + minute * 60 + second)
    }

    /// The first three letters of the months in English, German and Polish, without accents.
    private static let months: [String: Int] = [
        "jan": 1, "feb": 2, "mar": 3, "apr": 4, "may": 5, "jun": 6, "jul": 7, "aug": 8, "sep": 9, "oct": 10, "nov": 11, "dec": 12,
        "mär": 3, "mrz": 3, "mai": 5, "okt": 10, "dez": 12,
        "sty": 1, "lut": 2, "kwi": 4, "maj": 5, "cze": 6, "lip": 7, "sie": 8, "wrz": 9, "paź": 10, "lis": 11, "gru": 12,
    ]
    /// Minutes from UTC.
    private static let zones: [String: Int] = [
        "UTC": 0, "GMT": 0, "WEZ": 0, "WET": 0, "BST": 60, "WESZ": 60, "WEST": 60, "CET": 60, "MEZ": 60, "CEST": 120, "MESZ": 120,
        "EET": 120, "OEZ": 120, "EEST": 180, "OESZ": 180, "MSK": 180, "IST": 330, "JST": 540, "KST": 540,
        "EST": -300, "EDT": -240, "CST": -360, "CDT": -300, "MST": -420, "MDT": -360, "PST": -480, "PDT": -420,
    ]

    /// Unix seconds of a time in words, as Takeout's HTML has them: "Jan 5, 2022, 10:11:12 PM CET",
    /// "05.01.2022, 22:11:12 MEZ", "5. Jan. 2022, 22:11:12 MEZ", "5 sty 2022, 22:11:12 CET".
    static func seconds(words text: String, zone: TimeZone) -> Int64? {
        let space = Set<Character>([" ", "\u{A0}", "\u{202F}", ",", "\t", "\n"])
        var tokens = text.split { space.contains($0) }.map(String.init)
        guard let clockAt = tokens.firstIndex(where: { $0.contains(":") && $0.first?.isNumber == true }), clockAt >= 1 else { return nil }
        let clock = tokens[clockAt].split(separator: ":").map { Int($0) }
        guard clock.count >= 2, let minute = clock[1], var hour = clock[0] else { return nil }
        let second = clock.count > 2 ? clock[2] ?? 0 : 0
        var rest = Array(tokens[(clockAt + 1)...])
        if let half = rest.first?.uppercased(), half == "AM" || half == "PM" {
            guard (1...12).contains(hour) else { return nil }
            hour = hour % 12 + (half == "PM" ? 12 : 0)
            rest.removeFirst()
        }
        tokens = Array(tokens[..<clockAt])
        var year: Int?, month: Int?, day: Int?
        if tokens.count == 1 {
            let parts = tokens[0].split(separator: ".").map { Int($0) }
            if parts.count == 3 { (day, month, year) = (parts[0], parts[1], parts[2]) }
        } else {
            for token in tokens {
                let digits = token.hasSuffix(".") ? String(token.dropLast()) : token
                if let number = Int(digits) {
                    if number > 31 { year = number } else { day = number }
                } else if month == nil {
                    month = months[String(token.lowercased().prefix(3))]
                }
            }
        }
        guard let year, let month, let day,
              let utc = seconds(year: year, month: month, day: day, hour: hour, minute: minute, second: second) else { return nil }
        if let name = rest.first {
            if let offset = zones[name.uppercased()] { return utc - Int64(offset * 60) }
            if let offset = offset(name) { return utc - Int64(offset) }
        }
        // As the device's own clock had it then.
        return utc - Int64(zone.secondsFromGMT(for: Date(timeIntervalSince1970: Double(utc))))
    }

    /// Seconds in "GMT+2", "GMT+02:00", "UTC-3".
    private static func offset(_ name: String) -> Int? {
        guard name.hasPrefix("GMT") || name.hasPrefix("UTC"), let sign = name.dropFirst(3).first, sign == "+" || sign == "-" || sign == "\u{2212}" else { return nil }
        let parts = name.dropFirst(4).split(separator: ":").map { Int($0) }
        guard let hours = parts.first ?? nil, (0...14).contains(hours) else { return nil }
        let minutes = parts.count > 1 ? parts[1] ?? 0 : 0
        guard (0...99).contains(minutes) else { return nil }
        return (hours * 3600 + minutes * 60) * (sign == "+" ? 1 : -1)
    }

    // MARK: The import

    /// Everything read so far as one import, oldest first. The same song within 90 seconds is one play (two files with
    /// the same weeks in them). Nil when there is no play at all.
    public func history(id: UUID = UUID(), name: String, added: Date = Date()) -> ImportedHistory? {
        var all = heard
        all.append(contentsOf: watchedPlays())
        guard !all.isEmpty else { return nil }
        all.sort { $0.start != $1.start ? $0.start < $1.start : $0.song < $1.song }

        // One number per song, whether a file named its id or not: the one with an id stands for both.
        var groups: [String: Int] = [:]
        var group = [Int](repeating: 0, count: songs.count)
        var best: [Int] = []
        for (i, song) in songs.enumerated() {
            let key = song.key
            if let known = groups[key] {
                group[i] = known
                if songs[best[known]].trackID == nil, song.trackID != nil { best[known] = i }
            } else {
                groups[key] = best.count
                group[i] = best.count
                best.append(i)
            }
        }
        var last = [Int64](repeating: .min / 2, count: best.count)
        var order: [Int: Int] = [:]
        var used: [ImportedSong] = []
        var plays: [ImportedPlay] = []
        plays.reserveCapacity(all.count)
        for play in all {
            let g = group[play.song]
            if play.start - last[g] < Int64(PlayRecord.samePlayWindow) { continue }
            last[g] = play.start
            let source = songs[play.song].trackID == nil ? best[g] : play.song
            let song: Int
            if let known = order[source] {
                song = known
            } else {
                song = used.count
                order[source] = song
                used.append(songs[source])
            }
            plays.append(ImportedPlay(song: song, start: play.start, seconds: play.seconds))
        }
        return ImportedHistory(id: id, added: Int64(added.timeIntervalSince1970), name: name, songs: used, plays: plays)
    }

    /// Songs from YouTube with how long they played: up to whatever came next, at most three minutes.
    private func watchedPlays() -> [Heard] {
        let list = watched.sorted { $0.at != $1.at ? $0.at < $1.at : ($0.song ?? -1) < ($1.song ?? -1) }
        var plays: [Heard] = []
        for (i, entry) in list.enumerated() {
            guard let song = entry.song else { continue }
            // Takeout lists some entries twice.
            if i > 0, list[i - 1].at == entry.at, list[i - 1].song == entry.song { continue }
            var next = i + 1
            while next < list.count, list[next].at == entry.at { next += 1 }
            let gap = next < list.count ? list[next].at - entry.at : Int64(Self.unknownLength)
            guard gap >= Int64(Self.shortest) else { continue }
            plays.append(Heard(song: song, start: entry.at, seconds: min(Self.unknownLength, Int(gap))))
        }
        return plays
    }

    /// Songs on YouTube that were skipped within 30 seconds, for the preview.
    public var skippedSoon: Int {
        var songs = 0
        var seen: Set<[Int64]> = []
        for entry in watched { if let song = entry.song, seen.insert([entry.at, Int64(song)]).inserted { songs += 1 } }
        return songs - watchedPlays().count
    }
}
