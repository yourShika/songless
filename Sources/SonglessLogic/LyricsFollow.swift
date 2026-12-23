import Foundation

/// How the synced lyrics get to the sung line: they glide where every line on the way is already laid out, and fade over
/// where the way is long. A lazy list only guesses the heights of the lines it hasn't laid out (long ones wrap, some have
/// a translation below them), so a glide to a far line races through dozens of them and ends beside it.
public enum LyricsFollow {
    /// The place moves by at most a second between two looks at it (every half second, at up to twice the tempo): more, or
    /// back, is a jump.
    public static let jumpSeconds: TimeInterval = 1.5
    /// So near, the list glides even to a line it hasn't laid out: tall lines leave no room for the next one.
    public static let nearLines = 2
    public static let fadeOutSeconds: TimeInterval = 0.12
    public static let fadeInSeconds: TimeInterval = 0.25
    /// How often a line gone to at once is put in its place: the first time by guessed heights, then by its own.
    public static let placings = 3

    /// The song went somewhere else (a seek, here or from outside), rather than playing on.
    public static func jumped(from old: TimeInterval, to new: TimeInterval) -> Bool {
        abs(new - old) > jumpSeconds
    }

    /// Whether the list glides to `line`, or fades over.
    /// - Parameters:
    ///   - placed: The line the list was put at last; nil after scrolling by hand.
    ///   - isLaidOut: `line` is on screen or next to it, so its place is known.
    ///   - jumped: The song went somewhere else. Playing on from line to line always glides.
    public static func glides(to line: Int, from placed: Int?, isLaidOut: Bool, jumped: Bool) -> Bool {
        if isLaidOut { return true }
        guard let placed else { return false }
        return !jumped || abs(line - placed) <= nearLines
    }
}
