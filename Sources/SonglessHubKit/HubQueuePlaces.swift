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
