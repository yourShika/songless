import Foundation

/// YouTube answered "Sign in to confirm you're not a bot": it refuses this network for a while, and every further
/// request makes it worse. Whatever can wait (downloads, Canvas lookups, Flow measuring, the next song looked up ahead)
/// checks `isPaused` or runs as `background` work and stays quiet until the pause is over. The first answer ends the
/// pause, but the extras (`YouTubeRequests`) rest for `extrasRest` after the last refusal. A fresh visitor id is tried
/// at most once per `pause` (`mayRefreshVisitor`). The pause outlives the app (`saved`): started again, it doesn't begin
/// by asking a network that was refused a minute ago.
public enum YouTubeBotCheck {
    public static let pause: TimeInterval = 60 * 60
    /// How long Canvas and the beats in lists leave YouTube alone after it refused this network, also when songs play
    /// again: starting everything at once is how the next refusal comes.
    public static let extrasRest: TimeInterval = 2 * 3600
    private static let lock = NSLock()
    nonisolated(unsafe) private static var until: Date?
    nonisolated(unsafe) private static var extrasUntil: Date?
    /// The clock; tests replace it.
    nonisolated(unsafe) static var now: () -> Date = { Date() }

    /// The pause as it is kept across launches. `tries`: refused tries in it.
    public struct Saved: Codable, Sendable, Equatable {
        public var until: Date?
        public var lastAsked: Date?
        public var tries: Int
        public var extrasUntil: Date?
    }

    public static var saved: Saved {
        lock.lock(); defer { lock.unlock() }
        return Saved(until: until, lastAsked: lastAsked, tries: tries, extrasUntil: extrasUntil)
    }

    /// The state changed (called outside the lock): time to save it.
    nonisolated(unsafe) public static var changed: (@Sendable () -> Void)?

    /// Takes up the pause the app was closed in. Times further ahead than a pause can be (the clock was set back) don't
    /// count.
    public static func restore(_ saved: Saved) {
        let now = now()
        lock.lock(); defer { lock.unlock() }
        if let until = saved.until, until > now, until <= now.addingTimeInterval(pause) {
            self.until = until
            lastAsked = saved.lastAsked
            tries = min(max(saved.tries, 0), 10)
        }
        if let extras = saved.extrasUntil, extras > now, extras <= now.addingTimeInterval(extrasRest) { extrasUntil = extras }
    }

    /// Whether Canvas and the beats in lists leave YouTube alone: it refused this network lately.
    public static var extrasAreResting: Bool {
        let now = now()
        lock.lock(); defer { lock.unlock() }
        return extrasUntil.map { now < $0 } ?? false
    }

    /// YouTube asked and a fresh visitor id cleared it: no pause, but a warning, so the extras rest.
    public static func noteWarning() {
        let now = now()
        lock.lock()
        extrasUntil = now.addingTimeInterval(extrasRest)
        lock.unlock()
        changed?()
    }

    /// Tests: no pause, nothing remembered.
    static func reset() {
        lock.lock(); defer { lock.unlock() }
        until = nil; extrasUntil = nil; lastAsked = nil; tries = 0; playerRefused = nil; lastVisitorRefresh = nil
    }

    /// Whether `message` is YouTube's bot check.
    public static func isBotCheck(_ message: String) -> Bool {
        message.localizedCaseInsensitiveContains("not a bot")
    }

    /// Starts (or extends) the pause when `message` is the bot check. Returns whether it was. Songless's own
    /// "not asked" failures (`quietMarker`) count as the bot check but don't extend the pause: no request went out.
    @discardableResult
    public static func note(_ message: String) -> Bool {
        guard isBotCheck(message) else { return false }
        if message.contains(quietMarker) { return true }
        let now = now()
        lock.lock()
        let started = until.map { $0 <= now } ?? true
        until = now.addingTimeInterval(pause)
        extrasUntil = now.addingTimeInterval(extrasRest)
        if started {
            tries = 0
            // The refused request itself: the first try comes a while after it.
            lastAsked = now
        }
        lock.unlock()
        if started {
            diag("youtube", "bot check after \(YouTubeRequests.summary). Songs try again in \(Int(probeInterval / 60)) min, then less and less often; downloads wait \(Int(pause / 60)) min, Canvas and beats in lists \(Int(extrasRest / 3600)) h")
        }
        changed?()
        return true
    }

