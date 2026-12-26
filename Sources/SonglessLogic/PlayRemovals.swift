import Foundation

/// Plays taken out of the statistics on purpose, so neither the hub nor a History that still has the song brings them
/// back: single ones (Remove from History) and everything up to a moment (Clear › History and Statistics). Saved beside
/// the play log (`play-log-removed.json`, times as Unix seconds) and passed on through the hub.
/// Port: windows/src/OpenMusic.Core/Library/PlayRemovals.cs, with the same cases (Fixtures/play-removals.json).
///
/// Each play has a version: when it played, or when it was put back (`PlayRecord.restored`). It counts only when that is
/// later than every removal of it.
public struct PlayRemovals: Codable, Hashable, Sendable {
    public struct Removal: Codable, Hashable, Sendable {
        /// The song's id (`<provider>:<id>`), when it played and when the play was removed.
        public var song: String
        public var at: Int64
        public var removed: Int64
        /// On the hub already.
        public var synced: Bool?

        /// The play's id, the same on every device.
        public var id: String { "\(song)@\(at)" }

        public init(song: String, at: Int64, removed: Int64, synced: Bool? = nil) {
            self.song = song
            self.at = at
            self.removed = removed
            self.synced = synced
        }
    }

    public private(set) var removed: [Removal] = []
    /// Every play with a version up to this is gone.
    public private(set) var cleared: Int64?
    public private(set) var clearedSynced: Bool?

    /// A clock that is ahead by more than this (seconds) doesn't count.
    static let slack: Int64 = 60

    /// Removals are kept this long (seconds): History could still hold the song.
    static let keepFor: Int64 = 366 * 86_400

    public init() {}

    public var isEmpty: Bool { removed.isEmpty && cleared == nil }

    /// Whether a play counts.
    public func accepts(song: String, at: Int64, version: Int64) -> Bool {
        if let cleared, version <= cleared { return false }
        return !removed.contains { $0.song == song && abs($0.at - at) < Int64(PlayRecord.samePlayWindow) && $0.removed >= version }
    }

    public func accepts(_ play: PlayRecord) -> Bool { accepts(song: play.track.id, at: play.second, version: play.version) }

    /// The plays that count, of a whole log.
    public func accepted(_ plays: [PlayRecord]) -> [PlayRecord] {
        guard !isEmpty else { return plays }
        let songs = Dictionary(grouping: removed, by: \.song)
        return plays.filter { play in
            let version = play.version
            if let cleared, version <= cleared { return false }
            guard let gone = songs[play.track.id] else { return true }
            return !gone.contains { abs($0.at - play.second) < Int64(PlayRecord.samePlayWindow) && $0.removed >= version }
        }
    }

    // MARK: Here

    /// `plays` were removed here.
    public mutating func remove(_ plays: [PlayRecord], now: Date = Date()) {
        for play in plays { note(Removal(song: play.track.id, at: play.second, removed: max(Self.seconds(now), play.version))) }
        trim(now: now)
    }

    /// Everything was cleared here; `plays` is what was in the log.
    public mutating func clear(_ plays: [PlayRecord], now: Date = Date()) {
        let seconds = Self.seconds(now)
        // A play just put back is a second ahead. One dated far ahead (a wrong clock) goes on its own, so the plays to
        // come aren't taken for old ones.
        let before = plays.map(\.version).filter { $0 <= seconds + Self.slack }.max().map { max($0, seconds) } ?? seconds
        cleared = max(cleared ?? 0, before)
        clearedSynced = nil
        removed.removeAll { $0.removed <= before }
        remove(plays.filter { $0.version > before }, now: now)
    }

    /// `play` put back (Undo, a restored backup): its version is later than its removal. Unchanged when it wasn't removed.
    public func restoring(_ play: PlayRecord, now: Date = Date()) -> PlayRecord {
        guard !accepts(play) else { return play }
        let gone = removed.filter { $0.song == play.track.id && abs($0.at - play.second) < Int64(PlayRecord.samePlayWindow) }.map(\.removed)
        let last = max(cleared ?? 0, gone.max() ?? 0)
        var play = play
        play.restored = Date(timeIntervalSince1970: TimeInterval(max(Self.seconds(now), last + 1)))
        play.synced = nil
        return play
    }

