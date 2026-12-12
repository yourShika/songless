import Foundation

/// What happens between two songs, as one choice (Settings › Transitions). It isn't saved itself: it's read from, and
/// writes, the two settings that were always there (`playback.flow`, `playback.crossfadeSeconds`), so older versions,
/// backups and the other app keep understanding them.
public enum TransitionMode: String, CaseIterable, Hashable, Sendable {
    case none, crossfade, flow

    /// The crossfade's length when it's picked for the first time.
    public static let defaultCrossfade: Double = 6

    /// Flow takes the crossfade's place while it's on; a crossfade under a second is none.
    public init(flow: Bool, crossfadeSeconds: Double) {
        self = flow ? .flow : crossfadeSeconds >= 1 ? .crossfade : .none
    }

    /// The two settings once this is picked. `crossfadeSeconds` is the one set now, `last` the one used before it was
    /// turned off (0: never).
    public func settings(crossfadeSeconds: Double, last: Double) -> (flow: Bool, crossfadeSeconds: Double) {
        switch self {
        case .none: (false, 0)
        case .crossfade: (false, crossfadeSeconds >= 1 ? crossfadeSeconds : last >= 1 ? last : Self.defaultCrossfade)
        // The crossfade's length stays for when Flow is turned off again.
        case .flow: (true, crossfadeSeconds)
        }
    }
}
