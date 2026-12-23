/// What was heard, each recording once, whichever services it was heard on (C#: `HeardOnce` in
/// windows/src/OpenMusic.Core/Library; both run Fixtures/heard-once.json). Only for showing: History keeps every song, and
/// every play counts.
public enum HeardOnce {
    public struct Row: Hashable, Sendable {
        /// The place of the copy to show: the Main Service's, else the one heard last.
        public var shown: Int
        /// Everything the row stands for, newest first.
        public var places: [Int]
    }

    /// The rows of one day of History, `songs` newest first. A stand-in is the song it plays for.
    public static func rows(_ songs: [Track], main: ProviderID?) -> [Row] {
        SameSongs.recordings(songs.map(\.chosen)).map { places in
            Row(shown: copy(places, main) { songs[$0].provider }, places: places)
        }
    }

    /// Something for the Recently Played shelf.
    public struct Heard: Sendable {
        public var song: Track
        /// The album or playlist it was played from, or the song itself.
        public var tile: MediaItem
        /// A service remembers it: its album is shown in the song's place.
        public var isRemembered: Bool

        public init(song: Track, tile: MediaItem, isRemembered: Bool = false) {
            self.song = song
            self.tile = tile
            self.isRemembered = isRemembered
        }
    }

    /// The Recently Played shelf: albums, playlists and songs, none of them twice. A song that stands there isn't shown
    /// again from another service, and neither is a release.
    /// - Parameter heard: in the order shown: heard here, then what the services remember.
    public static func shelf(_ heard: [Heard], main: ProviderID?, limit: Int) -> [MediaItem] {
        func isSong(_ item: MediaItem) -> Bool { if case .track = item { true } else { false } }
        // The tiles of songs by their place; the other ones (a list played here) stand for themselves.
        var songs: [Int: MediaItem] = [:]
        var again: Set<Int> = []
        for places in SameSongs.recordings(heard.map(\.song.chosen)) {
            let own = places.filter { heard[$0].isRemembered || isSong(heard[$0].tile) }
            guard let first = own.first else { continue }
            let best = heard[copy(own, main) { heard[$0].song.provider }]
            // Heard here as a song, it stays one.
            songs[first] = heard[first].isRemembered ? best.tile : .track(best.song)
            again.formUnion(own.dropFirst())
        }
        var ids: Set<String> = []
        var tiles = heard.indices.filter { !again.contains($0) }.map { songs[$0] ?? heard[$0].tile }.filter { ids.insert($0.id).inserted }

        // Comparing releases takes a while: not those that are far from being shown.
        tiles = Array(tiles.prefix(3 * limit))
        let albums = tiles.enumerated().compactMap { at, tile in
            if case .album(let album) = tile { (at: at, album: album) } else { nil }
        }
        var gone: Set<Int> = []
        for places in ShelfMerge.sameReleases(albums.map(\.album)) {
            let kept = albums[copy(places, main) { albums[$0].album.provider }]
            let others = places.filter { albums[$0].album.provider != kept.album.provider }
            guard !others.isEmpty else { continue }
            gone.formUnion(others.map { albums[$0].at })
            let first = albums[places[0]].at
            if gone.remove(first) != nil { gone.insert(kept.at) }
            tiles[first] = .album(kept.album)
        }
        return Array(tiles.indices.filter { !gone.contains($0) }.map { tiles[$0] }.prefix(limit))
    }

    private static func copy(_ places: [Int], _ main: ProviderID?, service: (Int) -> ProviderID) -> Int {
        places.first { service($0) == main } ?? places[0]
    }
}
