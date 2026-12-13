import Foundation

// The parts of api-v2's JSON that OpenMusic reads. Decoded with `.convertFromSnakeCase`; everything but ids is
// optional, because the same object comes in full and stub forms (a playlist's later tracks are `{id, kind, policy}`).

/// Track and user ids are numbers, system playlists' ids are URN strings: both decode to a string.
struct SCID: Decodable, Hashable, Sendable {
    let value: String

    init(_ value: String) { self.value = value }

    init(from decoder: any Decoder) throws {
        let c = try decoder.singleValueContainer()
        if let n = try? c.decode(Int.self) { value = String(n) } else { value = try c.decode(String.self) }
    }
}

/// An array that drops the elements it can't decode instead of failing as a whole, so one odd item (a new kind in a
/// mixed list) doesn't cost the page.
struct Lossy<Element: Decodable>: Decodable {
    var items: [Element]

    init(from decoder: any Decoder) throws {
        var c = try decoder.unkeyedContainer()
        var out: [Element] = []
        while !c.isAtEnd {
            if let item = try? c.decode(Element.self) { out.append(item) } else { _ = try? c.decode(Skip.self) }
        }
        items = out
    }

    /// Reads nothing, so it decodes from any value (null included) and moves the container past it.
    private struct Skip: Decodable {
        init(from decoder: any Decoder) {}
    }
}

struct SCUser: Decodable, Sendable {
    let id: SCID
    let kind: String?
    let username: String?
    let fullName: String?
    let avatarUrl: String?
    let followersCount: Int?
    let trackCount: Int?
    let description: String?
    let permalink: String?
    let permalinkUrl: String?
    /// SoundCloud's blue check: the artist's own account, not a fan upload channel.
    let verified: Bool?
}

struct SCPublisher: Decodable, Sendable {
    let artist: String?
    let albumTitle: String?
    let explicit: Bool?
}

struct SCTranscoding: Decodable, Sendable {
    struct Format: Decodable, Sendable {
        let `protocol`: String
        let mimeType: String
    }

    let url: String
    let preset: String?
    let snipped: Bool?
    let format: Format
}

struct SCMedia: Decodable, Sendable {
    let transcodings: [SCTranscoding]?
}

struct SCTrack: Decodable, Sendable {
    let id: SCID
    let kind: String?
    /// Nil on a stub.
    let title: String?
    /// Milliseconds of what plays: 30 000 for a Go+ preview.
    let duration: Int?
    /// Milliseconds of the whole song.
    let fullDuration: Int?
    let artworkUrl: String?
    /// The song's loudness over time, as a small file (`LoopCheck`).
    let waveformUrl: String?
    /// "ALLOW", "MONETIZE", "SNIP" (a 30-second preview without Go+), "BLOCK".
    let policy: String?
    /// "AD_SUPPORTED" (label content, often only encrypted streams), "BLACKBOX", "NOT_APPLICABLE", …; for the log.
    let monetizationModel: String?
    let streamable: Bool?
    let user: SCUser?
    let publisherMetadata: SCPublisher?
    let media: SCMedia?
    let trackAuthorization: String?
    let genre: String?
    /// The song's page, soundcloud.com/<user>/<song>.
    let permalinkUrl: String?
    /// "2026-03-14T10:00:00Z"; the second is the upload's when the first isn't given.
    let releaseDate: String?
    let displayDate: String?
    /// What the uploader wrote, where long sets list their songs (`Tracklist`).
    let description: String?

    var isStub: Bool { title == nil }
}

struct SCPlaylist: Decodable, Sendable {
    let id: SCID
    /// "playlist" or "system-playlist" (SoundCloud's own mixes and charts, id is a URN).
    let kind: String?
    let title: String?
    let shortTitle: String?
    let artworkUrl: String?
    let calculatedArtworkUrl: String?
    let user: SCUser?
    let trackCount: Int?
    let tracks: Lossy<SCTrack>?
    let isAlbum: Bool?
    /// "album", "ep", "single", "compilation" or "" for a plain playlist.
    let setType: String?
    let description: String?
    let shortDescription: String?
    let releaseDate: String?
    let displayDate: String?
    let permalinkUrl: String?
}

struct SCCollection<Item: Decodable>: Decodable {
    let collection: Lossy<Item>
    let nextHref: String?

    var items: [Item] { collection.items }
}

extension Lossy: Sendable where Element: Sendable {}
extension SCCollection: Sendable where Item: Sendable {}

/// An entry of `track_likes` / `playlist_likes` / `likes`.
struct SCLike: Decodable, Sendable {
    let track: SCTrack?
    let playlist: SCPlaylist?
}

struct SCChartEntry: Decodable, Sendable {
    let track: SCTrack
}

/// One row of `/mixed-selections`: a titled list of playlists.
struct SCSelection: Decodable, Sendable {
    let urn: String?
    let title: String?
    let description: String?
    let items: SCCollection<SCPlaylist>?
}

struct SCQuery: Decodable, Sendable {
    let output: String?
    let query: String?
}

struct SCStreamURL: Decodable, Sendable {
    let url: String
}