    // MARK: From the hub

    /// Another device removed the play `id` (`<song>@<unix seconds>`) at `time`. Returns the plays of `log` that go: the
    /// same play can have another id here (heard a few seconds apart), and then that one's removal is passed on too.
    public mutating func applyRemoval(id: String, at time: Int64, log: [PlayRecord], now: Date = Date()) -> [PlayRecord] {
        guard let (song, at) = Self.parse(id) else { return [] }
        note(Removal(song: song, at: at, removed: time, synced: true))
        let gone = log.filter { $0.track.id == song && abs($0.second - at) < Int64(PlayRecord.samePlayWindow) && $0.version <= time }
        for play in gone where play.id != id { note(Removal(song: song, at: play.second, removed: time)) }
        trim(now: now)
        return gone
    }

    /// Another device cleared everything up to `before`. Returns the plays of `log` that go.
    public mutating func applyClear(before: Int64, log: [PlayRecord], now: Date = Date()) -> [PlayRecord] {
        // A clock that is ahead there must not swallow the plays to come here.
        let limit = min(before, Self.seconds(now) + Self.slack)
        guard limit > (cleared ?? 0) else { return [] }
        cleared = limit
        clearedSynced = true
        removed.removeAll { $0.removed <= limit }
        let gone = log.filter { $0.version <= before }
        // Plays already here with a time ahead are that clock's: they go one by one.
        for play in gone where play.version > limit { note(Removal(song: play.track.id, at: play.second, removed: play.version)) }
        return gone
    }

    // MARK: To the hub

    /// Removals the hub hasn't got, the oldest first.
    public var unsynced: [Removal] { removed.filter { $0.synced != true } }
    /// The clear the hub hasn't got.
    public var unsyncedClear: Int64? { clearedSynced == true ? nil : cleared }

    public mutating func markSynced(_ sent: [Removal]) {
        let sent = Set(sent.map { "\($0.id)|\($0.removed)" })
        for i in removed.indices where sent.contains("\(removed[i].id)|\(removed[i].removed)") { removed[i].synced = true }
    }

    public mutating func markClearSynced(_ before: Int64) {
        if cleared == before { clearedSynced = true }
    }

    /// The hub's library was started again: what it hasn't got waits to be sent once more.
    /// - Parameter has: the time (Unix seconds) of the hub's play record with this id, nil when it has none. An older one
    ///   doesn't count: it is the play that was taken out here, or a clear from before the one here.
    public mutating func hubStartedOver(has: (String) -> Int64?) {
        for i in removed.indices where removed[i].synced == true && has(removed[i].id) ?? .min < removed[i].removed { removed[i].synced = nil }
        if clearedSynced == true, let cleared, has(Self.clearedID) ?? .min < cleared { clearedSynced = nil }
    }

    /// The record among the plays that clears the statistics.
    public static let clearedID = "cleared"

    // MARK: Private

    private mutating func note(_ removal: Removal) {
        if let i = removed.firstIndex(where: { $0.id == removal.id }) {
            guard removed[i].removed < removal.removed else {
                if removal.synced == true, removed[i].removed == removal.removed { removed[i].synced = true }
                return
            }
            removed.remove(at: i)
        }
        removed.append(removal)
    }

    private mutating func trim(now: Date) {
        let cutoff = Self.seconds(now) - Self.keepFor
        removed.removeAll { $0.removed < cutoff }
    }

    static func parse(_ id: String) -> (String, Int64)? {
        guard let mark = id.lastIndex(of: "@"), let at = Int64(id[id.index(after: mark)...]), mark > id.startIndex else { return nil }
        return (String(id[..<mark]), at)
    }

    private static func seconds(_ date: Date) -> Int64 { Int64(date.timeIntervalSince1970.rounded(.down)) }
}

extension PlayRecord {
    /// When it played, in whole Unix seconds.
    public var second: Int64 { Int64(at.timeIntervalSince1970.rounded(.down)) }

    /// What the hub and `PlayRemovals` compare, in whole Unix seconds: when it played, or when it was put back.
    public var version: Int64 { restored.map { Int64($0.timeIntervalSince1970.rounded(.down)) } ?? second }
}
