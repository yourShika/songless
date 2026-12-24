import Foundation

/// A Songless playlist as a file to give away (`.songless`): its name, words, cover and songs, and the transitions made
/// for them. Never audio, never an account: the songs still play through each listener's own services.
///
/// A received file is somebody else's: `read` takes only what a playlist needs, within limits, and leaves out what it
/// can't use instead of passing it on. What opening one changes is up to the app, which shows it first.
///
/// JSON, the same on Windows (windows/src/OpenMusic.Core/Library/SharedPlaylist.cs, Fixtures/songless-file.json):
/// `{"songless":"playlist","version":1,"id","created","title","about","cover","flow","tracks":[Track],
/// "transitions":{"<song id>><song id>":TransitionChoice}}`. docs/songless-file.md describes it.
public struct SharedPlaylist: Sendable, Equatable {
    public static let fileExtension = "songless"
    public static let marker = "playlist"
    public static let currentVersion = 1

    public static let maxBytes = 24 * 1024 * 1024
    public static let maxSongs = 10_000
    /// What the app keeps of transitions for two songs (`PlaybackSettings`, TransitionLedger on Windows), and so the most
    /// taken from a file.
    public static let maxTransitions = 5000
    static let maxCoverBytes = 3 * 1024 * 1024
    static let maxTextLength = 500
    static let maxAboutLength = 5000

    public enum ReadError: Error, Equatable {
        case tooLarge
        /// Not JSON, or JSON of something else.
        case notAPlaylist
        /// Made by a later Songless that writes it differently.
        case newerVersion
        case noSongs
    }

    /// The playlist's id where it was made: opening the file again (or on the device it came from) finds it.
    public var id: UUID
    public var title: String
    public var about: String?
    public var cover: Data?
    /// It plays with Flow.
    public var flow: Bool
    public var tracks: [Track]
    /// The transitions between its songs, by `PlaybackSettings.pairKey`.
    public var transitions: [String: TransitionChoice]
    /// Songs in the file that can't be used (a service this version doesn't know, no name, beyond the limit).
    public var skipped = 0
    /// Making one: the listener's own files that no service's song stands in for, and so aren't in it.
    public var notIncluded = 0
    /// Making one: a transition from or to one of the listener's own files was left out.
    public var transitionsLeftOut = false

    public init(id: UUID, title: String, about: String? = nil, cover: Data? = nil, flow: Bool = false, tracks: [Track],
                transitions: [String: TransitionChoice] = [:]) {
        self.id = id
        self.title = title
        self.about = about
        self.cover = cover
        self.flow = flow
        self.tracks = tracks
        self.transitions = transitions
    }

    // MARK: Making one

    /// `mix` with the transitions between its songs: what was made in the editor for two of them, and, for neighbours,
    /// what was picked for the first one whatever comes next. That one is written for the pair, so it changes nothing
    /// for the song in the receiver's other playlists.
    ///
    /// A file of the listener's own never goes out: `standIn` gives the service's song in its place (`OwnShare.standIn`), and one
    /// without is counted in `notIncluded`. Its transitions stay here in both cases: the places in them are the file's.
    public init(_ mix: Mix, flow: Bool, songs: [String: TransitionChoice], pairs: [String: TransitionChoice], standIn: (Track) -> Track? = { _ in nil }) {
        var places: [(track: Track, isStandIn: Bool)] = []
        var seen = Set<String>(), without = 0
        for track in mix.tracks {
            let isOwn = track.provider == .local
            guard let song = isOwn ? standIn(track) : track, song.provider != .local else {
                without += 1
                continue
            }
            // Two files can have the same song, or one that is in the playlist already.
            if let song = Self.clean(song), seen.insert(song.id).inserted { places.append((song, isOwn)) }
        }
        places = Array(places.prefix(Self.maxSongs))
        var between: [String: TransitionChoice] = [:]
        for (a, b) in zip(places, places.dropFirst()) where !a.isStandIn && !b.isStandIn {
            if let choice = songs[a.track.id] { between[Self.pairKey(a.track.id, b.track.id)] = choice.withoutPlaces() }
        }
        let here = Set(mix.tracks.map(\.id)), ids = Set(places.map(\.track.id)).intersection(here)
        for (key, choice) in pairs where Self.pair(key).map({ ids.contains($0.0) && ids.contains($0.1) }) == true { between[key] = choice }
        self.init(id: mix.id, title: mix.title, about: mix.about, cover: mix.cover, flow: flow, tracks: places.map(\.track), transitions: between)
        notIncluded = without
        let own = Set(mix.tracks.filter { $0.provider == .local }.map(\.id))
        transitionsLeftOut = !own.isEmpty && (zip(mix.tracks, mix.tracks.dropFirst()).contains { (own.contains($0.id) || own.contains($1.id)) && songs[$0.id] != nil }
            || pairs.keys.contains { key in Self.pair(key).map { here.contains($0.0) && here.contains($0.1) && (own.contains($0.0) || own.contains($0.1)) } == true })
    }

    static func pairKey(_ a: String, _ b: String) -> String { a + ">" + b }

