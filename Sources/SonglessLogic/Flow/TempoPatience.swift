import Foundation

/// After a Flow transition the new song goes back to its own tempo on a second player, which meets the first one without a
/// gap. When it didn't: a new rate on the player that sounds can leave a hole in the middle of the song, so the song stays at the
/// tempo it came in at, the way back is tried again a little later, and after that a pause, a jump or the next song hides
/// the change. Port: windows/src/OpenMusic.Core/Playback/Flow/TempoPatience.cs.
public enum TempoPatience {
    /// How long after each failed way back the next one begins (s by the clock).
    static let waits: [TimeInterval] = [5, 15]
    /// What has to be left of the song then: the way back itself, and the next song still opens in good time.
    static let needs: TimeInterval = 60

    /// When to try again after the `failed`th way back that failed. Nil: not any more, the song stays at the tempo it has.
    /// `left`: how long until the song is over, or left at a chosen place (s by the clock).
    public static func again(after failed: Int, left: TimeInterval) -> TimeInterval? {
        guard failed >= 1, failed <= waits.count else { return nil }
        let wait = waits[failed - 1]
        return left - wait >= needs ? wait : nil
    }

    /// Two starts that were off by the same (s): the player takes that long, it wasn't chance.
    static let alike: TimeInterval = 0.006
    /// More than this isn't how long a player takes to start (s).
    static let most: TimeInterval = 0.25

    /// How much sooner the second player is told to start (s; less than 0: later). `late`: how late it was at each start
    /// before, as if none had been moved. One start alone says nothing: the next one is left as it is.
    public static func sooner(after late: [TimeInterval]) -> TimeInterval {
        guard let last = late.last, let before = late.dropLast().last, abs(last - before) <= alike else { return 0 }
        let mean = (last + before) / 2
        return abs(mean) <= most ? mean : 0
    }
}
