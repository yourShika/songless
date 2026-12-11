import Foundation

/// YouTube answered "Sign in to confirm you're not a bot": it refuses this network for a while, and every further
/// request makes it worse. Whatever can wait (downloads, Canvas lookups, Flow measuring, the next song looked up ahead)
/// checks `isPaused` or runs as `background` work and stays quiet until the pause is over. A fresh visitor id is tried
/// at most once per `pause` (`mayRefreshVisitor`).
public enum YouTubeBotCheck {
    public static let pause: TimeInterval = 30 * 60
    private static let lock = NSLock()
    nonisolated(unsafe) private static var until: Date?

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
        playerRefused = Date()
    }

    /// Whether the player should leave YouTube alone for now and play stand-ins.
    public static var skipsPlayer: Bool {
        lock.lock(); defer { lock.unlock() }
        guard standInsPlay, let playerRefused else { return false }
        return Date().timeIntervalSince(playerRefused) < playerSkip
    }

    // MARK: One try at a time while paused

    /// Marks a failure Songless made up without asking YouTube (the pause is running).
    public static let quietMarker = "not asked again"
    /// While the pause runs, YouTube's player is asked for one song at most every `probeInterval`; every other lookup
    /// fails at once without a request. The first answer ends the pause.
    public static let probeInterval: TimeInterval = 3 * 60
    nonisolated(unsafe) private static var lastProbe: Date?

    /// Whether a lookup may ask YouTube's player now: always outside the pause, once per `probeInterval` in it, and
    /// then only for a song the listener plays (`userInitiated`): background work never takes the one try.
    public static func mayAskPlayer(userInitiated: Bool = true) -> Bool {
        lock.lock(); defer { lock.unlock() }
        guard let until, Date() < until else { return true }
        guard userInitiated else { return false }
        if let lastProbe, Date().timeIntervalSince(lastProbe) < probeInterval { return false }
        lastProbe = Date()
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
        if let lastVisitorRefresh, Date().timeIntervalSince(lastVisitorRefresh) < pause { return false }
        lastVisitorRefresh = Date()
        return true
    }

    /// YouTube's player answered: the pause (if any) is over.
    public static func noteAnswered() {
        lock.lock()
        let wasPaused = until.map { $0 > Date() } ?? false
        until = nil
        playerRefused = nil
        lastProbe = nil
        lock.unlock()
        if wasPaused { diag("youtube", "YouTube answers again: the bot-check pause is over") }
    }

    /// When the pause ends, if one is running.
    public static var pausedUntil: Date? {
        lock.lock(); defer { lock.unlock() }
        return until.flatMap { $0 > Date() ? $0 : nil }
    }
}
