import Foundation

/// YouTube answered "Sign in to confirm you're not a bot": it refuses this network for a while, and every further
/// request makes it worse. Whatever can wait (downloads, Canvas lookups) checks `isPaused` and stays quiet until
/// the pause is over.
public enum YouTubeBotCheck {
    public static let pause: TimeInterval = 30 * 60
    private static let lock = NSLock()
    nonisolated(unsafe) private static var until: Date?

    /// Whether `message` is YouTube's bot check.
    public static func isBotCheck(_ message: String) -> Bool {
        message.localizedCaseInsensitiveContains("not a bot")
    }

    /// Starts (or extends) the pause when `message` is the bot check. Returns whether it was.
    @discardableResult
    public static func note(_ message: String) -> Bool {
        guard isBotCheck(message) else { return false }
        lock.lock()
        let started = until.map { $0 < Date() } ?? true
        until = Date().addingTimeInterval(pause)
        lock.unlock()
        if started { diag("youtube", "bot check: Canvas lookups and downloads wait \(Int(pause / 60)) min") }
        return true
    }

    public static var isPaused: Bool {
        lock.lock(); defer { lock.unlock() }
        guard let until else { return false }
        return Date() < until
    }

    /// When the pause ends, if one is running.
    public static var pausedUntil: Date? {
        lock.lock(); defer { lock.unlock() }
        return until.flatMap { $0 > Date() ? $0 : nil }
    }
}
