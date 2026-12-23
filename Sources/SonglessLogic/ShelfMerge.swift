import Foundation

/// Home and New from several services (C#: `ShelfMerge` in windows/src/OpenMusic.Core/Support; both run
/// Fixtures/shelf-merge.json): their shelves one after another, without the songs and releases a service before already
/// shows. One service's own shelves stay as it sent them (its charts may repeat its Listen Again), and playlists, artists
/// and moods are left alone.
public enum ShelfMerge {
    /// - Parameter services: each service's shelves, in the order the services are shown.
    /// - Returns: the shelves with the place of their service in `services`; empty ones are left out.
    public static func merge(_ services: [[Shelf]]) -> [(service: Int, shelf: Shelf)] {
        var tracks: [(service: Int, track: Track, id: String)] = []
        var albums: [(service: Int, album: Album, id: String)] = []
        for (service, shelves) in services.enumerated() {
            for item in shelves.flatMap(\.items) {
                switch item {
                case .track(let track): tracks.append((service, track, item.id))
                case .album(let album): albums.append((service, album, item.id))
                default: break
                }
            }
        }
        // What a service before has, by the ids of the copies that go.
        var gone: Set<String> = []
        for group in SameSongs.recordings(tracks.map(\.track)) {
            gone.formUnion(group.filter { tracks[$0].service > tracks[group[0]].service }.map { tracks[$0].id })
        }
        for group in sameReleases(albums.map(\.album)) {
            gone.formUnion(group.filter { albums[$0].service > albums[group[0]].service }.map { albums[$0].id })
        }
        return services.enumerated().flatMap { service, shelves in
            shelves.compactMap { shelf in
                var kept = shelf
                if shelf.items.contains(where: { gone.contains($0.id) }) { kept.items.removeAll { gone.contains($0.id) } }
                return kept.items.isEmpty ? nil : (service, kept)
            }
        }
    }

    /// The list without releases another service's entry before already stands for.
    public static func onceAcrossServices(_ albums: [Album]) -> [Album] {
        var gone: Set<Int> = []
        for group in sameReleases(albums) { gone.formUnion(group.filter { albums[$0].provider != albums[group[0]].provider }) }
        return albums.indices.filter { !gone.contains($0) }.map { albums[$0] }
    }

    /// Every release once, as the places where it is: the same whole title ("Album" and "Album (Deluxe)" are two), a
    /// shared artist, and both an album or both a single or EP. One without a title or artist is alone.
    static func sameReleases(_ albums: [Album]) -> [[Int]] {
        func folded(_ text: String) -> String { SongMatching.words(SongMatching.Upload.fold(text)).joined(separator: " ") }
        var groups: [[Int]] = []
        var artists: [Set<String>] = []
        var byKey: [String: [Int]] = [:]
        for (i, album) in albums.enumerated() {
            let title = folded(album.title)
            let names = Set(album.artists.map { folded($0.name) }.filter { !$0.isEmpty })
            let isKnown = !title.isEmpty && !names.isEmpty
            let key = title + (album.kind == .single || album.kind == .ep ? "|single" : "")
            if isKnown, let same = byKey[key]?.first(where: { !artists[$0].isDisjoint(with: names) }) {
                groups[same].append(i)
                continue
            }
            if isKnown { byKey[key, default: []].append(groups.count) }
            groups.append([i])
            artists.append(names)
        }
        return groups
    }
}
