import Foundation

/// A song in an imported listening history.
public struct ImportedSong: Hashable, Sendable {
    public var provider: ProviderID
    /// The id on its service; Spotify's account data only names title and artist.
    public var trackID: String?
    public var title: String
    public var artist: String
    public var album: String?

    public init(provider: ProviderID, trackID: String?, title: String, artist: String, album: String?) {
        self.provider = provider
        self.trackID = trackID
        self.title = Self.short(title)
        self.artist = Self.short(artist)
        self.album = album.flatMap { $0.isEmpty ? nil : Self.short($0) }
    }

    private static func short(_ text: String) -> String { text.utf8.count <= 500 ? text : String(text.prefix(200)) }

    /// The same for the same song by name.
    var key: String { Self.key(provider, title: title, artist: artist) }

    static func key(_ provider: ProviderID, title: String, artist: String) -> String {
        provider.rawValue + "|" + artist.lowercased() + "|" + title.lowercased()
    }

    static let idPrefix = "import:"

    /// The song as the statistics show it. One without an id can't be played, only looked up.
    public var track: Track {
        var track = Track(providerID: trackID ?? Self.idPrefix + String((artist + "|" + title).lowercased().prefix(200)), provider: provider,
                          title: title, artists: [ArtistRef(name: artist)], album: album.map { AlbumRef(title: $0) }, isPlayable: trackID != nil)
        if provider == .youtubeMusic, let id = trackID {
            track.artwork = Artwork(images: [("mqdefault", 320, 180), ("hqdefault", 480, 360)].compactMap { name, width, height in
                URL(string: "https://i.ytimg.com/vi/\(id)/\(name).jpg").map { ArtworkImage(url: $0, width: width, height: height) }
            })
        }
        return track
    }
}

extension Track {
    /// A song of an imported listening history that has only a name.
    public var isImportedName: Bool { providerID.hasPrefix(ImportedSong.idPrefix) }
}

public struct ImportedPlay: Hashable, Sendable {
    /// The song's place in `ImportedHistory.songs`.
    public var song: Int
    /// Unix seconds.
    public var start: Int64
    public var seconds: Int

    public init(song: Int, start: Int64, seconds: Int) {
        self.song = song
        self.start = start
        self.seconds = seconds
    }
}

/// Plays from another service's listening history, kept apart from the play log: they count in Stats and Recap on this
/// device, can be taken out again all at once, and never go to the hub on their own.
///
/// Written small (hundreds of thousands of plays): `{"id","added","name","songs":[["spotify","<id or empty>","<title>",
/// "<artist>","<album>"]],"plays":[song, start, seconds, song, start, seconds, …]}`, the same on Windows
/// (windows/src/OpenMusic.Core/Library/ImportedHistory.cs).
public struct ImportedHistory: Identifiable, Hashable, Sendable {
    public var id: UUID
    /// When it was imported, in Unix seconds.
    public var added: Int64
    /// The file it came from.
    public var name: String
    public var songs: [ImportedSong]
    /// Oldest first.
    public var plays: [ImportedPlay]

    public init(id: UUID, added: Int64, name: String, songs: [ImportedSong], plays: [ImportedPlay]) {
        self.id = id
        self.added = added
        self.name = name
        self.songs = songs
        self.plays = plays
    }

    public var first: Date? { plays.first.map { Date(timeIntervalSince1970: Double($0.start)) } }
    public var last: Date? { plays.last.map { Date(timeIntervalSince1970: Double($0.start)) } }
    public var minutes: Int { plays.reduce(0) { $0 + $1.seconds } / 60 }
    public var artists: Int { Set(songs.map { $0.artist.lowercased() }).count }
    /// The services it came from, in the app's order.
    public var services: [ProviderID] {
        let used = Set(songs.map(\.provider))
        return ProviderID.everySource.filter(used.contains)
    }

    // MARK: Together with the play log

    public struct Joined: Sendable {
        /// The play log and what the imports add to it, oldest first.
        public var plays: [PlayRecord]
        /// How many plays each import adds: the others are there already.
        public var added: [UUID: Int]
    }

