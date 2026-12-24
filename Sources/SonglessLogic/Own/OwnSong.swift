import Foundation

// What this device knows about a song from the listener's files (docs/own-files.md, "own-files.json").
// Port: windows/src/OpenMusic.Core/Library/Own/OwnSong.cs; both run Fixtures/own-files.json.

/// Where songs come from: a folder, a single file, the iPhone's own copies. Never leaves the device.
public struct OwnRoot: Hashable, Sendable, Codable, Identifiable {
    /// One this version doesn't know stays as it is.
    public struct Kind: RawRepresentable, Hashable, Sendable, Codable {
        public var rawValue: String
        public init(rawValue: String) { self.rawValue = rawValue }

        public static let folder = Kind(rawValue: "folder")
        public static let file = Kind(rawValue: "file")
        /// Android's music list.
        public static let library = Kind(rawValue: "library")
        /// The files copied into Songless.
        public static let copies = Kind(rawValue: "copies")
        /// Songless' folder in Files.
        public static let documents = Kind(rawValue: "documents")
    }

    public var id: String
    public var kind: Kind
    public var name: String
    /// The path, or the folder's address on Android.
    public var key: String?

    public init(id: String, kind: Kind, name: String, key: String? = nil) {
        self.id = id
        self.kind = kind
        self.name = name
        self.key = key
    }

    public init(from decoder: any Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        id = try c.decode(String.self, forKey: .id)
        guard !id.isEmpty else { throw DecodingError.dataCorruptedError(forKey: .id, in: c, debugDescription: "no id") }
        kind = c.maybe(.kind) ?? .folder
        name = c.maybe(.name) ?? ""
        key = c.maybe(.key)
    }
}

/// A file: where it is and what tells that it changed. Never leaves the device.
public struct OwnPlace: Hashable, Sendable, Codable {
    /// `OwnRoot.id`.
    public var root: String
    /// From the root on, with "/"; empty when the root is the file; on Android its `content://` address.
    public var path: String
    public var size: Int64
    /// Unix seconds.
    public var changed: Int64

    /// The file, whatever is in it.
    struct Key: Hashable { var root: String, path: String }
    var key: Key { Key(root: root, path: path) }

    public init(root: String, path: String, size: Int64, changed: Int64) {
        self.root = root
        self.path = path
        self.size = size
        self.changed = changed
    }

    public init(from decoder: any Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        root = try c.decode(String.self, forKey: .root)
        path = try c.decode(String.self, forKey: .path)
        size = c.maybe(.size) ?? 0
        changed = c.maybe(.changed) ?? 0
    }

    /// Nil when the path doesn't tell (then the root's name does).
    var fileName: String? {
        guard !path.isEmpty else { return nil }
        let isAddress = path.lowercased().hasPrefix("content:")
        let text = isAddress ? path.removingPercentEncoding ?? path : path
        let name = text.split(separator: "/", omittingEmptySubsequences: false).last.map(String.init) ?? text
        // Android's list numbers its files; a number isn't a name.
        return isAddress && !name.contains(".") ? nil : name
    }
}

/// A file that was refused, so that it isn't read again at every check.
public struct OwnRefused: Hashable, Sendable, Codable {
    public enum Reason: String, Sendable, Codable {
        case protected, damaged, unsupported, noAccess
        /// Only a placeholder is here: opening it would download it.
        case cloud
    }

    public var place: OwnPlace
    public var why: Reason

    public init(_ place: OwnPlace, why: Reason) {
        self.place = place
        self.why = why
    }

    private enum CodingKeys: String, CodingKey { case why }

    /// A reason from a later version is one that can be tried again.
    public init(from decoder: any Decoder) throws {
        place = try OwnPlace(from: decoder)
        why = try decoder.container(keyedBy: CodingKeys.self).maybe(.why) ?? .unsupported
    }

    public func encode(to encoder: any Encoder) throws {
        try place.encode(to: encoder)
        var c = encoder.container(keyedBy: CodingKeys.self)
        try c.encode(why, forKey: .why)
    }
}

/// Which song of a service a file is.
public struct OwnMatch: Hashable, Sendable {
    /// Nil: none, on purpose.
    public var song: Track?
    /// The listener chose it. Else Songless found it.
    public var byHand: Bool
    /// Unix seconds.
    public var at: Int64

    public init(song: Track?, byHand: Bool, at: Int64) {
        self.song = song
        self.byHand = byHand
        self.at = at
    }
}

