/// Repeat All while a playlist plays: only the playlist's songs and what the listener queued play. What Autoplay and
/// Shuffle & Discover picked goes, also what played already, or it would come back when the queue starts over. Port:
/// windows/src/OpenMusic.Core/Playback/PlaylistRepeat.cs, with the same cases (Fixtures/playlist-repeat.json).
public enum PlaylistRepeat {
    /// What an entry is, for one that can't say it otherwise: it came from another device, or the listener made it their own
    /// (`QueueEntry.origin`; also on the hub).
    public static let fromPlaylist = "playlist"
    public static let picked = "pick"
    public static let listeners = "listener"

    public enum Part: Sendable {
        /// The listener queued or moved it: it stays, and doesn't say what plays.
        case listeners
        /// Autoplay or Shuffle & Discover brought it.
        case pick
        case playlist
        /// An album, a radio, a search, a single song.
        case other

        /// What the entry is to another device, which doesn't know where its songs come from.
        public var origin: String? {
            switch self {
            case .listeners: PlaylistRepeat.listeners
            case .pick: PlaylistRepeat.picked
            case .playlist: PlaylistRepeat.fromPlaylist
            case .other: nil
            }
        }
    }

    /// The listener's own playlists ("mix:…"), those of a service and the liked songs are playlists. Windows also calls
    /// Downloads, History and Other Versions one, without a service: those aren't.
    /// - Parameters:
    ///   - kind: `PlaybackContext.Kind`'s raw value.
    ///   - isPick: Autoplay or Shuffle & Discover brought the entry.
    public static func part(kind: String?, id: String?, hasProvider: Bool, isPick: Bool, isUserQueued: Bool, origin: String?) -> Part {
        if isUserQueued || origin == listeners { return .listeners }
        if isPick || origin == picked { return .pick }
        let playlist = switch kind {
        case "likedSongs": true
        case "playlist": hasProvider || id?.hasPrefix("mix:") == true
        default: origin == fromPlaylist
        }
        return playlist ? .playlist : .other
    }

    /// A playlist plays: at least half of the queue's own songs are from one, whatever the current song is.
    public static func plays(_ queue: some Sequence<Part>) -> Bool {
        var own = 0, others = 0
        for part in queue {
            if part == .playlist { own += 1 } else if part == .other { others += 1 }
        }
        return own > 0 && own >= others
    }

    /// How many songs at the start, given by their places in the list from before the shuffle, still stand in the list's
    /// order. 0 when that says nothing: one song, or two of many.
    public static func leadingInOrder(_ ranks: [Int]) -> Int {
        let sorted = ranks.sorted()
        var count = 0
        while count < ranks.count, ranks[count] == sorted[count], count == 0 || ranks[count] > ranks[count - 1] { count += 1 }
        return count >= 3 || (count == 2 && ranks.count == 2) ? count : 0
    }
}
