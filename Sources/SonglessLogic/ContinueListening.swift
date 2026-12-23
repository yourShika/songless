import Foundation

/// "Continue Listening" on Home: the last places music was left at, from what this device remembers anyway: the queue in
/// the player, the earlier queues and the history. This is the part without a player: which of them are shown, and the
/// order. Port: windows/src/OpenMusic.Core/Suggestions/ContinueListening.cs, the same rules.
public enum ContinueListening {
    /// So many places are shown, the pinned playlists with them.
    public static let limit = 8
    /// A song this long is a mix or a set: one alone is a place to come back to.
    public static let longSong: TimeInterval = 15 * 60
    /// A long one counts once this much was heard, and while as much is left.
    static let margin: TimeInterval = 60
    /// With less left than this the last song of a list counts as over.
    static let ending: TimeInterval = 15
    /// Nothing older comes from the history.
    static let oldest: TimeInterval = 60 * 86400

    /// Something that could be gone on with.
    public struct Place: Sendable, Equatable {
        /// `over`: no place itself. Its list was played to the end, so what the history says of it until then is none either.
        /// `pinned`: a pinned playlist, which stays a place when it wasn't played for long or is over.
        public enum Kind: Sendable { case now, queue, history, over, pinned }

        public var kind: Kind
        /// The album or playlist it is in, as text; nil when it is in none that can be opened again.
        public var list: String?
        public var at: Date
        /// The song it goes on with: two places at the same recording are one.
        public var song: Track?

        public init(kind: Kind, list: String? = nil, at: Date, song: Track? = nil) {
            self.kind = kind
            self.list = list
            self.at = at
            self.song = song
        }
    }

    /// Whether `position` in a song is a place to come back to although it is the only song: a mix or a set that has begun
    /// and isn't over.
    public static func isLongPlace(position: TimeInterval, length: TimeInterval?) -> Bool {
        guard let length, length >= longSong else { return false }
        return position >= margin && length - position >= margin
    }

    /// What has become of a kept queue's album or playlist.
    public enum End: Sendable {
        /// It isn't over.
        case none
        /// Its songs are over and Autoplay had gone on: the place is the song's, not the list's.
        case autoplay
        /// It was left when its last song was over.
        case finished
    }

    /// - Parameters:
    ///   - isAutoplay: the song it was left at came from Autoplay.
    ///   - isLast: none of its own songs comes after that one.
    public static func end(isAutoplay: Bool, isLast: Bool, position: TimeInterval, length: TimeInterval?) -> End {
        if isAutoplay { return .autoplay }
        // The player goes back to the last song's start at the end.
        guard isLast, position < 1 || (length.map { $0 - position < ending } ?? false) else { return .none }
        return .finished
    }

    /// Where `song` is in an album or playlist that was opened again: the song the listener chose, also when a stand-in
    /// played for it, else one of the same title and artist (a service can list a song under another id). Nil: it isn't in it
    /// any more.
    public static func index(of song: Track, in songs: [Track]) -> Int? {
        let id = song.settingsID
        if let index = songs.firstIndex(where: { $0.settingsID == id }) { return index }
        guard !SongMatching.normalize(song.title).isEmpty else { return nil }
        let key = ShuffleDiscovery.key(song)
        return songs.firstIndex { ShuffleDiscovery.key($0) == key }
    }

    /// Which of `places` are shown, in order: the one in the player first, then the newest. Each album or playlist once: the
    /// player's and a kept queue know the exact place, the history only the song. A history entry without a list is no
    /// place. Each song once as well, whichever service or list it was left in. Pinned playlists that aren't among those follow in the order given, where there is room up to `Self.limit`.
    public static func pick(_ places: [Place], now: Date, limit: Int = limit) -> [Int] {
        let over = places.filter { $0.kind == .over }
        var order = places.indices.filter { i in
            let place = places[i]
            switch place.kind {
            case .over, .pinned: return false
            case .now, .queue: return true
            case .history:
                return place.list != nil && now.timeIntervalSince(place.at) < oldest
                    && !over.contains { $0.list == place.list && place.at <= $0.at }
            }
        }
        // What knows the exact place wins its list.
        func rank(_ kind: Place.Kind) -> Int { kind == .now ? 0 : kind == .queue ? 1 : 2 }
        order.sort { (rank(places[$0].kind), -places[$0].at.timeIntervalSince1970, $0) < (rank(places[$1].kind), -places[$1].at.timeIntervalSince1970, $1) }
        var lists: Set<String> = []
        order = order.filter { i in places[i].list.map { lists.insert($0).inserted } ?? true }
        let again = songsAgain(places, order)
        order = order.filter { !again.contains($0) }
        order.sort { a, b in
            if (places[a].kind == .now) != (places[b].kind == .now) { return places[a].kind == .now }
            return places[a].at != places[b].at ? places[a].at > places[b].at : a < b
        }
        order = Array(order.prefix(limit))
        let shown = Set(order.compactMap { places[$0].list })
        let pinned = places.indices.filter { i in places[i].kind == .pinned && places[i].list.map(shown.contains) != true }
        return order + pinned.prefix(max(0, Self.limit - order.count))
    }

    /// The places at a recording another one of `order` is at already: the player's stays, then the one in an album or
    /// playlist, then the newest.
    private static func songsAgain(_ places: [Place], _ order: [Int]) -> Set<Int> {
        let at = order.filter { places[$0].song != nil }
        func rank(_ i: Int) -> Int { places[i].kind == .now ? 0 : places[i].list != nil ? 1 : 2 }
        var again: Set<Int> = []
        // A stand-in is the song it plays for.
        for group in SameSongs.recordings(at.compactMap { places[$0].song?.chosen }) where group.count > 1 {
            let best = group.map { at[$0] }.sorted {
                (rank($0), -places[$0].at.timeIntervalSince1970, $0) < (rank($1), -places[$1].at.timeIntervalSince1970, $1)
            }
            again.formUnion(best.dropFirst())
        }
        return again
    }
}