extension OwnMatch: Codable {
    private enum CodingKeys: String, CodingKey { case at, by, none, song, track }

    public init(from decoder: any Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        byHand = c.maybe(.by) == "hand"
        at = c.maybe(.at) ?? 0
        song = nil
        if c.maybe(.none) == true { return }
        song = try c.decode(ServiceSong.self, forKey: .track).track
        guard song != nil else { throw DecodingError.dataCorruptedError(forKey: .track, in: c, debugDescription: "no service's song") }
    }

    public func encode(to encoder: any Encoder) throws {
        var c = encoder.container(keyedBy: CodingKeys.self)
        try c.encode(at, forKey: .at)
        try c.encode(byHand ? "hand" : "auto", forKey: .by)
        if let song {
            try c.encode(song.id, forKey: .song)
            try c.encode(ServiceSong(song), forKey: .track)
        } else {
            try c.encode(true, forKey: .none)
        }
    }
}

/// A service's song in the hub's form (hub/PROTOCOL.md 6), as a match is kept and shared.
public struct ServiceSong: Codable, Hashable, Sendable {
    struct Artist: Codable, Hashable {
        var id: String?
        var name: String
    }

    struct Album: Codable, Hashable {
        var id: String?
        var title: String
    }

    var id: String
    var provider: String
    var title: String
    var artists: [Artist]
    var album: Album?
    var artworkUrl: String?
    var durationMs: Int64?
    var extra: [String: String]?

    public init(_ track: Track) {
        id = track.providerID
        provider = track.provider.rawValue
        title = track.title
        artists = track.artists.map { Artist(id: $0.id, name: $0.name) }
        album = track.album.map { Album(id: $0.id, title: $0.title) }
        artworkUrl = track.artwork?.webURL(minPixels: 600)?.absoluteString
        durationMs = track.duration.flatMap { $0.isFinite && abs($0) < 1e9 ? Int64(($0 * 1000).rounded()) : nil }
        // Long ones are stream data.
        let short = track.extra.filter { $0.value.count <= 256 }
        extra = short.isEmpty ? nil : short
    }

    public init(from decoder: any Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        id = try c.decode(String.self, forKey: .id)
        provider = try c.decode(String.self, forKey: .provider)
        title = c.maybe(.title) ?? ""
        artists = c.maybe(.artists) ?? []
        album = c.maybe(.album)
        artworkUrl = c.maybe(.artworkUrl)
        durationMs = c.maybe(.durationMs)
        extra = c.maybe(.extra)
    }

    /// Nil for a service this version doesn't know, and for `local`: a file is never the match of another.
    public var track: Track? {
        guard let service = ProviderID(service: provider), !id.isEmpty else { return nil }
        return Track(providerID: id, provider: service, title: title, artists: artists.map { ArtistRef(id: $0.id, name: $0.name) },
                     album: album.map { AlbumRef(id: $0.id, title: $0.title) }, duration: durationMs.map { Double($0) / 1000 },
                     artwork: Artwork(url: artworkUrl.flatMap(URL.init(string:))), extra: extra ?? [:])
    }
}

/// A suggestion under To Check, kept so that nobody is asked again for it.
public struct OwnSuggestion: Hashable, Sendable, Codable, Identifiable {
    /// `<service>:<id>`.
    public var song: String
    public var title: String
    public var artists: [String]
    public var seconds: Double?
    public var art: String?

    public var id: String { song }

    public init(_ track: Track) {
        song = track.id
        title = track.title
        artists = track.artists.map(\.name)
        seconds = track.duration.flatMap { $0.isFinite ? $0 : nil }
        art = track.artwork?.webURL(minPixels: 600)?.absoluteString
    }

    public init(from decoder: any Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        song = try c.decode(String.self, forKey: .song)
        title = try c.decode(String.self, forKey: .title)
        artists = c.maybe(.artists) ?? []
        seconds = c.maybe(.seconds)
        art = c.maybe(.art)
    }

    /// The service's song again, to choose it; nil for a service this version doesn't know.
    public var track: Track? {
        OwnShare.serviceSong(song).map { service, id in
            Track(providerID: id, provider: service, title: title, artists: artists.map { ArtistRef(name: $0) }, duration: seconds,
                  artwork: Artwork(url: art.flatMap(URL.init(string:)).flatMap { OwnCover.isWeb($0) ? $0 : nil }))
        }
    }
}

