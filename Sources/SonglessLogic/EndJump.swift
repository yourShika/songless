import Foundation

/// A song that stands at its end although hardly any of it was played: nobody went there, AVPlayer jumped (seen on an
/// iPhone in the background, two songs in a row within a second). Such a song isn't over: the engine opens it again where
/// it was last heard instead of going on to the next one.
public enum EndJump {
    /// Where the song was known to be, and when. Set by every tick and whenever the engine itself puts it somewhere.
    public struct Place: Hashable, Sendable {
        public var position: TimeInterval
        public var date: Date

        public init(position: TimeInterval, date: Date) {
            self.position = position
            self.date = date
        }
    }

    /// Ticks come late, and a clock is never exact: this much of the song (s) may be missing and it still just ended.
    public static let slack: TimeInterval = 5

    /// Opened again this often for one song, then its end counts (a file that really stops there).
    public static let tries = 2

    /// Whether the song is opened from a fresh stream, the `jumps`th time it jumped: twice from the same one, it is what is on
    /// the device that can't be read (a kept file then goes, or it would jump again at every play).
    public static func needsFreshStream(jumps: Int) -> Bool { jumps > 1 }

    /// Whether the song got from `last` to `position` (at its end) faster than it can play. `rate`: the fastest it ran.
    public static func jumped(from last: Place?, to position: TimeInterval, end: TimeInterval?, now: Date, rate: Double) -> Bool {
        guard let last, let end, position.isFinite, position >= end - 1 else { return false }
        let played = max(0, now.timeIntervalSince(last.date)) * max(1, rate)
        return position - last.position > played + slack
    }
}
