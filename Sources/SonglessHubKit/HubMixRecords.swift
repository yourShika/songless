import Foundation
import SonglessLogic

// Songless playlists as library records (PROTOCOL.md section 7a): one `mix` record each, and what doesn't fit into one
// (the hub takes 512 KiB of data a record) in `mix.part` records sent before it.
// Port: windows/src/OpenMusic.Core/Library/MixRecords.cs, the same shapes.

/// A Songless playlist as the hub carries it.
public struct HubSharedMix: Codable, Sendable, Hashable {
    public var title: String
    public var tracks: [HubTrack]
    /// Unix ms.
    public var created: Int64
    public var updated: Int64
    /// Description, cover (base64 JPEG) and when it was pinned (unix ms); left out when unset.
    public var about: String?
    public var cover: Data?
    public var pinned: Int64?
    /// The version (unix ms) it was made from: the last one this device and the hub both had.
    public var base: Int64?
    /// Its cover is in a `mix.part` record, or was too large altogether: a device without that part keeps the one it has.
    public var coverApart: Bool?
    /// The ids of the listener's own songs (`local`) that were removed from it (`OwnPlaylists`): an app that doesn't know them
    /// leaves such songs out, so a missing one alone says nothing. Left out when there are none.
    public var gone: [String]?

    public init(title: String, tracks: [HubTrack], created: Int64, updated: Int64, about: String? = nil, cover: Data? = nil,
                pinned: Int64? = nil, base: Int64? = nil, gone: [String]? = nil) {
        self.title = title
        self.tracks = tracks
        self.created = created
        self.updated = updated
        self.about = about
        self.cover = cover
        self.pinned = pinned
        self.base = base
        self.gone = gone
    }

    /// Only own songs are ever named in `gone`.
    static func own(_ gone: [String]?) -> [String]? {
        let own = gone?.filter { $0.hasPrefix(ProviderID.local.rawValue + ":") } ?? []
        return own.isEmpty ? nil : own
    }
}

/// What stands in the `mix` record of a playlist whose songs are in parts. It has no `title`, so a version of the app
/// that doesn't know parts skips it and keeps the playlist it has.
struct HubMixManifest: Codable {
    var name: String
    /// How many parts with songs (`<id>/0` …), and how many songs in all.
    var parts: Int
    var count: Int
    var created: Int64
    var updated: Int64
    var about: String?
    var pinned: Int64?
    var base: Int64?
    var coverApart: Bool?
    var gone: [String]?
}

/// A `mix.part` record's data: some of the songs, or the cover.
struct HubMixPart: Codable {
    var tracks: [HubTrack]?
    var cover: Data?
}

/// The parts of a playlist the hub has, so the ones a new version doesn't use any more can go.
public struct HubMixParts: Codable, Sendable, Hashable {
    /// How many parts with songs.
    public var songs = 0
    public var cover = false

    public init() {}

    public var isEmpty: Bool { songs == 0 && !cover }

    /// After the hub got or sent this part (`HubMixRecords.part`).
    public mutating func take(_ key: String, deleted: Bool) {
        if key == "cover" {
            cover = !deleted
        } else if let index = Int(key), index >= 0, index < HubMixRecords.maxParts {
            songs = deleted ? min(songs, index) : max(songs, index + 1)
        }
    }
}

public enum HubMixRecords {
    public static let collection = "mix"
    public static let partCollection = "mix.part"

    /// The hub refuses a record whose data is larger (its JSON text).
    public static let maxData = 512 * 1024
    /// Songs go into parts of about this size.
    static let partData = 400 * 1024
    /// Far more than any playlist (some 60,000 songs); past it one isn't shared.
    static let maxParts = 64

    public enum Packed {
        /// In the order they must be sent: the parts first, the `mix` record last.
        case records([HubLibraryRecord])
        /// Too large even in parts.
        case tooLarge
    }

    /// A playlist's records. `had`: the parts the hub has of it; the ones it doesn't need any more are removed.
    public static func pack(_ mix: HubSharedMix, id: String, had: HubMixParts = HubMixParts()) throws -> Packed {
        let whole = try HubJSON.from(mix)
        if size(whole) <= maxData {
            return .records(surplus(of: id, had: had, at: mix.updated)
                + [HubLibraryRecord(collection: collection, id: id, updatedAt: mix.updated, data: whole)])
        }
        var used = HubMixParts()
        var records: [HubLibraryRecord] = []
        // Without its cover it may fit; the cover goes ahead on its own.
        var bare = mix
        bare.cover = nil
        bare.coverApart = nil
        if let cover = mix.cover {
            bare.coverApart = true
            let data = try HubJSON.from(HubMixPart(cover: cover))
            if size(data) <= maxData {
                records.append(HubLibraryRecord(collection: partCollection, id: "\(id)/cover", updatedAt: mix.updated, data: data))
                used.cover = true
            }
        }
        let bareData = try HubJSON.from(bare)
        if size(bareData) <= maxData {
            return .records(records + surplus(of: id, had: had, used: used, at: mix.updated)
                + [HubLibraryRecord(collection: collection, id: id, updatedAt: mix.updated, data: bareData)])
        }
        var parts: [[HubTrack]] = [[]]
        var bytes = 0
        for track in mix.tracks {
            let length = try size(HubJSON.from(track)) + 1
            guard length <= partData else { return .tooLarge }
            if bytes + length > partData {
                parts.append([])
                bytes = 0
            }
            parts[parts.count - 1].append(track)
            bytes += length
        }
        guard parts.count <= maxParts else { return .tooLarge }
        for (index, tracks) in parts.enumerated() {
            records.append(HubLibraryRecord(collection: partCollection, id: "\(id)/\(index)", updatedAt: mix.updated,
                                            data: try HubJSON.from(HubMixPart(tracks: tracks))))
        }
        used.songs = parts.count
        records += surplus(of: id, had: had, used: used, at: mix.updated)
        let manifest = HubMixManifest(name: mix.title, parts: parts.count, count: mix.tracks.count, created: mix.created, updated: mix.updated,
                                      about: mix.about, pinned: mix.pinned, base: mix.base, coverApart: bare.coverApart, gone: mix.gone)
        let data = try HubJSON.from(manifest)
        guard size(data) <= maxData else { return .tooLarge }
        return .records(records + [HubLibraryRecord(collection: collection, id: id, updatedAt: mix.updated, data: data)])
    }

