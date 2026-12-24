import Foundation

/// A queue entry that will be skipped when its turn comes: it can't play, and there is no copy of it. Found out while the song
/// before it plays, so that the next one that plays is made ready (and Flow goes into that one). Not saved.
/// C#: `PassedOver` in windows/src/OpenMusic.Core/Playback.
public struct PassedOver: Sendable {
    /// Half an hour later it is tried again.
    public static let lasts: TimeInterval = 30 * 60

    /// Why the song's own service can't play it; `PlaysElsewhereError` when it was to play from another one, which has none.
    public let error: any Error
    public let at: Date
}

/// A song the player skips, for the one notice about it.
public struct SkippedSong: Sendable {
    /// The entry in the queue: it stays there, and tapping it tries it again.
    public let uid: UUID
    /// The song as the listener chose it, also when it was a copy that couldn't play.
    public let track: Track
    /// Why its own service can't play it (`PassedOver.error`).
    public let error: any Error
    /// The words for `error` as the player knows them.
    public let message: String
    /// `substitute` was asked and had no copy that plays. False: there was nobody to ask, or no answer.
    public let hasNoCopy: Bool
    /// The song before it still plays.
    public let isAhead: Bool
}
