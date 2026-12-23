import Foundation

/// One search's results from every service as one list (C#: `SearchMerge` in windows/src/OpenMusic.Core/Support; both run
/// Fixtures/search-merge.json). The services take turns, so the first rows aren't all one service's; a song several
/// services have is one row naming the others (`SameSongs.oneRow`), a copy that plays before one that doesn't, and another
/// recording of it (live, instrumental, nightcore) stays a row of its own. An album or single several services have is one card, the first service's; its page
/// leads to the others.
public enum SearchMerge {
    /// The first of each list, then the second of each, and so on.
    public static func turns<T>(_ lists: [[T]]) -> [T] {
        var found: [T] = []
        found.reserveCapacity(lists.reduce(0) { $0 + $1.count })
        for i in 0..<(lists.map(\.count).max() ?? 0) {
            for list in lists where i < list.count { found.append(list[i]) }
        }
        return found
    }

    /// The services' results, in the order the services were asked: the first service's top result, everything else
    /// taking turns.
    public static func merge(_ results: [SearchResults]) -> SearchResults {
        SearchResults(top: results.lazy.compactMap(\.top).first,
                      tracks: SameSongs.oneRow(turns(results.map(\.tracks)), worth: { $0.isPlayable ? 1 : 0 }),
                      albums: ShelfMerge.onceAcrossServices(turns(results.map(\.albums))), artists: turns(results.map(\.artists)),
                      playlists: turns(results.map(\.playlists)))
    }
}
