import Foundation
import Observation

/// Flow's transition as there is to show of it (`FlowMark`): for the progress bar, the player's line, the queue. Set by the
/// engine as soon as it knows where the transition into the next song will be (and moved when the plan changes), begun once
/// both songs play, cleared when it is over, when that pair of songs no longer follows (another next song, a skip) or when
/// it can't happen any more. What shows it is told only of a change there is to see.
@MainActor
@Observable
public final class FlowMarker {
    public static let shared = FlowMarker()

    public private(set) var mark: FlowMark?

    public func set(_ new: FlowMark) {
        guard !new.looksLike(mark) else { return }
        mark = new
    }

    public func clear() {
        if mark != nil { mark = nil }
    }

    /// The stretch to mark on `trackID`'s progress bar, if any (`FlowMark.range`).
    public func range(for trackID: String?) -> ClosedRange<TimeInterval>? { mark?.range(for: trackID) }
}