    static func pair(_ key: String) -> (String, String)? {
        let parts = key.split(separator: ">", omittingEmptySubsequences: false)
        return parts.count == 2 && !parts[0].isEmpty && !parts[1].isEmpty ? (String(parts[0]), String(parts[1])) : nil
    }

    private struct Envelope: Encodable {
        var songless = SharedPlaylist.marker
        var version = SharedPlaylist.currentVersion
        var id: UUID
        var created: Date
        var title: String
        var about: String?
        var cover: Data?
        var flow: Bool
        var tracks: [Track]
        var transitions: [String: TransitionChoice]
    }

    public func encoded(created: Date = Date()) throws -> Data {
        let encoder = Mix.encoder
        encoder.outputFormatting = [.sortedKeys, .withoutEscapingSlashes]
        return try encoder.encode(Envelope(id: id, created: created, title: title, about: about, cover: cover, flow: flow, tracks: tracks,
                                           transitions: transitions))
    }

    // MARK: Reading one

    /// Anything that can't be read becomes nil, so one bad song doesn't cost the rest.
    private struct Lenient<Value: Decodable>: Decodable {
        var value: Value?
        init(from decoder: any Decoder) { value = try? Value(from: decoder) }
    }

    /// Read on its own, a length nobody can pick becomes an automatic one. In somebody else's file it isn't ours to guess.
    private struct ReceivedChoice: Decodable {
        var choice: TransitionChoice
        private enum CodingKeys: String, CodingKey { case beats }

        init(from decoder: any Decoder) throws {
            choice = try TransitionChoice(from: decoder)
            guard TransitionChoice.lengthOptions.contains(try decoder.container(keyedBy: CodingKeys.self).decode(Int.self, forKey: .beats)) else {
                throw DecodingError.dataCorrupted(.init(codingPath: decoder.codingPath, debugDescription: "not a length"))
            }
        }
    }

    private struct Received: Decodable {
        var songless: Lenient<String>?
        var version: Lenient<Int>?
        var id: Lenient<String>?
        var title: Lenient<String>?
        var about: Lenient<String>?
        var cover: Lenient<String>?
        var flow: Lenient<Bool>?
        var tracks: Lenient<[Lenient<Track>]>?
        var transitions: Lenient<[String: Lenient<ReceivedChoice>]>?
    }

    public static func read(_ data: Data) throws(ReadError) -> SharedPlaylist {
        guard data.count <= maxBytes else { throw .tooLarge }
        guard let file = try? JSONDecoder().decode(Received.self, from: data), file.songless?.value == marker else { throw .notAPlaylist }
        guard (file.version?.value ?? 1) <= currentVersion else { throw .newerVersion }
        let entries = file.tracks?.value ?? []
        let tracks = Mix.unique(entries.prefix(maxSongs).compactMap { $0.value.flatMap(clean) })
        guard !tracks.isEmpty else { throw .noSongs }
        let ids = Set(tracks.map(\.id))
        var transitions: [String: TransitionChoice] = [:]
        for (key, choice) in file.transitions?.value ?? [:] {
            guard let choice = choice.value.flatMap({ clean($0.choice) }), let (a, b) = pair(key), ids.contains(a), ids.contains(b) else { continue }
            transitions[key] = choice
        }
        if transitions.count > maxTransitions {
            transitions = Dictionary(uniqueKeysWithValues: inOrder(transitions, of: tracks).prefix(maxTransitions).map { ($0.key, $0.value) })
        }
        let title = clean(file.title?.value ?? "", max: maxTextLength)
        let about = clean(file.about?.value ?? "", max: maxAboutLength, lines: true)
        var cover = file.cover?.value.flatMap { $0.utf8.count <= maxCoverBytes * 4 / 3 + 4 ? Data(base64Encoded: $0) : nil }
        if let data = cover, !isPicture(data) { cover = nil }
        var playlist = SharedPlaylist(id: file.id?.value.flatMap { UUID(uuidString: $0) } ?? UUID(), title: title.isEmpty ? "Playlist" : title,
                                      about: about.isEmpty ? nil : about, cover: cover, flow: file.flow?.value ?? false, tracks: tracks,
                                      transitions: transitions)
        playlist.skipped = entries.count - tracks.count
        return playlist
    }

    /// The transitions as the playlist goes: first the ones between neighbours, then the others.
    private static func inOrder(_ transitions: [String: TransitionChoice], of tracks: [Track]) -> [(key: String, value: TransitionChoice)] {
        let places = Dictionary(tracks.enumerated().map { ($0.element.id, $0.offset) }, uniquingKeysWith: { first, _ in first })
        return transitions.compactMap { key, choice -> (far: Bool, a: Int, b: Int, key: String, value: TransitionChoice)? in
            guard let (from, to) = pair(key), let a = places[from], let b = places[to] else { return nil }
            return (b != a + 1, a, b, key, choice)
        }
        .sorted { x, y in x.far != y.far ? !x.far : x.a != y.a ? x.a < y.a : x.b < y.b }
        .map { ($0.key, $0.value) }
    }

