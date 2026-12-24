import Foundation

/// The short fade over a song's last seconds that Flow falls back to (`FlowPlanner.fallbackFade`) begins at one moment, settled
/// once. Worked out anew on every tick it stayed 0.3 s away for ever: the countdown stood at 0:01 and nothing came.
/// C#: `_flowFallbackStart` in windows/src/OpenMusic.App/Services/MediaPlaybackEngine.Flow.cs.
public struct FlowFallback: Sendable, Equatable {
    private enum State: Sendable, Equatable {
        case open, settled(TimeInterval), over
    }

    private var state = State.open

    public init() {}

    /// It was missed: no transition goes from this song into the next any more.
    public var isOver: Bool { state == .over }

    /// The earliest moment it may begin at, now that `earliest` would be possible; nil when it was missed. Settled as soon
    /// as the next song is open (`isNextOpen`): before that it can't begin, and isn't shown.
    public mutating func earliest(_ earliest: TimeInterval, isNextOpen: Bool) -> TimeInterval? {
        switch state {
        case .over: return nil
        case .settled(let start): return start
        case .open:
            if isNextOpen { state = .settled(earliest) }
            return earliest
        }
    }

    /// The moment went by without it.
    public mutating func miss() { state = .over }

    /// Another pair, a seek, another tempo.
    public mutating func reset() { state = .open }

    /// A transition with a plan of its own is there instead; one that was missed stays missed.
    public mutating func isNotNeeded() {
        if case .settled = state { state = .open }
    }

    /// Later than this after its start, a transition that hasn't begun is missed.
    public static let missedAfter: TimeInterval = 0.25
    /// The next song has to be open by this long before the start (seconds of listening).
    public static let opensBefore: TimeInterval = 2.5

    /// Whether a planned transition is marked on the progress bar and counted down to: only one that can still come. The next
    /// song is being opened or open (`isNextComing`), open when the start is close, and open for the short fade.
    public static func isShown(startsIn seconds: TimeInterval, isNextComing: Bool, isNextOpen: Bool, isFallback: Bool) -> Bool {
        isNextOpen || isNextComing && !isFallback && seconds >= opensBefore
    }
}
