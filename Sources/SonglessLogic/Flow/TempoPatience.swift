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

    /// Further from its own tempo than Flow bends a song unasked (`TransitionChoice.tempoMatch`, `tempoRate`): that isn't kept for
    /// minutes. When the way back fails the song takes its own at once, with a step that may be heard.
    public static func isFar(_ bent: Double, own: Double) -> Bool { own > 0 && abs(bent / own - 1) > FlowPlanner.maxBend + 0.005 }

    /// How far ahead the second player is started, try by try (s), and how long it may take to open before: a song that is far from
    /// its own tempo doesn't wait long.
    public static func leads(far: Bool) -> [TimeInterval] { far ? [1.5, 2.5] : [1.5, 3, 4.5, 6] }
    public static func opening(far: Bool) -> TimeInterval { far ? 3 : 8 }

    /// How far beside the first player the second one starts (s of the song), so that the two are at the same place in the middle
    /// of the time the sound moves over: at two tempos they part again. As near as Flow bends unasked that is a few ms, and they
    /// start at the same place.
    public static func beside(_ bent: Double, own: Double) -> TimeInterval { isFar(bent, own: own) ? (bent - own) * middle : 0 }
    /// From the start of the second player to there: it is looked at first, then the sound takes 80 ms (s by the clock).
    static let middle: TimeInterval = 0.07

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
