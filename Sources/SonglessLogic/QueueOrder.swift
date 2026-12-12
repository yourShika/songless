import Foundation

/// The queue's order when shuffle goes off, and where a playlist's later pages go. Works on ids and what each entry is,
/// without a player (`PlayerController` puts the entries themselves in this order).
public enum QueueOrder {
    /// Where an entry came from.
    public enum Kind: Sendable, Hashable {
        /// A song of the album or playlist.
        case own
        /// Added by the listener (Play Next, Add to Queue).
        case queued
        /// Brought by Shuffle & Discover.
        case discovery
        /// Added by Autoplay after the queue's own songs.
        case autoplay
    }

    public struct Item<ID: Hashable & Sendable>: Sendable, Hashable {
        public var id: ID
        public var kind: Kind

        public init(id: ID, kind: Kind) {
            self.id = id
            self.kind = kind
        }
    }

    /// Shuffle goes off: the whole list returns to its order from before (`ranks`), and playback goes on after the
    /// current song. So a song heard while shuffled that comes later in the list plays again, like in a list started
    /// at the current song.
    ///
    /// - Songs added since and already heard (queued ones, discoveries) go right before the current song; none of them
    ///   plays twice.
    /// - Songs the listener put next (the queued ones right after the current song) still come first; after them queued
    ///   ones further down that still wait and whose place in the list has passed.
    /// - Songs added since that still wait go after the list's own, Autoplay's after everything.
    /// - The current song wasn't in the list itself (queued, a discovery): the list goes on after the last of its songs
    ///   heard before it.
    ///
    /// Without ranks nothing is known about the order before, and the queue stays as it is.
    public static func unshuffled<ID>(_ items: [Item<ID>], current: Int, ranks: [ID: Int]) -> (order: [ID], current: Int) {
        let order = items.map(\.id)
        guard items.indices.contains(current), items.contains(where: { ranks[$0.id] != nil }) else { return (order, current) }
        // Autoplay's songs come after the list's own, whatever was added when.
        func place(_ item: Item<ID>) -> Place? {
            ranks[item.id].map { Place(group: item.kind == .autoplay ? 1 : 0, rank: $0) }
        }
        let now = items[current]
        let here: Place
        if let known = place(now) {
            here = known
        } else if now.kind == .autoplay {
            here = Place(group: 1, rank: -1)
        } else {
            here = items[..<current].compactMap(place).last ?? Place(group: 0, rank: -1)
        }

        var listBefore: [(place: Place, id: ID)] = []
        var heard: [ID] = []
        var listAfter: [(place: Place, id: ID)] = []
        for item in items[..<current] {
            guard let place = place(item) else { heard.append(item.id); continue }
            if place <= here {
                listBefore.append((place, item.id))
            } else if item.kind == .queued {
                heard.append(item.id) // asked for once, played once
            } else {
                listAfter.append((place, item.id))
            }
        }
        let ahead = items[(current + 1)...]
        let next = ahead.prefix { $0.kind == .queued }
        var passed: [ID] = []
        var since: [ID] = []
        var autoplaySince: [ID] = []
        for item in ahead.dropFirst(next.count) {
            if let place = place(item) {
                if place > here {
                    listAfter.append((place, item.id))
                } else if item.kind == .queued {
                    passed.append(item.id)
                } else {
                    listBefore.append((place, item.id))
                }
            } else if item.kind == .autoplay {
                autoplaySince.append(item.id)
            } else {
                since.append(item.id)
            }
        }
        listBefore.sort { $0.place < $1.place }
        listAfter.sort { $0.place < $1.place }

        let before = listBefore.map(\.id) + heard
        let own = listAfter.filter { $0.place.group == 0 }.map(\.id)
        let autoplay = listAfter.filter { $0.place.group == 1 }.map(\.id)
        return (before + [now.id] + next.map(\.id) + passed + own + since + autoplay + autoplaySince, before.count)
    }

    private struct Place: Comparable {
        var group: Int
        var rank: Int

        static func < (a: Place, b: Place) -> Bool { (a.group, a.rank) < (b.group, b.rank) }
    }

    /// Up Next with a playlist's next page in it.
    ///
    /// In order: after the last of the list's songs still waiting, before what the listener added after them and
    /// before Autoplay's. Shuffled: mixed in among the list's waiting songs, which keep their order; the song that
    /// comes next stays next, and the places Shuffle & Discover chose stay as they are.
    public static func adding<ID>(_ page: [ID], to upNext: [Item<ID>], shuffled: Bool, using random: inout some RandomNumberGenerator) -> [ID] {
        let queuedFirst = upNext.prefix { $0.kind == .queued }.count
        let end = upNext.lastIndex { $0.kind == .own || $0.kind == .discovery }.map { $0 + 1 } ?? queuedFirst
        let ids = upNext.map(\.id)
        guard shuffled else { return Array(ids[..<end]) + page + ids[end...] }

        let lastDiscovery = upNext.lastIndex { $0.kind == .discovery }.map { $0 + 1 } ?? 0
        let start = min(end, max(1, queuedFirst, lastDiscovery))
        var waiting = ids[start..<end]
        var new = page.shuffled(using: &random)[...]
        var mixed: [ID] = []
        while !waiting.isEmpty || !new.isEmpty {
            let takeNew = Int.random(in: 0..<(waiting.count + new.count), using: &random) < new.count
            mixed.append(takeNew ? new.removeFirst() : waiting.removeFirst())
        }
        return Array(ids[..<start]) + mixed + ids[end...]
    }
}
