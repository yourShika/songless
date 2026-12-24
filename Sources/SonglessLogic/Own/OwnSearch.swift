import Foundation

/// A song of the listener's as Search has it.
public struct OwnHit: Sendable {
    public var song: OwnSong
    /// It plays from its file now: not missing, and its folder can be reached.
    public var isHere: Bool

    public init(_ song: OwnSong, isHere: Bool) {
        self.song = song
        self.isHere = isHere
    }
}

/// Your Files above the services' results (docs/own-files.md, "Search").
/// Port: windows/src/OpenMusic.Core/Library/Own/OwnSearch.cs; both run Fixtures/own-search.json.
public struct OwnSearch: Sendable {
    public static let rows = 3
    /// Hits looked at for the rows: a word like "the" finds thousands, and each letter typed asks again.
    static let looked = 500

    /// At most three rows, each with the services that have it too in `extra["alsoOn"]`.
    public var own: [Track]
    /// The services' songs without those.
    public var services: [Track]
    /// There are more own songs than are shown.
    public var hasMore: Bool

    /// Two files of one recording are one row, and a service's song goes when a file here is the same recording. One that
    /// isn't sure stays: a live version, another length, names that come from the file's name.
    /// - Parameter own: `OwnLibrary.search`, in its order.
    public static func join(_ own: [OwnHit], _ services: [Track]) -> OwnSearch {
        let tracks = own.prefix(looked).map(\.song.track), groups = SameSongs.recordings(tracks)
        func worth(_ at: Int) -> (Int, Int, Int) { (own[at].isHere ? 1 : 0, own[at].song.isLossless ? 1 : 0, own[at].song.kbps ?? 0) }
        var found = OwnSearch(own: [], services: services, hasMore: groups.count > rows || own.count > looked)
        for group in groups.prefix(rows) {
            // The first of those worth most.
            let best = group.dropFirst().reduce(group[0]) { worth($1) > worth($0) ? $1 : $0 }
            var row = tracks[best]
            if own[best].isHere, !own[best].song.isGuessed {
                var also: [String] = []
                found.services.removeAll { theirs in
                    guard isSame(row, theirs) else { return false }
                    for service in [theirs.provider.rawValue] + (theirs.extra["alsoOn"] ?? "").split(separator: ",").map(String.init) where !also.contains(service) {
                        also.append(service)
                    }
                    return true
                }
                if !also.isEmpty { row.extra["alsoOn"] = also.joined(separator: ",") }
            }
            found.own.append(row)
        }
        return found
    }

    private static func isSame(_ own: Track, _ theirs: Track) -> Bool {
        guard let a = own.duration, let b = theirs.duration, b > 0, abs(a - b) <= SameSongs.sameLength else { return false }
        return SameSongs.recordings([own, theirs]).count == 1
    }
}