    /// The plays of `log` (oldest first) and of `imports` as one log: a play that is in both (the same song, its time
    /// within 90 seconds of when the imported one played) counts once, as the log has it. Plays taken out of the
    /// statistics stay out, and so do imports from before everything was cleared.
    public static func joined(_ log: [PlayRecord], _ imports: [ImportedHistory], removals: PlayRemovals = PlayRemovals()) -> Joined {
        let window = Int64(PlayRecord.samePlayWindow)
        var added: [UUID: Int] = [:]
        // Songs by id and by name get one number, so a song is the same with either.
        var numbers: [String: Int] = [:]
        var tracks: [Track?] = []
        var own: [[Int64]] = []
        func number(id: String?, key: String) -> Int {
            if let known = id.flatMap({ numbers[$0] }) ?? numbers[key] {
                if let id, numbers[id] == nil { numbers[id] = known }
                if numbers[key] == nil { numbers[key] = known }
                return known
            }
            let new = tracks.count
            if let id { numbers[id] = new }
            numbers[key] = new
            tracks.append(nil)
            own.append([])
            return new
        }
        var byID: [String: Int] = [:]
        for play in log {
            let id = play.track.id
            let n: Int
            if let known = byID[id] {
                n = known
            } else {
                n = number(id: id, key: ImportedSong.key(play.track.provider, title: play.track.title, artist: play.track.artists.first?.name ?? ""))
                byID[id] = n
                if tracks[n] == nil { tracks[n] = play.track }
            }
            own[n].append(play.second)
        }
        let gone = Dictionary(grouping: removals.removed, by: \.song)
        var taken = [[Int64]](repeating: [], count: tracks.count)
        var fresh: [PlayRecord] = []
        for history in imports.sorted(by: { $0.added != $1.added ? $0.added < $1.added : $0.id.uuidString < $1.id.uuidString }) {
            added[history.id] = 0
            if let cleared = removals.cleared, history.added <= cleared { continue }
            let songs = history.songs.map { song in
                let n = number(id: song.trackID.map { song.provider.rawValue + ":" + $0 }, key: song.key)
                // The log's song has the cover and the length; else one that can be played.
                if tracks[n] == nil || (tracks[n]?.isImportedName == true && song.trackID != nil) { tracks[n] = song.track }
                return n
            }
            while taken.count < tracks.count { taken.append([]) }
            let removed = songs.map { tracks[$0].flatMap { gone[$0.id] } ?? [] }
            var here: [Int: [Int64]] = [:]
            var count = 0
            for play in history.plays where songs.indices.contains(play.song) {
                let n = songs[play.song]
                if hasTime(own[n], from: play.start - window, to: play.start + Int64(play.seconds) + window) { continue }
                if hasTime(taken[n], from: play.start - window + 1, to: play.start + window - 1) { continue }
                if removed[play.song].contains(where: { abs($0.at - play.start) < window }) { continue }
                guard let track = tracks[n] else { continue }
                fresh.append(PlayRecord(track: track, at: Date(timeIntervalSince1970: Double(play.start)), seconds: Double(play.seconds)))
                here[n, default: []].append(play.start)
                count += 1
            }
            for (n, times) in here { taken[n] = taken[n].isEmpty ? times : (taken[n] + times).sorted() }
            added[history.id] = count
        }
        guard !fresh.isEmpty else { return Joined(plays: log, added: added) }
        // An earlier import's song without an id may have been named by a later one.
        for i in fresh.indices where fresh[i].track.isImportedName {
            let song = fresh[i].track
            if let n = numbers[ImportedSong.key(song.provider, title: song.title, artist: song.artists.first?.name ?? "")], let better = tracks[n] { fresh[i].track = better }
        }
        fresh.sort { $0.at < $1.at }
        return Joined(plays: merged(log, fresh), added: added)
    }

    /// Whether one of `times` (ascending) is in the stretch.
    private static func hasTime(_ times: [Int64], from: Int64, to: Int64) -> Bool {
        var low = 0, high = times.count
        while low < high {
            let middle = (low + high) / 2
            if times[middle] < from { low = middle + 1 } else { high = middle }
        }
        return low < times.count && times[low] <= to
    }

