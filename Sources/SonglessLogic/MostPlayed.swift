import Foundation

/// The artists and songs the listener plays most, for Siri ("Play Queen in Songless") and the iPhone's search.
public struct MostPlayed: Sendable {
    public struct ArtistEntry: Hashable, Sendable {
        public let name: String
        /// The artist's page, when a play named it.
        public let artistID: String?
        public let provider: ProviderID
        public let plays: Int
        /// The cover of their most played song.
        public let artwork: Artwork?
    }

    public let artists: [ArtistEntry]
    public let songs: [Track]

    /// Counted over the last year; an artist or song played once isn't a favorite.
    public init(_ log: [PlayRecord], now: Date = Date(), artists artistLimit: Int, songs songLimit: Int) {
        let start = now.addingTimeInterval(-365 * 86400)
        var songCounts: [String: (track: Track, plays: Int, last: Date)] = [:]
        var artistCounts: [String: (name: String, id: String?, provider: ProviderID, plays: Int, last: Date, songs: [String: Int])] = [:]
        for play in log where play.at >= start {
            let track = play.track
            let song = songCounts[track.id]
            songCounts[track.id] = (track, (song?.plays ?? 0) + 1, max(song?.last ?? play.at, play.at))
            guard let artist = track.artists.first, !artist.name.isEmpty else { continue }
            let key = artist.name.lowercased()
            var entry = artistCounts[key] ?? (artist.name, artist.id, track.provider, 0, play.at, [:])
            entry.plays += 1
            entry.last = max(entry.last, play.at)
            if entry.id == nil, let id = artist.id {
                entry.id = id
                entry.provider = track.provider
            }
            entry.songs[track.id, default: 0] += 1
            artistCounts[key] = entry
        }
        // The same counts always come out in the same order: the newer one first, then by name.
        songs = songCounts.values.filter { $0.plays > 1 }
            .sorted { ($0.plays, $0.last, $1.track.id) > ($1.plays, $1.last, $0.track.id) }
            .prefix(songLimit).map(\.track)
        artists = artistCounts.values.filter { $0.plays > 1 }
            .sorted { ($0.plays, $0.last, $1.name) > ($1.plays, $1.last, $0.name) }
            .prefix(artistLimit).map { entry in
                let top = entry.songs.max { ($0.value, $1.key) < ($1.value, $0.key) }?.key
                return ArtistEntry(name: entry.name, artistID: entry.id, provider: entry.provider, plays: entry.plays,
                                   artwork: top.flatMap { songCounts[$0]?.track.artwork })
            }
    }
}

/// Names Siri learns for "Play … in Songless": short enough to say, each once.
public enum SpokenNames {
    /// The positions in `names` to keep, in order, at most `limit`: not empty, not longer than 60 characters, and none
    /// that reads the same as an earlier one ("Queen" the artist wins over "Queen" the song when artists come first).
    public static func pick(_ names: [String], limit: Int) -> [Int] {
        var seen: Set<String> = []
        var kept: [Int] = []
        for (index, name) in names.enumerated() where kept.count < limit {
            let key = SongMatching.normalize(name)
            guard !key.isEmpty, name.count <= 60, seen.insert(key).inserted else { continue }
            kept.append(index)
        }
        return kept
    }
}
