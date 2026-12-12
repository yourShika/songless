import Foundation

/// Automatic downloads up to a limit: which songs are kept offline, which one is saved next, and which of the songs
/// saved this way go when space is needed. A song the listener downloaded is never touched. Only ids and sizes here;
/// the apps bring the songs and save them. Windows: SmartDownloads.cs, with the same cases in `smart-downloads.json`.
public enum SmartDownloads {
    /// Where the songs come from, as saved in the settings (`downloads.smartSources`).
    public enum Source: String, CaseIterable, Sendable {
        /// What plays next: the queue.
        case next
        /// The songs played most lately.
        case played
        /// The newest liked songs.
        case liked
        /// The most played, liked and newest songs of chosen playlists.
        case playlists

        /// Known ones of a saved list, each once, in their fixed order; all of them when nothing was saved.
        public static func read(_ saved: [String]?) -> [Source] {
            guard let saved else { return allCases }
            return allCases.filter { saved.contains($0.rawValue) }
        }
    }

    /// The limits to choose from, in GB.
    public static let limits = [1, 2, 5, 10, 20, 50]
    public static let defaultLimit = 2
    public static func limit(_ saved: Int?) -> Int { saved.flatMap { limits.contains($0) ? $0 : nil } ?? defaultLimit }

    /// Songs of the queue that count as coming up.
    public static let nextSongs = 25
    /// Longer ones (mixes, radio shows) aren't saved by themselves.
    public static let longest: Double = 1800
    /// This much of the disk stays free.
    public static let reserve: Int64 = 2_000_000_000
    /// Kept free below the limit, since a song's size is only known once it is there.
    static let slack: Int64 = 20_000_000
    /// Between two songs; longer when one has to go for the other, so a full store doesn't keep turning over.
    public static let pace: Double = 120, paceWhenFull: Double = 900
    /// After a bot check YouTube is left alone for longer than the listener's own downloads.
    public static let botRest: Double = 2 * 3600
    /// After Cancel All or Remove All.
    public static let stopRest: Double = 3600

    // MARK: Which songs

    /// The songs played most lately, best first: a play counts half after 30 days, and one play isn't enough.
    public static func heard(_ plays: [(id: String, at: Double)], now: Double, limit: Int = 150) -> [String] {
        var counts: [String: (plays: Int, score: Double)] = [:]
        for play in plays {
            let days = (now - play.at) / 86_400
            guard days >= -1, days <= 180 else { continue }
            let known = counts[play.id] ?? (0, 0)
            counts[play.id] = (known.plays + 1, known.score + pow(0.5, max(0, days) / 30))
        }
        return counts.filter { $0.value.plays > 1 }
            .sorted { $0.value.score != $1.value.score ? $0.value.score > $1.value.score : $0.key < $1.key }
            .prefix(limit).map(\.key)
    }

    /// A playlist's songs in the order they are worth keeping: played, liked and newest take turns. `songs`: as in the
    /// playlist, the newest at its end.
    public static func playlist(_ songs: [String], heard: [String], liked: Set<String>, limit: Int = 100) -> [String] {
        let here = Set(songs), newest = Array(songs.reversed())
        return Array(turns([heard.filter(here.contains), newest.filter(liked.contains), newest]).prefix(limit))
    }

    /// The lists take turns, each song once.
    public static func turns(_ lists: [[String]]) -> [String] {
        var seen: Set<String> = [], all: [String] = []
        for index in 0..<(lists.map(\.count).max() ?? 0) {
            for list in lists where index < list.count && seen.insert(list[index]).inserted { all.append(list[index]) }
        }
        return all
    }

    // MARK: What to do

    public struct Song: Equatable, Sendable {
        public var id: String
        /// Its size, or about its size before it is saved (`estimate`).
        public var bytes: Int64
        public init(id: String, bytes: Int64) { self.id = id; self.bytes = bytes }
    }

    public struct Plan: Equatable, Sendable {
        /// The song to save now.
        public var load: String?
        /// Songs saved by themselves that go first.
        public var remove: [String] = []
        /// Whether something goes for the new song.
        public var isFull = false
        public init(load: String? = nil, remove: [String] = [], isFull: Bool = false) {
            self.load = load
            self.remove = remove
            self.isFull = isFull
        }
    }

    /// About how big a song of this length is (AAC, 128 kbit/s).
    public static func estimate(seconds: Double?) -> Int64 { Int64((seconds ?? 240) * 16_500) }

