import Foundation

/// The listening session goes with the listener (hub/PROTOCOL.md 9a): a device that doesn't play takes over, paused, what
/// was heard last on another one, so that Play there goes on where it stopped. `HubPlaybackState.playedAt` says when a
/// device was last used for playback. The C# apps have the same rules (SessionFollow in Songless.Hub.Protocol).
public enum HubSessionFollow {
    /// After a pause, the device that was controlled from here stays the one Play goes to for this long.
    public static let holdsMs: Int64 = 5 * 60_000

    /// The device whose paused session goes on here, or nil: while one plays (here or elsewhere), and while nobody was
    /// used later than this device. `playedAt`: when it was last used here; nil when that isn't known.
    public static func source(isPlaying: Bool, playedAt: Int64?, others: [String: HubPlaybackState]) -> String? {
        guard !isPlaying else { return nil }
        var best: String?
        var latest = playedAt ?? 0
        for (id, state) in others where state.track != nil {
            if state.isPlaying { return nil }
            guard let at = state.playedAt else { continue }
            if at < latest { continue }
            if at == latest {
                guard let current = best, id < current else { continue }
            }
            (best, latest) = (id, at)
        }
        return best
    }

    /// Whether a paused device is still shown as the one controlled from here. `since`: when it was last controlled or
    /// picked here.
    public static func holds(_ state: HubPlaybackState, since: Int64, now: Int64) -> Bool {
        state.isPlaying || now - max(since, state.playedAt ?? 0) < holdsMs
    }

    /// Where the window of another device's queue lies in this one's: the place of the song that is current there. Nil
    /// when this queue doesn't hold it as it is, and the window takes its place.
    public static func place(in queue: [String], of window: [String], index: Int) -> Int? {
        guard window.indices.contains(index), queue.count >= window.count else { return nil }
        for at in 0...(queue.count - window.count) where queue[at] == window[0] {
            if queue[at..<(at + window.count)].elementsEqual(window) { return at + index }
        }
        return nil
    }
}

/// When this device was last used for playback: to play, pause, seek, pick a song, or change the queue. What the app does
/// by itself (putting the queue back at launch, taking a session over) doesn't count.
public struct HubSessionClock: Sendable {
    /// Hub time (Unix ms); nil: not known.
    public private(set) var playedAt: Int64?
    private var song: String?
    private var queue = ""
    private var positionMs: Int64 = 0

    public init(playedAt: Int64? = nil) { self.playedAt = playedAt }

    /// What is loaded now; `queue` names the listener's own songs of it, without those the radio added. True when
    /// `playedAt` moved on.
    @discardableResult
    public mutating func seen(song: String, queue: String, positionMs: Int64, isPlaying: Bool, now: Int64) -> Bool {
        // Put back at launch: the time it was left counts.
        let same = self.song == nil || (self.song == song && self.queue == queue && abs(self.positionMs - positionMs) < 1500)
        // A pause after playing changes the song's name for this.
        (self.song, self.queue, self.positionMs) = (isPlaying ? song + "|" : song, queue, positionMs)
        if same, !isPlaying { return false }
        playedAt = now
        return true
    }

    /// The session of another device goes on here: it was used when that one was.
    public mutating func took(song: String, queue: String, positionMs: Int64, playedAt: Int64) {
        (self.song, self.queue, self.positionMs, self.playedAt) = (song, queue, positionMs, playedAt)
    }

    /// Nothing is loaded. When something was, the listener emptied the queue, which counts too. True when `playedAt`
    /// moved on.
    @discardableResult
    public mutating func cleared(now: Int64) -> Bool {
        let had = song?.isEmpty == false
        (song, queue, positionMs) = ("", "", 0)
        if had { playedAt = now }
        return had
    }
}
