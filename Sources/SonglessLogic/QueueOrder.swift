import Foundation

/// The queue's order: where a list starts, a song picked further down, shuffle going off, and where a playlist's later
/// pages go. Before the current song stands only what was reached; what a start or a jump leaves out follows after the
/// list's end. Works on ids and what each entry is, without a player (`PlayerController` puts the entries themselves in this
/// order). The cases are shared with the C# twin (Fixtures/queue-order.json).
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

    /// A list started at `index`: from that song to the end, then its front. `moved` is that front.
    public static func started<ID>(_ list: [ID], at index: Int) -> (order: [ID], moved: [ID]) {
        guard list.indices.contains(index) else { return (list, []) }
        let front = Array(list[..<index])
        return (list[index...] + front, front)
    }

    /// The song at `index` is picked in the queue. Further down than the current one, it comes right after it, and the
    /// songs skipped still play:
    ///
    /// - The ones the listener put there come right behind the picked one.
    /// - The list's own (and discoveries) go behind the list's end, before what was added there and before Autoplay's.
    ///   They are `moved`.
    /// - Autoplay's go to the very end.
    ///
    /// Going back changes nothing. `current` is nil when nothing has started yet.
    public static func jumped<ID>(_ items: [Item<ID>], current: Int?, to index: Int) -> (order: [ID], current: Int, moved: [ID]) {
        let start = current.map { $0 + 1 } ?? 0
        guard items.indices.contains(index), start >= 0, index > start else { return (items.map(\.id), index, []) }
        let skipped = items[start..<index], following = Array(items[(index + 1)...])
        let moved = skipped.filter { $0.kind == .own || $0.kind == .discovery }.map(\.id)
        let end = listEnd(following)
        var order = items[..<start].map(\.id)
        order.append(items[index].id)
        order += skipped.filter { $0.kind == .queued }.map(\.id)
        order += following[..<end].map(\.id)
        order += moved
        order += following[end...].map(\.id)
        order += skipped.filter { $0.kind == .autoplay }.map(\.id)
        return (order, start, moved)
    }

    /// Where the list ends among the songs that wait: after the last of its own, or after Play Next's when none waits.
    private static func listEnd<ID>(_ upNext: [Item<ID>]) -> Int {
        upNext.lastIndex { $0.kind == .own || $0.kind == .discovery }.map { $0 + 1 } ?? upNext.prefix { $0.kind == .queued }.count
    }

    /// Shuffle goes off: the whole list returns to its order from before (`ranks`), and playback goes on after the
    /// current song. So a song heard while shuffled that comes later in the list plays again, like in a list started
    /// at the current song.
    ///
    /// - Songs that still wait and come earlier in the list go behind its end (`moved`), Autoplay's behind everything: only
    ///   what was heard stands before the current song.
    /// - Songs added since and already heard (queued ones, discoveries) go right before the current song; none of them
    ///   plays twice.
    /// - Songs the listener put next (the queued ones right after the current song) still come first; after them queued
    ///   ones further down that still wait and whose place in the list has passed.
    /// - Songs added since that still wait go after the list's own, Autoplay's after them.
    /// - The current song wasn't in the list itself (queued, a discovery): the list goes on after the last of its songs
    ///   heard before it.
    ///
    /// Without ranks nothing is known about the order before, and the queue stays as it is.
    public static func unshuffled<ID>(_ items: [Item<ID>], current: Int, ranks: [ID: Int]) -> (order: [ID], current: Int, moved: [ID]) {
        let order = items.map(\.id)
        guard items.indices.contains(current), items.contains(where: { ranks[$0.id] != nil }) else { return (order, current, []) }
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
        var listFront: [(place: Place, id: ID)] = []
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
                    listFront.append((place, item.id))
                }
            } else if item.kind == .autoplay {
                autoplaySince.append(item.id)
            } else {
                since.append(item.id)
            }
        }
        listBefore.sort { $0.place < $1.place }
        listAfter.sort { $0.place < $1.place }
        listFront.sort { $0.place < $1.place }

        let before = listBefore.map(\.id) + heard
        let own = listAfter.filter { $0.place.group == 0 }.map(\.id)
        let autoplay = listAfter.filter { $0.place.group == 1 }.map(\.id)
        let moved = listFront.filter { $0.place.group == 0 }.map(\.id)
        let passedAutoplay = listFront.filter { $0.place.group == 1 }.map(\.id)
        var result = before
        result.append(now.id)
        result += next.map(\.id)
        result += passed
        result += own
        result += moved
        result += since
        result += autoplay
        result += autoplaySince
        result += passedAutoplay
        return (result, before.count, moved)
    }

    private struct Place: Comparable {
        var group: Int
        var rank: Int

        static func < (a: Place, b: Place) -> Bool { (a.group, a.rank) < (b.group, b.rank) }
    }

    /// Up Next with a playlist's next page in it.
    ///
    /// In order: after the last of the list's songs still waiting, before what the listener added after them and
    /// before Autoplay's; but before the first song that waits behind the list's end (`moved`: the front of a list started
    /// further down, songs skipped by a jump). Shuffled: mixed in among the list's waiting songs, which keep their order;
    /// the song that comes next stays next, and the places Shuffle & Discover chose stay as they are.
    public static func adding<ID>(_ page: [ID], to upNext: [Item<ID>], moved: Set<ID> = [], shuffled: Bool,
                                  using random: inout some RandomNumberGenerator) -> [ID] {
        let queuedFirst = upNext.prefix { $0.kind == .queued }.count
        let end = listEnd(upNext)
        let ids = upNext.map(\.id)
        guard shuffled else {
            let place = ids.firstIndex(where: moved.contains) ?? end
            return Array(ids[..<place]) + page + ids[place...]
        }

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
