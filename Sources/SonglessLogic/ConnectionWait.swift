import Foundation

/// What the player does while nothing can be fetched: how long it waits between tries, and which queued song can play
/// meanwhile.
public enum ConnectionWait {
    /// The phone has a network but the song couldn't be reached: the same song is tried again after these many seconds,
    /// then it counts as failed.
    public static let retries: [TimeInterval] = [3, 8, 20, 45]
    /// The queue ran out and Autoplay's songs couldn't be fetched: asked again after these many seconds.
    public static let autoplayRetries: [TimeInterval] = [3, 8]
    /// After the network is back it gets this long to settle before the song loads.
    public static let settle: TimeInterval = 1
    /// Without a network for longer than this, the song is paused where it stands.
    public static let limit: TimeInterval = 30 * 60
    /// The queue is over and there is no network to fetch Autoplay's songs: playback ends after this long. Short, so
    /// music doesn't start by itself long after it ended.
    public static let autoplayLimit: TimeInterval = 90
    /// A song that failed because of the connection must play this far past that place before its tries start anew: a
    /// stream that always breaks at the same spot plays a moment each time.
    public static let proof: TimeInterval = 15
    /// This many songs in a row that the connection stopped, and the player gives up (the first one had its tries).
    public static let maxSongs = 3

    /// The next entry after `index` that plays without a connection, wrapping around with Repeat All. Never `index`.
    public static func next(after index: Int, count: Int, wrapping: Bool, plays: (Int) -> Bool) -> Int? {
        guard count > 0 else { return nil }
        if let later = (index + 1..<max(index + 1, count)).first(where: plays) { return later }
        return wrapping ? (0..<max(0, min(index, count))).first(where: plays) : nil
    }
}

/// iOS suspends an app in the background that makes no sound, and then nothing is tried again and no song that was still
/// loading starts. Silence fills those gaps.
public enum SilentGap {
    public enum Silence: Sendable { case off, now, soon }

    /// How long a song that loads or buffers may stay quiet before silence plays (`soon`): most start sooner.
    public static let patience: TimeInterval = 3

    /// - Parameters:
    ///   - wantsSound: the listener wants music from this phone, and no call or other app has the sound.
    ///   - soundPlays: the song can be heard.
    ///   - waits: for the connection, or for Autoplay's songs after the last one ended.
    ///   - running: silence plays already. It goes on until the song does, over every try in between.
    public static func silence(wantsSound: Bool, soundPlays: Bool, waits: Bool, inBackground: Bool, running: Bool) -> Silence {
        guard wantsSound, !soundPlays else { return .off }
        if waits || running { return .now }
        return inBackground ? .soon : .off
    }
}

/// Recognizes a failure that was the connection's fault and not the song's. The services' errors only carry the
/// system's words for it ("The Internet connection appears to be offline.", in the phone's language), sometimes joined
/// with others; those words are remembered here where the error is first caught, with its code still at hand.
public enum ConnectionErrors {
    private static let lock = NSLock()
    nonisolated(unsafe) private static var words: [String] = []

    /// NSURLErrorDomain: timed out, host not found or not reachable, connection lost, DNS, offline, roaming off, a call
    /// is using the connection, no mobile data for the app, secure connection failed.
    private static let codes: Set<Int> = [-1001, -1003, -1004, -1005, -1006, -1009, -1018, -1019, -1020, -1200]

    /// True when `error`, or one it wraps, says the connection failed.
    public static func isConnection(_ error: any Error) -> Bool { cause(of: error) != nil }

    /// The connection error itself: `error`, or the one it wraps.
    private static func cause(of error: any Error) -> NSError? {
        var next: NSError? = error as NSError
        for _ in 0..<5 {
            guard let e = next else { return nil }
            if e.domain == "NSURLErrorDomain" { return codes.contains(e.code) ? e : nil }
            next = e.userInfo[NSUnderlyingErrorKey] as? NSError
        }
        return nil
    }

    /// Remembers the words of a connection error. Others are ignored, and so are the words of an error around it: those
    /// ("The operation could not be completed") are the same for a song that can't play.
    public static func note(_ error: any Error) {
        guard let text = cause(of: error)?.localizedDescription else { return }
        guard text.count > 8 else { return }
        lock.lock()
        defer { lock.unlock() }
        guard !words.contains(text) else { return }
        words.append(text)
        if words.count > 40 { words.removeFirst() }
    }

    /// True when `message` holds the words of a connection error seen before.
    public static func explains(_ message: String) -> Bool {
        lock.lock()
        defer { lock.unlock() }
        return words.contains { message.contains($0) }
    }
}
