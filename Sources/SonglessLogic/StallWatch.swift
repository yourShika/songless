import Foundation

/// Whether a Spotify device that says "playing" really plays. One that never moves (Spotify asleep in the background on an
/// iPhone) stands still.
public struct StallWatch: Sendable {
    /// Seconds a "playing" song may stand still before it counts as not playing.
    public static let limit: TimeInterval = 11
    /// A place this far (seconds) behind the last one is another place in the song: the listener went back, here or in
    /// Spotify. Less than that a standing device tells too, now a little more, now a little less.
    static let back: TimeInterval = 2

    private var place: TimeInterval?
    private var movedAt: TimeInterval

    public init(at now: TimeInterval) { movedAt = now }

    /// The listener went to another place: Spotify has the whole time again. Else the same line sung again and again would
    /// look like standing still.
    public mutating func restart(at now: TimeInterval) { movedAt = max(movedAt, now) }

    /// Takes the place Spotify tells; true once it has stood still for too long. Time before `awakeSince` doesn't count
    /// (the app was frozen and took no samples).
    public mutating func stands(at position: TimeInterval, now: TimeInterval, awakeSince: TimeInterval) -> Bool {
        if let place, position <= place + 0.5, position >= place - Self.back {
            return now - max(movedAt, awakeSince) > Self.limit
        }
        place = position
        movedAt = now
        return false
    }
}
