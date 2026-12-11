import Foundation
import Observation

/// Where Flow's transition out of the song that plays is planned, for the progress bar: set by the engine once it has
/// planned the transition into the next song, cleared when that plan is dropped.
@MainActor
@Observable
public final class FlowMarker {
    public static let shared = FlowMarker()

    /// The song the transition leaves, and its start and end in that song's time.
    public private(set) var trackID: String?
    public private(set) var start: TimeInterval = 0
    public private(set) var end: TimeInterval = 0

    public func set(trackID: String, start: TimeInterval, end: TimeInterval) {
        guard self.trackID != trackID || abs(self.start - start) > 0.01 || abs(self.end - end) > 0.01 else { return }
        self.trackID = trackID
        self.start = start
        self.end = end
    }

    public func clear() {
        if trackID != nil { trackID = nil }
    }

    /// The planned transition of `trackID`, if any.
    public func range(for trackID: String?) -> ClosedRange<TimeInterval>? {
        guard let trackID, trackID == self.trackID, end >= start else { return nil }
        return start...end
    }
}