    /// The file's transitions to take beside the listener's `own`. The listener's for the same two songs stay unless the
    /// playlist is `replaced` on purpose, and no other one goes to make room: with `limit` of them there, new ones stay out.
    public func transitions(beside own: [String: TransitionChoice], replacing replaced: Bool, limit: Int = SharedPlaylist.maxTransitions) -> [String: TransitionChoice] {
        var room = max(0, limit - own.count)
        var taken: [String: TransitionChoice] = [:]
        for (key, choice) in Self.inOrder(transitions, of: tracks) {
            if own[key] != nil {
                if replaced { taken[key] = choice }
            } else if room > 0 {
                taken[key] = choice
                room -= 1
            }
        }
        return taken
    }

    // MARK: Cleaning

    /// A song with only what shows and plays it, the same for a file that goes out (nothing of the account's: no
    /// playlist places, no likes) and one that comes in. Nil when it can't be played or named, or is somebody's own file.
    static func clean(_ track: Track) -> Track? {
        let title = clean(track.title, max: maxTextLength)
        guard !title.isEmpty, track.provider != .local, isID(track.providerID) else { return nil }
        var song = Track(providerID: track.providerID, provider: track.provider, title: title)
        song.artists = track.artists.prefix(30).compactMap { artist in
            let name = clean(artist.name, max: maxTextLength)
            return name.isEmpty ? nil : ArtistRef(id: artist.id.flatMap { isID($0) ? $0 : nil }, name: name)
        }
        if let album = track.album {
            let name = clean(album.title, max: maxTextLength)
            if !name.isEmpty { song.album = AlbumRef(id: album.id.flatMap { isID($0) ? $0 : nil }, title: name) }
        }
        song.duration = track.duration.flatMap { $0 > 0 && $0 <= 86_400 ? $0 : nil }
        let images = track.artwork?.images.filter { isCoverAddress($0.url) }.prefix(8) ?? []
        if !images.isEmpty { song.artwork = Artwork(images: Array(images)) }
        song.isExplicit = track.isExplicit
        song.isPlayable = track.isPlayable
        song.trackNumber = track.trackNumber.flatMap { (1...10_000).contains($0) ? $0 : nil }
        if let page = track.extra[WebLink.key], let url = URL(string: page), isServicePage(url) { song.extra[WebLink.key] = page }
        return song
    }

    /// The editor's range: a transition moved further than this came from somewhere else.
    static func clean(_ choice: TransitionChoice) -> TransitionChoice? {
        // (no abs: the smallest number has none, and the app would stop)
        guard choice.isAutomaticLength || choice.beats <= TransitionChoice.mostBeats, (-64...64).contains(choice.outShift), (-64...64).contains(choice.inShift) else { return nil }
        return choice
    }

    /// One line (or several) without control and direction characters, at most `max` characters.
    static func clean(_ text: String, max: Int, lines: Bool = false, tabs: Bool = false) -> String {
        // Nothing of a text that long shows anyway; the rest isn't looked at.
        let scalars = text.unicodeScalars.prefix(max * 8).compactMap { c -> Unicode.Scalar? in
            if c == "\n" || c == "\r" || c == "\t" { return lines && c == "\n" || tabs && c == "\t" ? c : " " }
            if c.properties.generalCategory == .control { return nil }
            return (0x202A...0x202E).contains(c.value) || (0x2066...0x2069).contains(c.value) ? nil : c
        }
        return String(String(String.UnicodeScalarView(scalars)).trimmingCharacters(in: .whitespacesAndNewlines).prefix(max))
    }

    /// The services' ids are letters, digits and a few marks; anything else would end up in a request's address.
    static func isID(_ id: String) -> Bool {
        (1...200).contains(id.utf8.count) && id.utf8.allSatisfy { c in
            (48...57).contains(c) || (65...90).contains(c) || (97...122).contains(c) || c == 45 || c == 95 || c == 58 || c == 46
        }
    }

    /// Covers only from where the services keep them: an address anywhere else would tell its owner who opened the file.
    static func isCoverAddress(_ url: URL) -> Bool {
        isAddress(url, on: ["ytimg.com", "googleusercontent.com", "ggpht.com", "scdn.co", "spotifycdn.com", "sndcdn.com"])
    }

    static func isServicePage(_ url: URL) -> Bool { isAddress(url, on: ["youtube.com", "spotify.com", "soundcloud.com"]) }

    private static func isAddress(_ url: URL, on hosts: [String]) -> Bool {
        guard url.scheme == "https", url.user == nil, url.port == nil, url.absoluteString.utf8.count <= 1000, let host = url.host?.lowercased() else { return false }
        return hosts.contains { host == $0 || host.hasSuffix("." + $0) }
    }

    /// JPEG or PNG by its first bytes.
    static func isPicture(_ data: Data) -> Bool {
        let start = [UInt8](data.prefix(4))
        return data.count <= maxCoverBytes && (start.starts(with: [0xFF, 0xD8, 0xFF]) || start == [0x89, 0x50, 0x4E, 0x47])
    }
}
