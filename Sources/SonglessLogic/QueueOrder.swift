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

    /// The song at `index` is picked in the queue. Further down than the current one it comes next, and what is skipped still
    /// plays. The run is what the listener put next: the queued songs right behind the current one.
    ///
    /// - Picked behind the run: the run's skipped songs, then all that followed the picked one (what was added at the end
    ///   too), then the other skipped songs in their order, then Autoplay's, its skipped ones last. The list's own among the
    ///   skipped (and discoveries) are `moved`.
    /// - Picked in the run: the rest of the run, the run's skipped songs, then what stood behind the run.
    /// - Skipped songs that `stay` (they can't play, and say why) stay where they are, before the picked one.
    ///
    /// A whole album added by hand, and all that another device sends on for a list, is queued as well: there too the songs
    /// after the picked one follow it. Going back changes nothing. `current` is nil when nothing has started yet.
    public static func jumped<ID>(_ items: [Item<ID>], current: Int?, to index: Int, stay: Set<ID> = []) -> (order: [ID], current: Int, moved: [ID]) {
        let start = current.map { $0 + 1 } ?? 0
        guard items.indices.contains(index), start >= 0, index > start else { return (items.map(\.id), index, []) }
        let run = start + items[start...].prefix { $0.kind == .queued }.count
        var before = items[..<start].map(\.id)
        var put: [ID] = [], others: [Item<ID>] = [], autoplay: [ID] = []
        for at in start..<index {
            let item = items[at]
            if stay.contains(item.id) {
                before.append(item.id)
            } else if at < run {
                put.append(item.id)
            } else if item.kind == .autoplay {
                autoplay.append(item.id)
            } else {
                others.append(item)
            }
        }
        let place = before.count
        let following = items[(index + 1)...]
        // In the run its rest comes first, else everything before Autoplay's songs.
        let first = index < run ? following.prefix(run - index - 1) : following.prefix { $0.kind != .autoplay }
        var order = before
        order.append(items[index].id)
        if index < run {
            order += first.map(\.id)
            order += put
        } else {
            order += put
            order += first.map(\.id)
            order += others.map(\.id)
        }
        order += following.dropFirst(first.count).map(\.id)
        order += autoplay
        return (order, place, others.filter { $0.kind != .queued }.map(\.id))
    }

    /// The songs that still count as moved behind the list's end once the one at `current` is reached, by itself or picked.
    /// When that is one of `moved`, the ones after it are the list going on and leave them: nothing that comes later goes
    /// between it and its next song. `skipped` are those its jump put behind the end (`jumped`); then the picked one leaves
    /// them too, since the list doesn't end right before it.
    public static func reached<ID>(_ order: [ID], at current: Int, moved: Set<ID>, skipped: [ID] = []) -> Set<ID> {
        guard order.indices.contains(current), moved.contains(order[current]) else { return moved.union(skipped) }
        return moved.intersection(skipped.isEmpty ? order[...current] : order[..<current]).union(skipped)
    }

    /// Where the list ends among the songs that wait: after the last of its own, or after Play Next's when none waits.
    private static func listEnd<ID>(_ upNext: ArraySlice<Item<ID>>) -> Int {
        upNext.lastIndex { $0.kind == .own || $0.kind == .discovery }.map { $0 + 1 - upNext.startIndex } ?? upNext.prefix { $0.kind == .queued }.count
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
    /// - `sent` are songs another device sent on (`placeOfSent`): by their rank they are the list's own, not queued. Else all
    ///   that wait would come at once, in shuffled order.
    /// - The current song wasn't in the list itself (queued, a discovery): the list goes on after the last of its songs
    ///   heard before it.
    ///
    /// `moved` are the songs that waited behind the list's end until now; the result's are all that do then. When the current
    /// song is itself from there on, the ones after it are the list going on and leave them, and so does the part of the
    /// list before its end: a later page goes behind both.
    ///
    /// Without ranks nothing is known about the order before, and the queue stays as it is.
    public static func unshuffled<ID>(_ items: [Item<ID>], current: Int, ranks: [ID: Int], moved were: Set<ID> = [],
                                      sent: Set<ID> = []) -> (order: [ID], current: Int, moved: [ID]) {
        let items = items.map { $0.kind == .queued && sent.contains($0.id) ? Item(id: $0.id, kind: .own) : $0 }
        let order = items.map(\.id)
        guard items.indices.contains(current), items.contains(where: { ranks[$0.id] != nil }) else {
            return (order, current, order.filter(were.contains))
        }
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
        let front = listFront.filter { $0.place.group == 0 }.map(\.id)
        let passedAutoplay = listFront.filter { $0.place.group == 1 }.map(\.id)
        var result = before
        result.append(now.id)
        result += next.map(\.id)
        result += passed
        result += own
        result += front
        result += since
        result += autoplay
        result += autoplaySince
        result += passedAutoplay
        // The list's later pages belong before the first of the moved ones.
        var behind = Set(front)
        if let first = were.compactMap({ ranks[$0] }).min(), here >= Place(group: 0, rank: first) {
            behind.formIntersection(were)
        } else {
            behind.formUnion(were)
        }
        return (result, before.count, result.filter(behind.contains))
    }

    private struct Place: Comparable {
        var group: Int
        var rank: Int

        static func < (a: Place, b: Place) -> Bool { (a.group, a.rank) < (b.group, b.rank) }
    }

    /// Where songs another device sends on go in Up Next (its lists' later songs come that way): only what stands before the
    /// first waiting `moved` song counts, and there they go behind the last one that isn't Autoplay's. Without such a song
    /// they go where Add to Queue puts them, before Autoplay's.
    public static func placeOfSent<ID>(in upNext: [Item<ID>], moved: Set<ID>) -> Int {
        guard let first = upNext.firstIndex(where: { moved.contains($0.id) }) else { return upNext.prefix { $0.kind != .autoplay }.count }
        return upNext[..<first].lastIndex { $0.kind != .autoplay }.map { $0 + 1 } ?? 0
    }

    /// Up Next with a playlist's next page in it.
    ///
    /// In order: after the last of the list's songs still waiting, before what the listener added after them and
    /// before Autoplay's. Songs that wait behind the list's end (`moved`: the front of a list started further down, songs
    /// skipped by a jump) and all after them don't count, so the page goes before those. Shuffled: mixed in among the
    /// list's waiting songs, which keep their order; the song that comes next stays next, and the places Shuffle &
    /// Discover chose stay as they are.
    public static func adding<ID>(_ page: [ID], to upNext: [Item<ID>], moved: Set<ID> = [], shuffled: Bool,
                                  using random: inout some RandomNumberGenerator) -> [ID] {
        let queuedFirst = upNext.prefix { $0.kind == .queued }.count
        let ids = upNext.map(\.id)
        guard shuffled else {
            let place = listEnd(upNext.prefix { !moved.contains($0.id) })
            return Array(ids[..<place]) + page + ids[place...]
        }

        let end = listEnd(upNext[...])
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