    private static func merged(_ a: [PlayRecord], _ b: [PlayRecord]) -> [PlayRecord] {
        var all: [PlayRecord] = []
        all.reserveCapacity(a.count + b.count)
        var i = 0, j = 0
        while i < a.count || j < b.count {
            if j == b.count || (i < a.count && a[i].at <= b[j].at) {
                all.append(a[i])
                i += 1
            } else {
                all.append(b[j])
                j += 1
            }
        }
        return all
    }
}

extension ImportedHistory: Codable {
    private enum CodingKeys: String, CodingKey { case id, added, name, songs, plays }

    /// The times a date can have on both apps. A file with others is damaged, and counting with them could overflow.
    private static let times: ClosedRange<Int64> = -61_999_999_999...249_999_999_999

    private static func added(_ seconds: Int64) -> Int64 { min(max(seconds, times.lowerBound), times.upperBound) }

    public init(from decoder: any Decoder) throws {
        let values = try decoder.container(keyedBy: CodingKeys.self)
        let songs = try values.decode([[String]].self, forKey: .songs).map { parts in
            guard parts.count >= 4, let provider = ProviderID(rawValue: parts[0]) else {
                throw DecodingError.dataCorruptedError(forKey: .songs, in: values, debugDescription: "not a song")
            }
            return ImportedSong(provider: provider, trackID: parts[1].isEmpty ? nil : parts[1], title: parts[2], artist: parts[3],
                                album: parts.count > 4 ? parts[4] : nil)
        }
        let numbers = try values.decode([Int64].self, forKey: .plays)
        var plays: [ImportedPlay] = []
        plays.reserveCapacity(numbers.count / 3)
        for i in stride(from: 0, to: numbers.count - 2, by: 3) where numbers[i] >= 0 && numbers[i] < songs.count
            && Self.times.contains(numbers[i + 1]) && (0...600).contains(numbers[i + 2]) {
            plays.append(ImportedPlay(song: Int(numbers[i]), start: numbers[i + 1], seconds: Int(numbers[i + 2])))
        }
        self.init(id: try values.decode(UUID.self, forKey: .id), added: Self.added(try values.decode(Int64.self, forKey: .added)),
                  name: (try? values.decode(String.self, forKey: .name)) ?? "", songs: songs, plays: plays.sorted { $0.start < $1.start })
    }

    public func encode(to encoder: any Encoder) throws {
        var values = encoder.container(keyedBy: CodingKeys.self)
        try values.encode(id, forKey: .id)
        try values.encode(added, forKey: .added)
        try values.encode(name, forKey: .name)
        try values.encode(songs.map { [$0.provider.rawValue, $0.trackID ?? "", $0.title, $0.artist, $0.album ?? ""] }, forKey: .songs)
        var numbers: [Int64] = []
        numbers.reserveCapacity(plays.count * 3)
        for play in plays { numbers += [Int64(play.song), play.start, Int64(play.seconds)] }
        try values.encode(numbers, forKey: .plays)
    }
}

/// What `play-imports.json` holds, and a backup's `playImports`: the list of imports. One that can't be read is left out.
public struct ImportedHistories: Codable, Sendable {
    public var imports: [ImportedHistory]
    /// Imports in the file that couldn't be read.
    public private(set) var skipped = 0

    public init(_ imports: [ImportedHistory]) { self.imports = imports }

    private enum CodingKeys: String, CodingKey { case imports }

    private struct Lenient: Decodable {
        var history: ImportedHistory?
        init(from decoder: any Decoder) throws { history = try? ImportedHistory(from: decoder) }
    }

    public init(from decoder: any Decoder) throws {
        let all = try decoder.container(keyedBy: CodingKeys.self).decode([Lenient].self, forKey: .imports)
        imports = all.compactMap(\.history)
        skipped = all.count - imports.count
    }

    public static func decode(_ data: Data) throws -> ImportedHistories { try JSONDecoder().decode(ImportedHistories.self, from: data) }

    public func encoded() throws -> Data {
        let encoder = JSONEncoder()
        encoder.outputFormatting = [.sortedKeys, .withoutEscapingSlashes]
        return try encoder.encode(self)
    }

    /// The imports of `other` that aren't here yet (a restored backup): the same one isn't taken twice. Returns how many joined.
    public mutating func join(_ other: [ImportedHistory]) -> Int {
        let known = Set(imports.map(\.id))
        let new = other.filter { !known.contains($0.id) }
        imports += new
        return new.count
    }
}
