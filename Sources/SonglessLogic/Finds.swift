import Foundation

/// "Finds": songs Songless picked (radio, Autoplay, Shuffle & Discover, the new songs of Your Mix) and the listener heard to
/// the end. They wait in a list until the listener keeps them or lets them go.
/// Port: windows/src/OpenMusic.Core/Suggestions/Finds.cs, the same rules.
public enum Finds {
    /// So many songs are shown at most; older ones stay out of sight.
    public static let shown = 200

    /// Whether `seconds` of listening are most of a song of `length` seconds. Skipping ahead doesn't count as listening.
    public static func heardMost(_ seconds: Double, of length: Double?) -> Bool {
        guard let length, length >= 30 else { return false }
        return seconds >= length * 0.7
    }

    /// What is already known about a song when it was heard.
    public struct Known: Sendable, Equatable {
        /// It is in the list, or was kept or let go (also as another service's copy).
        public var isListed: Bool
        public var isLiked: Bool
        /// It is in one of the listener's own playlists.
        public var isInPlaylist: Bool
        public var isBlocked: Bool

        public init(isListed: Bool = false, isLiked: Bool = false, isInPlaylist: Bool = false, isBlocked: Bool = false) {
            self.isListed = isListed
            self.isLiked = isLiked
            self.isInPlaylist = isInPlaylist
            self.isBlocked = isBlocked
        }
    }

    /// Whether a heard song is a find: Songless suggested it, and the listener doesn't have it yet.
    public static func isFind(suggested: Bool, known: Known) -> Bool {
        suggested && !known.isListed && !known.isLiked && !known.isInPlaylist && !known.isBlocked
    }
}