/// What this device knows about a song from the listener's files. Never on the hub, never in a backup; the song itself is
/// `track`.
public struct OwnSong: Hashable, Sendable, Identifiable {
    public enum State: String, Sendable, Codable { case ok, missing, damaged, protected, unsupported }

    /// Title and artists the listener took from the match; they go before the file's.
    public struct Names: Hashable, Sendable, Codable {
        public var title: String
        public var artists: [String]

        public init(title: String, artists: [String]) {
            self.title = title
            self.artists = artists
        }

        public init(from decoder: any Decoder) throws {
            let c = try decoder.container(keyedBy: CodingKeys.self)
            title = try c.decode(String.self, forKey: .title)
            artists = c.maybe(.artists) ?? []
        }
    }

    public static let idPrefix = "local:"
    /// `text`: the words are in the file, or in one beside it. Anything else says who had them.
    public static let embedded = "embedded", beside = "file"

    /// `local:<40 hex digits>`, from the sound the file had when it came in.
    public let id: String
    /// What the sound is now. Another one than in `id` only after the tags of an Ogg, WMA or WebM were edited.
    public var print: String
    public var title: String
    public var artists: [String] = []
    public var album: String?
    public var albumArtist: String?
    public var number: Int?
    public var disc: Int?
    public var year: Int?
    public var isrc: String?
    public var seconds = 0.0
    /// As `OwnFacts.format`.
    public var format = ""
    public var kbps: Int?
    public var sampleRate: Int?
    public var channels: Int?
    /// LUFS, measured at the first play.
    public var loudness: Double?
    /// The picture's file in `own-covers`.
    public var cover: String?
    /// Where the lyrics are: `embedded`, `beside`, or who had them.
    public var text: String?
    /// Unix seconds.
    public var added: Int64 = 0
    public var state = State.ok
    /// Title or artist come from the file's name.
    public var isGuessed = false
    public var names: Names?
    public var link: OwnMatch?
    /// When it was last looked for without a sure answer (Unix seconds).
    public var looked: Int64?
    public var maybe: [OwnSuggestion] = []
    /// When LRCLIB last had no lyrics (Unix seconds).
    public var textLooked: Int64?
    public var places: [OwnPlace] = []

    public init(id: String, print: String, title: String = "") {
        self.id = id
        self.print = print
        self.title = title
    }

    /// `Track.providerID`: the id without `local:`.
    public var key: String { String(id.dropFirst(Self.idPrefix.count)) }

    /// It can be played from here. (A folder that can't be reached now isn't known here: the app adds that.)
    public var isHere: Bool { state == .ok && !places.isEmpty }

    /// Lossless formats go before all others.
    public var isLossless: Bool { ["flac", "alac", "wav", "aiff"].contains(format) }

    /// What the song is called, wherever it is shown.
    public var shownTitle: String { names?.title ?? title }
    public var shownArtists: [String] { names?.artists ?? artists }

    /// The song as playlists, the queue and the hub hold it: nothing in it tells where the file is.
    public var track: Track {
        Track(providerID: key, provider: .local, title: shownTitle, artists: shownArtists.map { ArtistRef(name: $0) },
              album: album.map { AlbumRef(title: $0) }, duration: seconds > 0 ? seconds : nil,
              artwork: OwnCover.artwork(key, web: link?.song?.artwork?.images ?? []), trackNumber: number,
              extra: link?.song.map { [OwnShare.linkKey: $0.id] } ?? [:])
    }

    /// Takes what the file says now. The names a listener took, the match and everything looked up stay.
    public mutating func take(_ facts: OwnFacts, _ guess: OwnNames.Guess) {
        let tags = facts.tags
        let guessedArtist = tags.artists == nil ? guess.artist : nil
        title = tags.title ?? guess.title
        artists = tags.artists ?? guessedArtist.map { [$0] } ?? []
        album = tags.album
        albumArtist = tags.albumArtist
        number = tags.track ?? guess.track
        disc = tags.disc ?? guess.disc
        year = tags.year
        isrc = tags.isrc
        isGuessed = tags.title == nil || guessedArtist != nil
        seconds = facts.seconds
        format = facts.format
        kbps = facts.kbps.flatMap { $0 > 0 ? $0 : nil }
        sampleRate = facts.sampleRate
        channels = facts.channels
        if tags.text != nil || tags.timedText != nil {
            // A file beside the song goes before what is in it.
            if text != Self.beside { text = Self.embedded }
        } else if text == Self.embedded {
            text = nil
        }
    }
}

