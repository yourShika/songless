import Foundation

/// When a Siri action that starts music may end. iOS puts the app to sleep soon after it, unless a song sounds by then, so
/// the action waits for that. A player that is quiet because the song from before is still paused isn't done yet.
public struct SoundWait: Sendable {
    public enum Sound: Sendable {
        case plays, loads
        /// Paused, stopped, over or failed.
        case quiet
    }

    /// Siri gives up on an action that takes much longer.
    public static let limit: TimeInterval = 15
    /// How long a quiet player may take to begin.
    public static let grace: TimeInterval = 2

    private var loaded = false

    public init() {}

    /// Asked again and again; `seconds` is the time since the start.
    public mutating func isOver(_ sound: Sound, after seconds: TimeInterval) -> Bool {
        switch sound {
        case .plays: return true
        case .loads:
            loaded = true
            return seconds >= Self.limit
        case .quiet: return loaded || seconds >= Self.grace
        }
    }
}