    /// - Parameters:
    ///   - order: the wanted songs, most wanted first.
    ///   - smart: the songs saved by themselves, oldest first.
    ///   - manual: songs the listener downloaded: there already, and they don't count.
    ///   - held: songs that can't go now (playing, next).
    ///   - limit: what the songs saved by themselves may take.
    ///   - free: what is free on the disk.
    public static func plan(order: [Song], smart: [Song], manual: Set<String>, held: Set<String>, limit: Int64, free: Int64) -> Plan {
        let sizes = Dictionary(smart.map { ($0.id, $0.bytes) }, uniquingKeysWith: { _, last in last })
        let used = smart.reduce(0) { $0 + $1.bytes }
        let room = max(0, min(limit, used + free - reserve))
        var keep: Set<String> = [], sum: Int64 = 0, load: Song?
        for song in order where !manual.contains(song.id) && !keep.contains(song.id) {
            let saved = sizes[song.id]
            guard sum + (saved ?? song.bytes + slack) <= room else { continue }
            sum += saved ?? song.bytes
            keep.insert(song.id)
            if saved == nil, load == nil { load = song }
        }
        // What isn't wanted any more goes first, the oldest before the others; then the least wanted.
        let wanted = Set(order.map(\.id))
        var spare = smart.filter { !wanted.contains($0.id) && !held.contains($0.id) }
        spare += order.reversed().filter { sizes[$0.id] != nil && !keep.contains($0.id) && !held.contains($0.id) }
            .map { Song(id: $0.id, bytes: sizes[$0.id]!) }
        var plan = Plan(), left = used
        func makeRoom(_ bytes: Int64) {
            while left + bytes > room, !spare.isEmpty {
                let song = spare.removeFirst()
                guard !plan.remove.contains(song.id) else { continue }
                plan.remove.append(song.id)
                left -= song.bytes
            }
        }
        makeRoom(0)
        guard let load else { return plan }
        let before = plan
        makeRoom(load.bytes)
        guard left + load.bytes <= room else { return before }
        plan.load = load.id
        plan.isFull = plan.remove.count > before.remove.count
        return plan
    }

    /// The battery allows it: charging, or neither low (under 30 %) nor saving power. Unknown: yes.
    public static func batteryAllows(level: Double?, charging: Bool, saving: Bool) -> Bool {
        charging || (!saving && (level ?? 1) >= 0.3)
    }

    // MARK: What is remembered

    /// What automatic downloads remember on this device (times in Unix seconds). Without it every saved song counts as
    /// the listener's own.
    public struct Record: Codable, Equatable, Sendable {
        /// The songs saved by themselves.
        public var songs: [String] = []
        /// Songs the listener removed: not again by themselves.
        public var declined: [String] = []
        /// Songs that couldn't be saved, and when they may be tried again.
        public var failed: [String: Double] = [:]
        /// When the last one began.
        public var startedAt: Double?
        /// Nothing begins before.
        public var restUntil: Double?

        public init() {}

        public init(from decoder: any Decoder) throws {
            let values = try decoder.container(keyedBy: CodingKeys.self)
            songs = try values.decodeIfPresent([String].self, forKey: .songs) ?? []
            declined = try values.decodeIfPresent([String].self, forKey: .declined) ?? []
            failed = try values.decodeIfPresent([String: Double].self, forKey: .failed) ?? [:]
            startedAt = try values.decodeIfPresent(Double.self, forKey: .startedAt)
            restUntil = try values.decodeIfPresent(Double.self, forKey: .restUntil)
        }

        public mutating func saved(_ id: String) {
            if !songs.contains(id) { songs.append(id) }
            failed[id] = nil
        }

        /// The listener (or Download Liked Songs, Keep Downloaded) wants these: they aren't ours any more. Returns
        /// whether that changed anything.
        @discardableResult
        public mutating func claim(_ ids: some Sequence<String>) -> Bool {
            let ids = Set(ids), before = (songs.count, declined.count)
            songs.removeAll(where: ids.contains)
            declined.removeAll(where: ids.contains)
            return (songs.count, declined.count) != before
        }

        /// The listener removed it.
        public mutating func decline(_ id: String) {
            songs.removeAll { $0 == id }
            declined.removeAll { $0 == id }
            declined.append(id)
            if declined.count > 500 { declined.removeFirst(declined.count - 500) }
        }

        /// Removed to make room: it may come back.
        public mutating func dropped(_ id: String) { songs.removeAll { $0 == id } }

        /// It couldn't be saved: tried again in three days.
        public mutating func fail(_ id: String, now: Double) {
            failed = failed.filter { $0.value > now }
            failed[id] = now + 3 * 86_400
        }

        /// Not to be saved by themselves.
        public func leavesOut(_ id: String, now: Double) -> Bool { declined.contains(id) || (failed[id] ?? 0) > now }

        public mutating func rest(_ seconds: Double, now: Double) { restUntil = max(restUntil ?? 0, now + seconds) }

        /// When the next song may begin.
        public func next(isFull: Bool) -> Double {
            max((startedAt ?? 0) + (isFull ? SmartDownloads.paceWhenFull : SmartDownloads.pace), restUntil ?? 0)
        }
    }
}
