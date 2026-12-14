import Foundation
import OpenMusicCore

/// Finds an album on another service: the same name, an artist of the same name and the same number of songs.
/// Remembered per album and service.
enum AlbumLinks {
    @MainActor private static let store = ServiceLinkStore<Album>(defaultsKey: "albumLinks.v1")

    @MainActor static func lookup(_ album: Album, on service: ProviderID) -> LinkLookup<Album> {
        store.lookup(album.id, on: service)
    }

    static func titleMatches(_ a: String, _ b: String) -> Bool {
        let x = SongMatching.normalize(a), y = SongMatching.normalize(b)
        return !x.isEmpty && x == y
    }

    static func artistMatches(_ candidate: Album, _ album: Album) -> Bool {
        let names = album.artists.map(\.name).filter { !$0.isEmpty }
        guard !names.isEmpty, !candidate.artists.isEmpty else { return true }
        return candidate.artists.contains { c in names.contains { ArtistLinks.score(c.name, for: $0) >= 85 } }
    }

    /// The album on `provider` with `trackCount` songs, or nil. A candidate whose count the search didn't give is
    /// loaded (through the page cache, so switching to it is instant). A failed search isn't remembered.
    @MainActor static func find(_ album: Album, trackCount: Int, on provider: any MusicProvider, model: AppModel) async -> Album? {
        switch store.lookup(album.id, on: provider.id) {
        case .found(let match, _): return match
        case .missing: return nil
        case .unknown: break
        }
        let query = ([album.title] + album.artists.prefix(1).map(\.name)).joined(separator: " ")
        let results: SearchResults
        do { results = try await provider.search(query, scope: .albums) } catch { return nil }
        let candidates = results.albums.filter { titleMatches($0.title, album.title) && artistMatches($0, album) }.prefix(4)
        var match: Album?
        for candidate in candidates {
            if let count = candidate.trackCount {
                if count == trackCount { match = candidate; break }
                continue
            }
            let detail: AlbumDetail? = try? await model.cached("album:\(candidate.id)") { try await model.keptAlbum(candidate.providerID, from: provider) }
            if let detail, detail.tracks.count == trackCount { match = candidate; break }
        }
        store.save(match.map { ($0, 100) }, for: album.id, on: provider.id, back: match.map { (album, $0.id, album.provider) })
        return match
    }
}
