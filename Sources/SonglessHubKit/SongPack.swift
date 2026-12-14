import Foundation

/// One thing in a pack: lyrics, a clip, a page.
public struct PackItem: Sendable, Equatable {
    /// `PackKind`; a reader leaves out the ones it doesn't know.
    public var kind: String
    public var bytes: Data
    /// Short facts about it, by name.
    public var info: [String: String]
    /// When it was looked up (Unix ms).
    public var at: Int64?

    public init(kind: String, bytes: Data, info: [String: String] = [:], at: Int64? = nil) {
        self.kind = kind
        self.bytes = bytes
        self.info = info
        self.at = at
    }
}

/// The JSON is the apps' own for these (Lyrics, Playlist, Album, Track), the same on every device.
public enum PackKind {
    /// JSON: a song's lyrics.
    public static let lyrics = "lyrics"
    /// An MP4 clip.
    public static let canvas = "canvas"
    /// JSON: the playlist or album a page is about.
    public static let playlist = "playlist"
    public static let album = "album"
    /// JSON: the page's songs, a list.
    public static let tracks = "tracks"
    /// JSON: more albums by the artist, a list.
    public static let more = "more"
}

/// Songless's own file for what it has looked up once: kept on a device, and given to the listener's other devices as it is
/// (hub/PROTOCOL.md 7e), so that no service is asked for it twice. The C# apps have the same (SongPack.cs).
///
///     "SLP1" | uint32 LE: length of the list | the list, JSON | the items' bytes, one after the other
public struct SongPack: Sendable, Equatable {
    /// The format's name in `song.ask`, and the file's extension.
    public static let format = "slp1"
    /// The word in `HubDeviceView.commands` of a device that gives packs.
    public static let gives = "pack"
    /// Before the key in `song.ask`.
    public static let askPrefix = "pack:"
    public static let maxBytes = 64 * 1024 * 1024, maxListBytes = 1024 * 1024, maxItems = 64

    /// What it is about: `lyrics:provider:trackId`, `canvas:…`, `playlist:…`, `album:…`.
    public var key: String
    public var items: [PackItem]

    public init(key: String, items: [PackItem]) {
        self.key = key
        self.items = items
    }

    private static let magic = Data("SLP1".utf8)

    private struct Listed: Codable {
        var kind: String
        var size: Int
        var at: Int64?
        var info: [String: String]?
    }

    private struct List: Codable {
        var key: String
        var items: [Listed]
    }

    public func item(_ kind: String) -> PackItem? { items.first { $0.kind == kind } }

    public func data() throws -> Data {
        let encoder = JSONEncoder()
        // The same bytes every time: the other device checks that all parts are from one file.
        encoder.outputFormatting = [.sortedKeys, .withoutEscapingSlashes]
        let list = try encoder.encode(List(key: key, items: items.map {
            Listed(kind: $0.kind, size: $0.bytes.count, at: $0.at, info: $0.info.isEmpty ? nil : $0.info)
        }))
        var data = Self.magic
        withUnsafeBytes(of: UInt32(list.count).littleEndian) { data.append(contentsOf: $0) }
        data.append(list)
        for item in items { data.append(item.bytes) }
        return data
    }

    /// Nil when it isn't a whole pack.
    public init?(_ data: Data) {
        let data = Data(data)
        guard data.count >= 8, data.count <= Self.maxBytes, data.prefix(4) == Self.magic else { return nil }
        let length = (0..<4).reduce(0) { $0 | Int(data[4 + $1]) << (8 * $1) }
        guard length <= Self.maxListBytes, length <= data.count - 8,
              let list = try? JSONDecoder().decode(List.self, from: data[8..<(8 + length)]),
              !list.key.isEmpty, list.items.count <= Self.maxItems else { return nil }
        var items: [PackItem] = []
        var at = 8 + length
        for item in list.items {
            guard item.size >= 0, item.size <= data.count - at else { return nil }
            items.append(PackItem(kind: item.kind, bytes: Data(data[at..<(at + item.size)]), info: item.info ?? [:], at: item.at))
            at += item.size
        }
        guard at == data.count else { return nil }
        self.init(key: list.key, items: items)
    }
}
