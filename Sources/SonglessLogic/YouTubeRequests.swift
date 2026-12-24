import Foundation

/// What Songless asks YouTube for that no song needs to play.
public enum YouTubeExtra: Sendable {
    /// Searches and video lookups for a song's Canvas.
    case canvas
    /// The beats of songs that are only on screen in a list.
    case listBeats
    /// Searches for what the listener's own files are (`OwnMatching`).
    case ownSongs
}

/// Counts the requests to YouTube and keeps the extras small (Windows: `YouTubeRequests`). YouTube answers a network that
/// asks a lot with "Sign in to confirm you're not a bot" (`YouTubeBotCheck`), and then songs don't play: a Canvas or the
/// tempo in a list is never worth that. Each extra has a budget, and none may ask while much is asked anyway or YouTube
/// refused lately. What a song needs to play is never held back here.
public enum YouTubeRequests {
    private static let short: TimeInterval = 10 * 60
    private static let long: TimeInterval = 3600
    /// Extras per ten minutes and per hour, each kind on its own; Canvas and the own songs have one budget together.
    public static let extrasShort = 12
    public static let extrasLong = 40
    /// What the own songs take of theirs at most, so that a Canvas stays possible.
    public static let ownSongsShort = 8
    public static let ownSongsLong = 25
    /// So many requests of any kind in ten minutes leave no room for extras.
    public static let busyShort = 60

    private static let lock = NSLock()
    nonisolated(unsafe) private static var sent: [(at: Date, what: String)] = []
    nonisolated(unsafe) private static var extras: [(at: Date, kind: YouTubeExtra)] = []
    nonisolated(unsafe) private static var logged: Date?
    nonisolated(unsafe) private static var nextDownload: Date?

    /// A request goes out; `what` is its endpoint (player, search, browse, next …). Every ten minutes with requests the log
    /// gets their number.
    public static func note(_ what: String) {
        let now = YouTubeBotCheck.now()
        var line: String?
        lock.lock()
        sent.removeAll { now.timeIntervalSince($0.at) >= long || $0.at > now }
        if let last = logged, last <= now {
            if now.timeIntervalSince(last) >= short {
                if !sent.isEmpty { line = text(now) }
                logged = now
            }
        } else {
            logged = now
        }
        sent.append((now, what))
        lock.unlock()
        if let line { diag("youtube", line) }
    }

    /// Whether an extra may ask YouTube once now; takes it from the budget.
    public static func tryExtra(_ kind: YouTubeExtra) -> Bool {
        guard !YouTubeBotCheck.isPaused, !YouTubeBotCheck.extrasAreResting else { return false }
        let now = YouTubeBotCheck.now()
        lock.lock(); defer { lock.unlock() }
        sent.removeAll { now.timeIntervalSince($0.at) >= long || $0.at > now }
        extras.removeAll { now.timeIntervalSince($0.at) >= long || $0.at > now }
        guard sent.count(where: { now.timeIntervalSince($0.at) < short }) < busyShort else { return false }
        func hasRoom(_ most: Int, _ mostLong: Int, _ counts: (YouTubeExtra) -> Bool) -> Bool {
            let asked = extras.filter { counts($0.kind) }
            return asked.count < mostLong && asked.count(where: { now.timeIntervalSince($0.at) < short }) < most
        }
        guard hasRoom(extrasShort, extrasLong, { ($0 == .listBeats) == (kind == .listBeats) }),
              kind != .ownSongs || hasRoom(ownSongsShort, ownSongsLong, { $0 == .ownSongs }) else { return false }
        extras.append((now, kind))
        return true
    }

    /// Between two downloads that ask YouTube for their song: an album a little slower is still an album, and a long row of
    /// requests as fast as they go is what brings the bot check.
    public static let downloadGap: TimeInterval = 6

    /// How long this download has to wait for its turn; the turn is taken.
    public static func takeDownloadTurn() -> TimeInterval {
        let now = YouTubeBotCheck.now()
        lock.lock(); defer { lock.unlock() }
        // A clock set back never makes a download wait long.
        if let next = nextDownload, next > now.addingTimeInterval(downloadGap * 4) { nextDownload = nil }
        let turn = max(nextDownload ?? now, now)
        nextDownload = turn.addingTimeInterval(downloadGap)
        return turn.timeIntervalSince(now)
    }

    /// "34 requests in 10 min (player 12, search 8 …), 120 in an hour".
    public static var summary: String {
        lock.lock(); defer { lock.unlock() }
        return text(YouTubeBotCheck.now())
    }

    private static func text(_ now: Date) -> String {
        let recent = sent.filter { now.timeIntervalSince($0.at) < short }
        let counts = Dictionary(grouping: recent, by: \.what).mapValues(\.count)
            .sorted { $0.value != $1.value ? $0.value > $1.value : $0.key < $1.key }
        let kinds = counts.map { "\($0.key) \($0.value)" }.joined(separator: ", ")
        let hour = sent.count(where: { now.timeIntervalSince($0.at) < long })
        return "\(recent.count) requests in 10 min\(kinds.isEmpty ? "" : " (\(kinds))"), \(hour) in an hour"
    }

    /// Tests: nothing asked yet.
    static func reset() {
        lock.lock(); defer { lock.unlock() }
        sent = []; extras = []; logged = nil; nextDownload = nil
    }
}
