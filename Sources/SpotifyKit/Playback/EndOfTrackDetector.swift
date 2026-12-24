import Foundation
import OpenMusicCore

public enum RemotePlayerState: String, Sendable, Hashable {
    case playing, paused, stopped
}

/// One reading of a remote Spotify player (Spotify.app or a Connect device).
public struct RemoteSample: Sendable, Hashable {
    public var state: RemotePlayerState
    /// `spotify:track:<id>` of what the player has loaded, nil when nothing is.
    public var trackURI: String?
    /// Seconds into the track.
    public var position: TimeInterval
    /// Track length in seconds, when known.
    public var duration: TimeInterval?
    /// Monotonic seconds when the sample was taken.
    public var timestamp: TimeInterval
    /// Repeat is on in Spotify itself.
    public var repeats = false

    public init(state: RemotePlayerState, trackURI: String?, position: TimeInterval, duration: TimeInterval?, timestamp: TimeInterval) {
        self.state = state
        self.trackURI = trackURI
        self.position = position
        self.duration = duration
        self.timestamp = timestamp
    }
}

/// Decides, from successive samples, whether the track OpenMusic asked Spotify to play is still playing,
/// was paused, ended on its own, or was replaced by the user.
///
/// Spotify keeps going after our track ends (into its own queue or autoplay) or stops, so "the end" shows up as:
/// the loaded track changes, or the player stops/pauses back at 0, or the position jumps back (repeat-one),
/// in each case right after a sample that put us near the end of our track. A song that starts over, or another one at its
/// start, counts for up to `startWindow` seconds before the end: Spotify's own crossfade (12 s at most) begins that early,
/// and its answers can lag a few seconds behind.
public struct EndOfTrackDetector: Sendable {
    public enum Verdict: Sendable, Hashable {
        /// Our track hasn't shown up yet (Spotify is still switching).
        case waiting
        case playing
        /// Paused or stopped partway through, by us or the user.
        case paused
        /// Our track played to its end.
        case finished
        /// Something else is playing that didn't follow on from the end of our track.
        case replaced
    }

    public private(set) var expectedURI: String
    public let expectedDuration: TimeInterval?
    /// How close (seconds) the projected position must be to the end for a change to count as "finished".
    public let endWindow: TimeInterval
    static let startWindow: TimeInterval = 15
    public private(set) var hasStarted = false
    public private(set) var last: RemoteSample?
    private var moved: (to: TimeInterval, at: TimeInterval)?
    /// Where it was before the listener went elsewhere, until Spotify tells the new place.
    private var left: [RemoteSample] = []

    public init(expectedURI: String, expectedDuration: TimeInterval?, endWindow: TimeInterval = 2.5) {
        self.expectedURI = expectedURI
        self.expectedDuration = expectedDuration
        self.endWindow = endWindow
    }

    /// The listener went to another place in the song: going back isn't the song starting over.
    public mutating func move(to position: TimeInterval, at time: TimeInterval) {
        if let last { left.append(last) }
        moved = (position, time)
        last?.position = position
        last?.timestamp = time
    }

    private func isWhereMoved(_ sample: RemoteSample) -> Bool {
        guard let moved else { return false }
        let since = sample.timestamp - moved.at
        return since >= 0 && since < 12 && sample.position >= moved.to - 2 && sample.position <= moved.to + since + 2
    }

    /// Spotify's answers lag: right after the listener went elsewhere it tells the place before that once more. From the
    /// song's first seconds to its last ones that looked like the song starting over. Once its answers must be newer, only
    /// playing on from there counts: the seek is still on its way, or was refused.
    private func isWhereLeft(_ sample: RemoteSample) -> Bool {
        left.contains {
            let played = $0.state == .playing ? max(0, sample.timestamp - $0.timestamp) : 0
            return sample.state == $0.state && sample.position >= $0.position + (isLate(sample) ? played : 0) - 2
                && sample.position <= $0.position + played + 2
        }
    }

    /// Long enough after the listener went elsewhere that Spotify no longer tells the place before that.
    private func isLate(_ sample: RemoteSample) -> Bool {
        guard let moved else { return true }
        return sample.timestamp - moved.at >= RemotePosition.patience
    }

    /// The song ended where the listener left it, before Spotify got the seek.
    private func endedBeforeMoving(_ sample: RemoteSample) -> Bool {
        guard let moved, sample.timestamp - moved.at < 12 else { return false }
        let window = sample.state == .playing && sample.position < Self.startWindow ? Self.startWindow : endWindow
        return left.contains {
            $0.state == .playing && Self.isNearEnd(last: $0, now: sample.timestamp, fallbackDuration: expectedDuration, window: window)
        }
    }

    public mutating func ingest(_ sample: RemoteSample) -> Verdict {
        guard hasStarted, let last else {
            if sample.trackURI == expectedURI {
                hasStarted = true
                self.last = sample
                return sample.state == .playing ? .playing : .paused
            }
            // Track relinking: Spotify may play an equivalent track with another id in the listener's market.
            if let uri = sample.trackURI, sample.state == .playing, sample.position < 10,
               let expected = expectedDuration, let actual = sample.duration, abs(expected - actual) <= 2 {
                expectedURI = uri
                hasStarted = true
                self.last = sample
                return .playing
            }
            return .waiting
        }
        if sample.trackURI == expectedURI {
            if isWhereMoved(sample) || !isWhereLeft(sample) {
                left = []
            } else {
                if isLate(sample) { self.last = sample }
                return sample.state == .playing ? .playing : .paused
            }
        }
        defer { self.last = sample }

        let wasNearEnd = Self.isNearEnd(last: last, now: sample.timestamp, fallbackDuration: expectedDuration, window: endWindow)
        let startsNearEnd = sample.state == .playing && sample.position < Self.startWindow && !isWhereMoved(sample)
            && Self.isNearEnd(last: last, now: sample.timestamp, fallbackDuration: expectedDuration, window: Self.startWindow)
        guard sample.trackURI == expectedURI else {
            return wasNearEnd || startsNearEnd || endedBeforeMoving(sample) ? .finished : .replaced
        }
        switch sample.state {
        case .stopped:
            return wasNearEnd ? .finished : .paused
        case .paused:
            // Spotify rewinds to 0 and pauses when nothing follows. It can also stand at the very end.
            // Paused anywhere else is a real pause.
            if wasNearEnd, sample.position < 1 || sample.position >= (last.duration ?? expectedDuration ?? .infinity) - 0.3 { return .finished }
            return .paused
        case .playing:
            // Jumped back to the start at the end: Spotify repeats it.
            if startsNearEnd, sample.position + Self.startWindow < last.position { return .finished }
            return .playing
        }
    }

    /// Where `last` projects the playhead to be at `now`, compared against the end of the track.
    static func isNearEnd(last: RemoteSample, now: TimeInterval, fallbackDuration: TimeInterval?, window: TimeInterval) -> Bool {
        guard let duration = last.duration ?? fallbackDuration, duration > 0 else { return false }
        let elapsed = last.state == .playing ? max(0, now - last.timestamp) : 0
        return duration - (last.position + elapsed) <= window
    }

    /// Seconds until the next sample: `base` normally, faster near the end so Spotify's next track is cut quickly.
    public static func nextPollInterval(position: TimeInterval, duration: TimeInterval?, base: TimeInterval) -> TimeInterval {
        guard let duration, duration > 0 else { return base }
        let remaining = duration - position
        if remaining <= 1.5 { return 0.25 }
        // Land a sample shortly before the end instead of overshooting it by a whole interval.
        if remaining - base < 1.0 { return max(0.25, remaining - 1.0) }
        return base
    }
}
