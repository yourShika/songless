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

    /// The next entry after `index` that plays without a connection, wrapping around with Repeat All. Never `index`.
    public static func next(after index: Int, count: Int, wrapping: Bool, plays: (Int) -> Bool) -> Int? {
        guard count > 0 else { return nil }
        if let later = (index + 1..<max(index + 1, count)).first(where: plays) { return later }
        return wrapping ? (0..<max(0, min(index, count))).first(where: plays) : nil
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
    public static func isConnection(_ error: any Error) -> Bool {
        var next: NSError? = error as NSError
        for _ in 0..<5 {
            guard let e = next else { return false }
            if e.domain == "NSURLErrorDomain" { return codes.contains(e.code) }
            next = e.userInfo[NSUnderlyingErrorKey] as? NSError
        }
        return false
    }

    /// Remembers the words of a connection error. Others are ignored.
    public static func note(_ error: any Error) {
        guard isConnection(error) else { return }
        let text = error.localizedDescription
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
