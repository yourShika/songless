import Foundation

/// "Continue Listening" on Home: the last places music was left at, from what this device remembers anyway: the queue in
/// the player, the earlier queues and the history. This is the part without a player: which of them are shown, and the
/// order. Port: windows/src/OpenMusic.Core/Suggestions/ContinueListening.cs, the same rules.
public enum ContinueListening {
    /// So many places are shown.
    public static let limit = 8
    /// A song this long is a mix or a set: one alone is a place to come back to.
    public static let longSong: TimeInterval = 15 * 60
    /// A long one counts once this much was heard, and while as much is left.
    static let margin: TimeInterval = 60
    /// Nothing older comes from the history.
    static let oldest: TimeInterval = 60 * 86400

    /// Something that could be gone on with.
    public struct Place: Sendable, Equatable {
        public enum Kind: Sendable { case now, queue, history }

        public var kind: Kind
        /// The album or playlist it is in, as text; nil when it is in none that can be opened again.
        public var list: String?
        public var at: Date

        public init(kind: Kind, list: String? = nil, at: Date) {
            self.kind = kind
            self.list = list
            self.at = at
        }
    }

    /// Whether `position` in a song is a place to come back to although it is the only song: a mix or a set that has begun
    /// and isn't over.
    public static func isLongPlace(position: TimeInterval, length: TimeInterval?) -> Bool {
        guard let length, length >= longSong else { return false }
        return position >= margin && length - position >= margin
    }

    /// Which of `places` are shown, in order: the one in the player first, then the newest. Each album or playlist once: the
    /// player's and a kept queue know the exact place, the history only the song. A history entry without a list is no
    /// place.
    public static func pick(_ places: [Place], now: Date, limit: Int = limit) -> [Int] {
        var order = places.indices.filter { i in
            places[i].kind != .history || (places[i].list != nil && now.timeIntervalSince(places[i].at) < oldest)
        }
        // What knows the exact place wins its list.
        func rank(_ kind: Place.Kind) -> Int { kind == .now ? 0 : kind == .queue ? 1 : 2 }
        order.sort { (rank(places[$0].kind), -places[$0].at.timeIntervalSince1970, $0) < (rank(places[$1].kind), -places[$1].at.timeIntervalSince1970, $1) }
        var lists: Set<String> = []
        order = order.filter { i in places[i].list.map { lists.insert($0).inserted } ?? true }
        order.sort { a, b in
            if (places[a].kind == .now) != (places[b].kind == .now) { return places[a].kind == .now }
            return places[a].at != places[b].at ? places[a].at > places[b].at : a < b
        }
        return Array(order.prefix(limit))
    }
}
