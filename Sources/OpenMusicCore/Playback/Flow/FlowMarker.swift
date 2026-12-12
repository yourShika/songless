import Foundation
import Observation

/// Where Flow's transition out of the song that plays is planned, for the progress bar: set by the engine as soon as it
/// knows where the transition into the next song will be (and moved when the plan changes), cleared as soon as that
/// pair of songs no longer follows (another next song, Repeat One, a skip) or the transition can't happen any more.
@MainActor
@Observable
public final class FlowMarker {
    public static let shared = FlowMarker()

    /// The song the transition leaves, the song it goes into, and its start and end in the first song's time.
    public private(set) var trackID: String?
    public private(set) var nextID: String?
    public private(set) var start: TimeInterval = 0
    public private(set) var end: TimeInterval = 0

    public func set(trackID: String, nextID: String, start: TimeInterval, end: TimeInterval) {
        guard self.trackID != trackID || self.nextID != nextID || abs(self.start - start) > 0.01 || abs(self.end - end) > 0.01 else { return }
        self.trackID = trackID
        self.nextID = nextID
        self.start = start
        self.end = end
    }

    public func clear() {
        if trackID != nil {
            trackID = nil
            nextID = nil
        }
    }

    /// The planned transition of `trackID`, if any.
    public func range(for trackID: String?) -> ClosedRange<TimeInterval>? {
        guard let trackID, trackID == self.trackID, end >= start else { return nil }
        return start...end
    }
}