    public static var isPaused: Bool {
        lock.lock(); defer { lock.unlock() }
        guard let until else { return false }
        return now() < until
    }

    // MARK: Playback

    /// Set by the app while another service can stand in for YouTube (Settings › Playback › Play from SoundCloud Instead): then,
    /// for `playerSkip` after YouTube refused a song's stream with the bot check, songs don't ask YouTube at all and
    /// go straight to their stand-in.
    nonisolated(unsafe) public static var standInsPlay = false
    public static let playerSkip: TimeInterval = 5 * 60
    nonisolated(unsafe) private static var playerRefused: Date?

    /// YouTube refused a song's stream with the bot check (the player's own request, not an echo of its message).
    public static func notePlayerRefusal() {
        lock.lock(); defer { lock.unlock() }
        playerRefused = now()
    }

    /// Whether the player should leave YouTube alone for now and play stand-ins.
    public static var skipsPlayer: Bool {
        lock.lock(); defer { lock.unlock() }
        guard standInsPlay, let playerRefused else { return false }
        return now().timeIntervalSince(playerRefused) < playerSkip
    }

    // MARK: One try at a time while paused

    /// Marks a failure Songless made up without asking YouTube (the pause is running).
    public static let quietMarker = "not asked again"
    /// While the pause runs, YouTube's player is asked for one song at a time, further and further apart: `probeInterval`
    /// after the refusal, then twice as long each time, up to `longestProbeInterval`. Every other lookup fails at once
    /// without a request. The first answer ends the pause.
    public static let probeInterval: TimeInterval = 3 * 60
    public static let longestProbeInterval: TimeInterval = 30 * 60
    nonisolated(unsafe) private static var lastAsked: Date?
    nonisolated(unsafe) private static var tries = 0

    /// Whether a lookup may ask YouTube's player now: always outside the pause, after 3, 6, 12, 24, 30 min in it, and
    /// then only for a song the listener plays (`userInitiated`): background work never takes the one try.
    public static func mayAskPlayer(userInitiated: Bool = true) -> Bool {
        let now = now()
        lock.lock()
        guard let until, now < until else { lock.unlock(); return true }
        let wait = min(probeInterval * pow(2, Double(min(tries, 10))), longestProbeInterval)
        guard userInitiated, lastAsked.map({ now.timeIntervalSince($0) >= wait }) ?? true else { lock.unlock(); return false }
        lastAsked = now
        tries += 1
        lock.unlock()
        changed?()
        return true
    }

    /// Set while background work runs (`$background.withValue(true) { … }`): the next song looked up ahead, Flow
    /// measuring. Its lookups never take the pause's one try, which is the played song's.
    @TaskLocal public static var background: Bool = false

    nonisolated(unsafe) private static var lastVisitorRefresh: Date?

    /// Whether a bot check may be answered with a fresh visitor id (another round of requests) now: once per `pause`.
    /// A visitor id flagged again soon after means the network is, and asking more makes it worse.
    public static func mayRefreshVisitor() -> Bool {
        lock.lock(); defer { lock.unlock() }
        if let lastVisitorRefresh, now().timeIntervalSince(lastVisitorRefresh) < pause { return false }
        lastVisitorRefresh = now()
        return true
    }

    /// YouTube's player answered: the pause (if any) is over. The extras go on resting.
    public static func noteAnswered() {
        lock.lock()
        let wasPaused = until.map { $0 > now() } ?? false
        until = nil
        playerRefused = nil
        lastAsked = nil
        tries = 0
        lock.unlock()
        guard wasPaused else { return }
        diag("youtube", "YouTube answers again: the bot-check pause is over")
        changed?()
    }

    /// When the pause ends, if one is running.
    public static var pausedUntil: Date? {
        lock.lock(); defer { lock.unlock() }
        return until.flatMap { $0 > now() ? $0 : nil }
    }
}