    /// A deleted playlist's records: its parts go too.
    public static func removal(id: String, at: Int64, had: HubMixParts = HubMixParts()) -> [HubLibraryRecord] {
        surplus(of: id, had: had, at: at)
            + [HubLibraryRecord(collection: collection, id: id, updatedAt: at, deleted: true, data: nil)]
    }

    /// The playlist a `mix.part` record belongs to, and which part it is ("0", "1" …, "cover").
    public static func part(_ record: HubLibraryRecord) -> (mix: String, key: String)? {
        guard record.collection == partCollection, let mark = record.id.lastIndex(of: "/") else { return nil }
        return (String(record.id[..<mark]), String(record.id[record.id.index(after: mark)...]))
    }

    private static func surplus(of id: String, had: HubMixParts, used: HubMixParts = HubMixParts(), at: Int64) -> [HubLibraryRecord] {
        var keys = used.songs < had.songs ? (used.songs..<had.songs).map(String.init) : []
        if had.cover, !used.cover { keys.append("cover") }
        return keys.map { HubLibraryRecord(collection: partCollection, id: "\(id)/\($0)", updatedAt: at, deleted: true, data: nil) }
    }

    /// The length of the JSON text, as the hub counts it (bytes, so never less).
    static func size(_ data: HubJSON) -> Int {
        let encoder = JSONEncoder()
        encoder.outputFormatting = [.withoutEscapingSlashes]
        return (try? encoder.encode(data).count) ?? .max
    }
}

/// Puts playlists from the hub together again: keeps the parts until their `mix` record arrives.
public struct HubMixInbox {
    /// Parts by record id ("<playlist>/<index>" or "<playlist>/cover").
    private var parts: [String: (updatedAt: Int64, part: HubMixPart)] = [:]
    /// Playlists whose `mix` record came without all of its parts (the app was closed in between).
    public private(set) var incomplete: Set<String> = []

    public init() {}

    public enum Result {
        case mix(HubSharedMix)
        /// Songs are missing: ask the hub for everything once more (`incomplete` has the playlist then).
        case waiting
        /// Not a playlist this version reads.
        case unreadable
    }

    public mutating func take(part record: HubLibraryRecord) {
        guard record.collection == HubMixRecords.partCollection else { return }
        if record.isDeleted {
            parts[record.id] = nil
        } else if let part = try? record.data?.decode(HubMixPart.self) {
            parts[record.id] = (record.updatedAt, part)
        }
    }

    /// The playlist of a `mix` record that isn't a removal.
    public mutating func take(mix record: HubLibraryRecord) -> Result {
        guard let data = record.data else { return .unreadable }
        if var mix = try? data.decode(HubSharedMix.self) {
            if mix.coverApart == true, let cover = part("\(record.id)/cover", of: record.updatedAt)?.cover {
                mix.cover = cover
                mix.coverApart = nil
            }
            mix.gone = HubSharedMix.own(mix.gone)
            forget(record.id)
            return .mix(mix)
        }
        guard let manifest = try? data.decode(HubMixManifest.self), manifest.parts > 0, manifest.parts <= HubMixRecords.maxParts else { return .unreadable }
        var tracks: [HubTrack] = []
        for index in 0..<manifest.parts {
            guard let some = part("\(record.id)/\(index)", of: record.updatedAt)?.tracks else {
                incomplete.insert(record.id)
                return .waiting
            }
            tracks += some
        }
        guard tracks.count == manifest.count else { return .unreadable }
        var mix = HubSharedMix(title: manifest.name, tracks: tracks, created: manifest.created, updated: manifest.updated,
                               about: manifest.about, pinned: manifest.pinned, base: manifest.base, gone: HubSharedMix.own(manifest.gone))
        if manifest.coverApart == true {
            mix.cover = part("\(record.id)/cover", of: record.updatedAt)?.cover
            if mix.cover == nil { mix.coverApart = true }
        }
        forget(record.id)
        return .mix(mix)
    }

    /// The playlist is here (or gone): its parts aren't needed any more.
    public mutating func forget(_ id: String) {
        incomplete.remove(id)
        for key in parts.keys where key.hasPrefix(id + "/") { parts[key] = nil }
    }

    /// Asked the hub for everything and some parts are still missing: their device sends them again when it's back.
    public mutating func giveUp() { incomplete = [] }

    private func part(_ id: String, of version: Int64) -> HubMixPart? {
        parts[id].flatMap { $0.updatedAt == version ? $0.part : nil }
    }
}
