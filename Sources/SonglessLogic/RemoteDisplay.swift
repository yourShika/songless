import Foundation

/// Where another device's song is, as a view that follows it shows it. What the device reports arrives a moment after a
/// seek was sent: until it does, the place asked for counts, so lyrics don't jump there, back and there again.
public struct RemotePosition: Sendable, Equatable {
    private var asked: TimeInterval?
    private var askedAt = Date.distantPast
    /// How long the place asked for counts without an answer.
    public static let patience: TimeInterval = 3

    public init() {}

    /// A seek was sent.
    public mutating func ask(_ time: TimeInterval, at now: Date = Date()) {
        asked = max(0, time)
        askedAt = now
    }

    /// Another song: what was asked for is over.
    public mutating func forget() { asked = nil }

    /// The place to show: `reported` (the device's position now), or the place asked for until the device is there, moving
    /// on at the device's tempo (`rate`).
    public mutating func time(reported: TimeInterval, isPlaying: Bool, rate: Double = 1, at now: Date = Date()) -> TimeInterval {
        guard let asked else { return reported }
        let waited = max(0, now.timeIntervalSince(askedAt))
        let expected = asked + (isPlaying ? waited * rate : 0)
        if waited >= Self.patience || abs(reported - expected) < 1.2 {
            self.asked = nil
            return reported
        }
        return expected
    }
}

/// The iPhone as a lyrics and Canvas display for another device: what is on screen, and when things happen.
public enum RemoteDisplayRules {
    /// The controls fade this long after the last touch.
    public static let controlsSeconds: TimeInterval = 4
    /// While the device is paused, the screen stays on this long; then Auto-Lock takes over.
    public static let pausedScreenSeconds: TimeInterval = 5 * 60
    /// The next song's lyrics and Canvas are looked up in the last seconds of this one (as Now Playing does), so a song
    /// that is skipped early costs no request.
    public static let lookAheadSeconds: TimeInterval = 30

    public enum Layout: Sendable, Equatable {
        /// Lyrics over the Canvas or the song's colors.
        case lyrics
        /// The Canvas or the cover on the left, lyrics on the right.
        case beside
        /// The Canvas alone.
        case canvas
        /// The cover.
        case cover
    }

    public static func layout(wide: Bool, lyrics: Bool, canvas: Bool) -> Layout {
        if lyrics { return wide ? .beside : .lyrics }
        return canvas ? .canvas : .cover
    }

    /// Whether the next song's lyrics and Canvas may be looked up now. A song whose length isn't known never says so.
    public static func looksAhead(position: TimeInterval, duration: TimeInterval?) -> Bool {
        guard let duration, duration > 0 else { return false }
        return duration - position <= lookAheadSeconds
    }
}
