import Foundation

/// A value of a list read on its own: nil when that entry can't be read (a newer app's service, a damaged entry), so the
/// others still come. Who reads a list this way counts the nils and says so (audit 2026-12-20, BUG-27).
public struct LenientEntry<Value: Decodable>: Decodable {
    public let value: Value?

    public init(from decoder: any Decoder) throws {
        value = try? Value(from: decoder)
    }
}

/// A playlist read song by song: a song that can't be read costs only itself, not its playlist. `mix` is nil when the
/// entry isn't a playlist at all. Windows: `MixStore.FromNodeLenient`.
public struct LenientMix: Decodable {
    public let mix: Mix?
    /// Songs left out of `mix`.
    public let unreadableSongs: Int

    /// Mix's own keys, for a playlist whose songs don't all read. Keep them in step with `Mix`.
    private enum Keys: String, CodingKey {
        case id, title, tracks, created, updated, about, cover, pinned
    }

    public init(from decoder: any Decoder) throws {
        if let mix = try? Mix(from: decoder) {
            self.mix = mix
            unreadableSongs = 0
            return
        }
        guard let c = try? decoder.container(keyedBy: Keys.self),
              let id = try? c.decode(UUID.self, forKey: .id),
              let title = try? c.decode(String.self, forKey: .title),
              let created = try? c.decode(Date.self, forKey: .created),
              let updated = try? c.decode(Date.self, forKey: .updated),
              let songs = try? c.decode([LenientEntry<Track>].self, forKey: .tracks) else {
            mix = nil
            unreadableSongs = 0
            return
        }
        var mix = Mix(id: id, title: title, tracks: songs.compactMap(\.value), created: created)
        mix.updated = updated
        mix.about = try? c.decodeIfPresent(String.self, forKey: .about)
        mix.cover = try? c.decodeIfPresent(Data.self, forKey: .cover)
        mix.pinned = try? c.decodeIfPresent(Date.self, forKey: .pinned)
        self.mix = mix
        unreadableSongs = songs.count - mix.tracks.count
    }

    /// The playlists of a list, with what was left out: entries that aren't a playlist, and songs.
    public static func read(_ entries: [LenientMix]) -> (mixes: [Mix], unreadablePlaylists: Int, unreadableSongs: Int) {
        let mixes = entries.compactMap(\.mix)
        return (mixes, entries.count - mixes.count, entries.reduce(0) { $0 + $1.unreadableSongs })
    }
}