// MARK: - own-files.json

extension OwnSong: Encodable {
    private enum CodingKeys: String, CodingKey {
        case added, album, albumArtist, artists, channels, cover, disc, format, guessed, id, isrc, kbps, link, looked, loudness, maybe, names, places
        case print, sampleRate, seconds, state, text, textLooked, title, track, year
    }

    /// An entry of the file: what can be read of it, and how many of its places can't.
    struct Entry: Decodable {
        var song: OwnSong
        var skipped: Int

        init(from decoder: any Decoder) throws {
            let c = try decoder.container(keyedBy: CodingKeys.self)
            let id = try c.decode(String.self, forKey: .id)
            guard id.hasPrefix(idPrefix), id != idPrefix else {
                throw DecodingError.dataCorruptedError(forKey: .id, in: c, debugDescription: "no own song")
            }
            song = OwnSong(id: id, print: c.maybe(.print) ?? String(id.dropFirst(idPrefix.count)), title: try c.decode(String.self, forKey: .title))
            song.artists = try c.decode([String].self, forKey: .artists)
            let places: [LenientEntry<OwnPlace>] = c.maybe(.places) ?? []
            song.places = places.compactMap(\.value)
            skipped = places.count - song.places.count
            song.album = c.maybe(.album)
            song.albumArtist = c.maybe(.albumArtist)
            song.number = c.maybe(.track)
            song.disc = c.maybe(.disc)
            song.year = c.maybe(.year)
            song.isrc = c.maybe(.isrc)
            song.seconds = c.maybe(.seconds) ?? 0
            song.format = c.maybe(.format) ?? ""
            song.kbps = c.maybe(.kbps)
            song.sampleRate = c.maybe(.sampleRate)
            song.channels = c.maybe(.channels)
            song.loudness = c.maybe(.loudness)
            song.cover = c.maybe(.cover)
            song.text = c.maybe(.text)
            song.added = c.maybe(.added) ?? 0
            song.state = c.maybe(.state) ?? .ok
            song.isGuessed = c.maybe(.guessed) ?? false
            song.names = c.maybe(.names)
            song.link = c.maybe(.link)
            song.looked = c.maybe(.looked)
            song.maybe = (c.maybe(.maybe) ?? [LenientEntry<OwnSuggestion>]()).compactMap(\.value)
            song.textLooked = c.maybe(.textLooked)
        }
    }

    public func encode(to encoder: any Encoder) throws {
        var c = encoder.container(keyedBy: CodingKeys.self)
        try c.encode(added, forKey: .added)
        try c.encodeIfPresent(album, forKey: .album)
        try c.encodeIfPresent(albumArtist, forKey: .albumArtist)
        try c.encode(artists, forKey: .artists)
        try c.encodeIfPresent(channels, forKey: .channels)
        try c.encodeIfPresent(cover, forKey: .cover)
        try c.encodeIfPresent(disc, forKey: .disc)
        try c.encode(format, forKey: .format)
        if isGuessed { try c.encode(true, forKey: .guessed) }
        try c.encode(id, forKey: .id)
        try c.encodeIfPresent(isrc, forKey: .isrc)
        try c.encodeIfPresent(kbps, forKey: .kbps)
        try c.encodeIfPresent(link, forKey: .link)
        try c.encodeIfPresent(looked, forKey: .looked)
        // A number JSON has no way to write would cost the whole file.
        if let loudness, loudness.isFinite { try c.encode(loudness, forKey: .loudness) }
        if !maybe.isEmpty { try c.encode(maybe, forKey: .maybe) }
        try c.encodeIfPresent(names, forKey: .names)
        try c.encode(places, forKey: .places)
        try c.encode(print, forKey: .print)
        try c.encodeIfPresent(sampleRate, forKey: .sampleRate)
        try c.encode(seconds.isFinite ? seconds : 0, forKey: .seconds)
        try c.encode(state, forKey: .state)
        try c.encodeIfPresent(text, forKey: .text)
        try c.encodeIfPresent(textLooked, forKey: .textLooked)
        try c.encode(title, forKey: .title)
        try c.encodeIfPresent(number, forKey: .track)
        try c.encodeIfPresent(year, forKey: .year)
    }
}

extension KeyedDecodingContainer {
    /// Nil also when the value is of another kind: it costs only itself.
    func maybe<Value: Decodable>(_ key: Key) -> Value? { (try? decodeIfPresent(Value.self, forKey: key)) ?? nil }
}
