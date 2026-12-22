/// Finding the entry a `playIndex` or `queueRemove` means. The queue may have moved on since the sender saw it, so the
/// command names the place and the song: the song at that place if it is the one, else the same song nearest to it, else
/// none. The hub's protocol library has the same rule (QueuePlaces).
public enum HubQueuePlaces {
    /// The entry's index in `queue` (song ids), or nil when the song isn't there.
    public static func find(_ queue: [String], index: Int, song: String) -> Int? {
        if queue.indices.contains(index), queue[index] == song { return index }
        var best: Int?
        for (i, id) in queue.enumerated() where id == song {
            if best.map({ abs(i - index) < abs($0 - index) }) ?? true { best = i }
        }
        return best
    }

    /// A list of `count` songs in pieces a `queueNext` or `queueAdd` can carry, in the order to send them: each
    /// `queueNext` goes before the songs of the last one, so its pieces start from the end.
    public static func pieces(_ count: Int, next: Bool, limit: Int = HubProtocol.maxQueueTracks) -> [Range<Int>] {
        let pieces = stride(from: 0, to: count, by: limit).map { $0..<min(count, $0 + limit) }
        return next ? pieces.reversed() : pieces
    }

    /// The part of a queue of `count` songs around `index` that goes along with it: at most `before` songs before it and
    /// `after` after it.
    public static func window(_ count: Int, index: Int, before: Int, after: Int) -> Range<Int> {
        guard count > 0 else { return 0..<0 }
        let index = min(max(0, index), count - 1)
        return max(0, index - before)..<min(count, index + after + 1)
    }
}

/// The entries a `queueRemove` was sent for and that still show, until the other device's queue comes without them. A
/// second tap would find the next copy of the same song (`HubQueuePlaces.find`). The hub's protocol library has the same
/// rule (PendingRemovals).
public struct HubPendingRemovals: Sendable {
    /// The row, its song and how often the song was in the queue then.
    private var rows: [String: (song: String, copies: Int)] = [:]

    public init() {}

    public func contains(_ row: String) -> Bool { rows[row] != nil }

    /// Removes `row` from `queue` (song ids); false when that is under way.
    public mutating func add(_ row: String, song: String, queue: [String]) -> Bool {
        guard rows[row] == nil else { return false }
        rows[row] = (song, queue.count { $0 == song })
        return true
    }

    /// The queue as the device published it: a song with fewer entries than before was removed.
    public mutating func update(_ queue: [String]) {
        rows = rows.filter { _, removal in queue.count { $0 == removal.song } >= removal.copies }
    }

    /// It failed, or the queue never showed it.
    public mutating func drop(_ row: String) { rows[row] = nil }
}

public extension HubPlaybackState {
    /// A song that comes after the current one: what it is and where it is in the device's whole queue.
    struct Upcoming: Hashable, Sendable, Identifiable {
        /// The entry's place in the whole queue; nil from an older app, whose queue can only be looked at.
        public var index: Int?
        /// The place in the published window.
        public var position: Int
        public var track: HubTrack

        public var id: String { "\(index ?? position)|\(track.provider):\(track.id)" }
    }

    /// The published songs after the current one.
    var upcoming: [Upcoming] {
        guard let queue, queue.tracks.indices.contains(queue.index) else { return [] }
        return queue.tracks.indices.dropFirst(queue.index + 1).map { i in
            Upcoming(index: queue.start.map { $0 + i }, position: i, track: queue.tracks[i])
        }
    }

    /// Songs after the published window the device has too.
    var upcomingBeyond: Int {
        guard let queue, let total = queue.total else { return 0 }
        // Without a start (an older app) only a window that isn't cut tells something.
        guard let start = queue.start else { return 0 }
        return max(0, total - start - queue.tracks.count)
    }
}
