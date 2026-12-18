import Foundation

/// Repeat One with a transition (Settings › Transitions: Crossfade or Flow): the song goes into its own start the way it
/// goes into a next song. The player hands the engine the playing song as the next one, the engine opens it a second
/// time, and at the end the copy takes over; the player stays on the same queue entry and counts it as a new play.
/// The same in the Windows and Android apps.
public enum RepeatTransition {
    /// Repeat One started the song over this short a while ago and it ended again: it can't be played (a song the
    /// player jumped to the end of), so the next one plays instead.
    public static let gap: TimeInterval = 2

    /// Whether the player hands the engine the playing song as its next one. Not in listening sync (the group starts the
    /// song again), and not when the sleep timer stops after it. Whether a transition goes into it is the engine's to
    /// say (without one it starts the song over at its end, as always).
    public static func preparesItself(repeatOne: Bool, inSync: Bool, stopsAfterThisSong: Bool) -> Bool {
        repeatOne && !inSync && !stopsAfterThisSong
    }

    /// The pair is a song followed by itself.
    public static func isRepeat(_ currentID: String, _ nextID: String) -> Bool { currentID == nextID }

    /// Whether the engine goes into the song's own start like into a next song: with Flow for the pair (`flowForPair`),
    /// or with a crossfade (Settings › Transitions: one of a second or more). Whether it then crossfades or goes in
    /// without a gap (a song too short for the crossfade) is decided as for a next song.
    public static func goesIntoItself(flowForPair: Bool, crossfadeSeconds: Double) -> Bool {
        flowForPair || TransitionMode(flow: false, crossfadeSeconds: crossfadeSeconds) != .none
    }

    /// The song coming in, as the log names it: "Song → Song (repeat)" when it is the same one.
    public static func incoming(_ title: String, repeat: Bool) -> String {
        `repeat` ? title + " (repeat)" : title
    }

    /// Repeat One's song ended again this soon after it was started over (`gap`): the next song plays.
    public static func endedAtOnce(repeatedAt: Date?, now: Date) -> Bool {
        repeatedAt.map { now.timeIntervalSince($0) < gap } ?? false
    }
}
