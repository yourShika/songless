import Foundation
import Testing
@testable import SonglessLogic

/// What the queue looks like after a start, a jump and when shuffle goes off, and where a playlist's later pages go.
@Suite struct QueueOrderTests {
    /// The cases both sides share (twin: QueueOrderTests.cs). `sources` belongs to the playing mark.
    private struct Cases: Decodable {
        struct Item: Decodable {
            var id: String
            var kind: QueueOrder.Kind

            init(from decoder: any Decoder) throws {
                var parts = try decoder.unkeyedContainer()
                id = try parts.decode(String.self)
                let name = try parts.decode(String.self)
                let kinds: [String: QueueOrder.Kind] = ["own": .own, "queued": .queued, "discovery": .discovery, "autoplay": .autoplay]
                guard let known = kinds[name] else { throw DecodingError.dataCorruptedError(in: parts, debugDescription: name) }
                kind = known
            }
        }
        struct Start: Decodable {
            var songs: Int, at: Int
            var order: [Int], moved: [Int]
        }
        struct Jump: Decodable {
            var name: String
            var items: [Item]
            var current: Int, to: Int
            /// Songs passed over because they can't play.
            var stay: [String]?
            /// Songs another device sent on.
            var sent: [String]?
            var order: [String]
            var currentAfter: Int
            var moved: [String]
        }
        struct Page: Decodable {
            var name: String
            var upNext: [Item]
            var moved: [String], page: [String], order: [String]
        }
        struct Reach: Decodable {
            var name: String
            var queue: [String]
            var current: Int
            var moved: [String]
            /// Songs the jump to the current one put behind the end.
            var skipped: [String]?
            var left: [String]
        }
        struct Unshuffle: Decodable {
            var name: String
            var items: [Item]
            var current: Int
            var ranks: [String: Int]
            /// Songs that waited behind the list's end before.
            var movedBefore: [String]?
            /// Songs another device sent on.
            var sent: [String]?
            var order: [String]
            var currentAfter: Int
            var moved: [String]
        }
        struct Restore: Decodable {
            var name: String
            /// The order before the removal, from the song on that played then.
            var before: [String]
            var removed: [Item], upNext: [Item]
            var current: String
            var moved: [String]
            var sent: [String]?
            /// Songs that waited behind the list's end when the others were removed.
            var movedThen: [String]?
            var order: [String], movedAfter: [String]
        }
        var starts: [Start]
        var jumps: [Jump]
        var pages: [Page]
        /// Songs another device sends on (`queueAdd`).
        var sent: [Page]
        var reached: [Reach]
        var unshuffles: [Unshuffle]
        var restores: [Restore]
    }

    private static func cases() throws -> Cases {
        let url = try #require(Bundle.module.url(forResource: "queue-order", withExtension: "json", subdirectory: "Fixtures"))
        return try JSONDecoder().decode(Cases.self, from: Data(contentsOf: url))
    }

    private func items(_ list: [Cases.Item]) -> [QueueOrder.Item<String>] { list.map { .init(id: $0.id, kind: $0.kind) } }

    @Test func aListStartsWithThePickedSong() throws {
        let cases = try Self.cases().starts
        #expect(!cases.isEmpty)
        for test in cases {
            let result = QueueOrder.started(Array(0..<test.songs), at: test.at)
            #expect(result.order == test.order, "\(test.at) of \(test.songs)")
            #expect(result.moved == test.moved, "\(test.at) of \(test.songs)")
        }
        #expect(QueueOrder.started([Int](), at: 0).order.isEmpty)
    }

    @Test func aJumpLeavesNothingBehind() throws {
        let cases = try Self.cases().jumps
        #expect(!cases.isEmpty)
        for test in cases {
            let result = QueueOrder.jumped(items(test.items), current: test.current < 0 ? nil : test.current, to: test.to,
                                           stay: Set(test.stay ?? []), sent: Set(test.sent ?? []))
            #expect(result.order == test.order, "\(test.name)")
            #expect(result.current == test.currentAfter, "\(test.name)")
            #expect(result.moved == test.moved, "\(test.name)")
        }
    }

    /// Wherever a jump goes, nothing gets lost, only what stays lies between the current song and the picked one, and what was
    /// put next and the rest of the list keep their order.
    @Test func aJumpKeepsEverySong() {
        var random = Seeded(state: 7)
        let kinds: [QueueOrder.Kind] = [.own, .own, .queued, .discovery, .autoplay]
        for _ in 0..<3000 {
            let list = (0..<Int.random(in: 1...12, using: &random)).map { QueueOrder.Item(id: $0, kind: kinds.randomElement(using: &random)!) }
            let current = Int.random(in: -1..<list.count, using: &random), to = list.indices.randomElement(using: &random)!
            let stay = Set(list.indices.filter { _ in Int.random(in: 0..<5, using: &random) == 0 })
            let result = QueueOrder.jumped(list, current: current < 0 ? nil : current, to: to, stay: stay)
            #expect(result.order.sorted() == list.map(\.id))
            #expect(result.order[result.current] == to)
            guard to > current else {
                #expect(result.order == list.map(\.id))
                continue
            }
            #expect(Array(result.order[..<(current + 1)]) == Array(0..<(current + 1)))
            let between = result.order[(current + 1)..<result.current]
            #expect(between.allSatisfy { stay.contains($0) && $0 < to })
            #expect(result.moved.allSatisfy { $0 > current && $0 < to && !stay.contains($0) && [.own, .discovery].contains(list[$0].kind) })
            #expect(result.moved == result.moved.sorted())
            let after = result.order[(result.current + 1)...]
            #expect(after.filter { $0 > to } == Array((to + 1)..<list.count))
        }
    }

    @Test func goingBackChangesNothing() {
        let list = items("1 2 q1 3 a1")
        for to in 0...2 {
            let result = QueueOrder.jumped(list, current: 2, to: to)
            #expect(result.order == list.map(\.id))
            #expect(result.current == to)
            #expect(result.moved.isEmpty)
        }
    }

    @Test func aPageGoesBeforeWhatWaitsBehindTheEnd() throws {
        let cases = try Self.cases().pages
        #expect(!cases.isEmpty)
        var random = Seeded(state: 1)
        for test in cases {
            let order = QueueOrder.adding(test.page, to: items(test.upNext), moved: Set(test.moved), shuffled: false, using: &random)
            #expect(order == test.order, "\(test.name)")
        }
    }

    @Test func songsAnotherDeviceSendsOnGoBeforeWhatWasSkipped() throws {
        let cases = try Self.cases().sent
        #expect(!cases.isEmpty)
        for test in cases {
            var order = test.upNext.map(\.id)
            order.insert(contentsOf: test.page, at: QueueOrder.placeOfSent(in: items(test.upNext), moved: Set(test.moved)))
            #expect(order == test.order, "\(test.name)")
        }
    }

    @Test func onceTheFrontIsReachedTheListGoesOnInIt() throws {
        let cases = try Self.cases().reached
        #expect(!cases.isEmpty)
        for test in cases {
            let left = QueueOrder.reached(test.queue, at: test.current, moved: Set(test.moved), skipped: test.skipped ?? [])
            #expect(left == Set(test.left), "\(test.name)")
        }
    }

    @Test func withoutShuffleOnlyWhatWasHeardStaysBefore() throws {
        let cases = try Self.cases().unshuffles
        #expect(!cases.isEmpty)
        for test in cases {
            let result = QueueOrder.unshuffled(items(test.items), current: test.current, ranks: test.ranks, moved: Set(test.movedBefore ?? []),
                                               sent: Set(test.sent ?? []))
            #expect(result.order == test.order, "\(test.name)")
            #expect(result.current == test.currentAfter, "\(test.name)")
            #expect(result.moved == test.moved, "\(test.name)")
        }
    }

    @Test func aRemovalIsUndoneNextToTheSongsItStoodWith() throws {
        let cases = try Self.cases().restores
        #expect(!cases.isEmpty)
        for test in cases {
            let result = QueueOrder.restored(items(test.removed), to: items(test.upNext), before: test.before, current: test.current,
                                             moved: Set(test.moved), sent: Set(test.sent ?? []), movedThen: Set(test.movedThen ?? []))
            #expect(result.order == test.order, "\(test.name)")
            #expect(result.moved == Set(test.movedAfter), "\(test.name)")
        }
    }

    /// Undo right away brings back exactly the order from before; later nothing gets lost, and what waited keeps its order.
    @Test func undoKeepsTheOrderOfWhatWaits() {
        var random = Seeded(state: 3)
        let kinds: [QueueOrder.Kind] = [.own, .own, .queued, .discovery, .autoplay]
        for _ in 0..<3000 {
            let list = (0..<Int.random(in: 2...12, using: &random)).map { QueueOrder.Item(id: $0, kind: kinds.randomElement(using: &random)!) }
            let upNext = Array(list.dropFirst()), before = list.map(\.id)
            let removed = upNext.filter { _ in Bool.random(using: &random) }, left = upNext.filter { !removed.contains($0) }
            #expect(QueueOrder.restored(removed, to: left, before: before, current: 0, moved: []).order == upNext.map(\.id))
            let mixed = left.shuffled(using: &random) + [.init(id: 99, kind: .queued)]
            let order = QueueOrder.restored(removed, to: mixed, before: before, current: 0, moved: []).order
            #expect(order.sorted() == (upNext + mixed.suffix(1)).map(\.id).sorted())
            #expect(order.filter { id in mixed.contains { $0.id == id } } == mixed.map(\.id))
        }
    }

    /// "3" is the list's song 3, "q1" one the listener queued, "d1" a discovery, "a1" one from Autoplay.
    private func items(_ text: String) -> [QueueOrder.Item<String>] {
        text.split(separator: " ").map { word in
            let kind: QueueOrder.Kind = switch word.first {
            case "q": .queued
            case "d": .discovery
            case "a": .autoplay
            default: .own
            }
            return .init(id: String(word), kind: kind)
        }
    }

    private func unshuffled(_ text: String, current: String, ranks: String) -> String {
        let list = items(text)
        let known = Dictionary(uniqueKeysWithValues: ranks.split(separator: " ").enumerated().map { (String($1), $0) })
        let result = QueueOrder.unshuffled(list, current: list.firstIndex { $0.id == current }!, ranks: known)
        #expect(result.order.sorted() == list.map(\.id).sorted(), "nothing gets lost or doubled")
        #expect(result.order[result.current] == current)
        let heard = Set(list.map(\.id).prefix { $0 != current })
        #expect(heard.isSuperset(of: result.order[..<result.current]), "only what was heard lies behind")
        return result.order.joined(separator: " ")
    }

    @Test(arguments: [
        // The song that plays is the 4th of the list: the 5th comes next. The 2nd was heard and lies behind, the 1st and
        // the 3rd still wait and follow after the end.
        ("5 1 3 4 2 0", "3", "0 1 2 3 4 5", "1 3 4 5 0 2"),
        ("2 0 1", "2", "0 1 2", "2 0 1"),
        // Play Next's songs still come first; what was added since goes after the list, Autoplay's last.
        ("2 0 q1 q2 1 3 q3 a1", "0", "0 1 2 3", "0 q1 q2 1 2 3 q3 a1"),
        // A queued song and a discovery heard while shuffled stay behind the current song.
        ("3 q1 d1 1 2 d2 0", "1", "0 1 2 3", "q1 d1 1 2 3 0 d2"),
        // A queued song plays: the list goes on after the song before it.
        ("2 q1 0 1 3", "q1", "0 1 2 3", "2 q1 3 0 1"),
        // The same with a discovery right at the start.
        ("d1 1 0 2", "d1", "0 1 2", "d1 0 1 2"),
        // Autoplay plays, shuffled or added later: the whole list lies behind it, and its own song that waits stays.
        ("1 0 a2 a1", "a2", "0 1 a1 a2", "0 1 a2 a1"),
        ("1 0 a1 a2", "a1", "0 1", "0 1 a1 a2"),
        // A song queued before the shuffle and heard already isn't played again.
        ("0 q1 2 1", "0", "0 1 q1 2", "0 q1 1 2"),
        ("q1 0 2 1", "0", "0 1 q1 2", "q1 0 1 2"),
        // One that still waits is never left behind: its place has passed, so it comes next.
        ("4 5 q1 1 3 2", "4", "1 2 q1 3 4 5", "4 q1 5 1 2 3"),
        ("4 q2 5 q1 1 3 2", "4", "1 2 q1 3 4 5", "4 q2 q1 5 1 2 3"),
        // Its place is still to come: it waits there.
        ("2 4 q1 1 3", "2", "1 2 3 q1 4", "2 3 q1 4 1"),
    ] as [(String, String, String, String)])
    func goesBackToTheOrderFromBefore(queue: String, current: String, ranks: String, expected: String) {
        #expect(unshuffled(queue, current: current, ranks: ranks) == expected)
    }

    @Test func staysAsItIsWithoutAnOrderFromBefore() {
        #expect(unshuffled("2 0 1", current: "0", ranks: "") == "2 0 1")
        let nothing = QueueOrder.unshuffled(items(""), current: 0, ranks: [:])
        #expect(nothing.order.isEmpty)
    }

    private func adding(_ page: [String], to text: String, shuffled: Bool, seed: UInt64 = 1) -> [String] {
        var random = Seeded(state: seed)
        return QueueOrder.adding(page, to: items(text), shuffled: shuffled, using: &random)
    }

    @Test(arguments: [
        ("1 2", "1 2 p1 p2"),
        // After the list's last song, before what the listener added behind it and before Autoplay's.
        ("q1 1 2 q2 a1", "q1 1 2 p1 p2 q2 a1"),
        ("1 2 d1 a1", "1 2 d1 p1 p2 a1"),
        // The list's last song already plays: after Play Next's.
        ("q1 q2", "q1 q2 p1 p2"),
        ("", "p1 p2"),
    ])
    func aPageGoesOnWhereTheListEnds(upNext: String, expected: String) {
        #expect(adding(["p1", "p2"], to: upNext, shuffled: false).joined(separator: " ") == expected)
    }

    /// Of the songs that stand before the ones behind the list's end, the page goes after the list's own.
    @Test func aPageKeepsAheadOfWhatWasAddedByHand() {
        var random = Seeded(state: 1)
        func place(_ upNext: String, moved: Set<String>) -> String {
            QueueOrder.adding(["p"], to: items(upNext), moved: moved, shuffled: false, using: &random).joined(separator: " ")
        }
        #expect(place("3 q1 0 1 a1", moved: ["0", "1"]) == "3 p q1 0 1 a1")
        #expect(place("q1 3 0 q2 1", moved: ["0", "1"]) == "q1 3 p 0 q2 1")
        // An album added by hand goes on; none of the list's songs waits before the moved ones.
        #expect(place("q1 q2 1 2", moved: ["1", "2"]) == "q1 q2 p 1 2")
    }

    @Test func aPageIsMixedInWhileShuffling() {
        let page = (0..<40).map { "p\($0)" }
        for seed in 1...20 as ClosedRange<UInt64> {
            let order = adding(page, to: "q1 4 d1 2 7 1 9 q2 a1", shuffled: true, seed: seed)
            #expect(order.count == 49)
            #expect(Set(order).count == 49)
            // Play Next, the song after it and the discovery's place stay; so do the listener's last one and Autoplay's.
            #expect(order.prefix(3) == ["q1", "4", "d1"])
            #expect(order.suffix(2) == ["q2", "a1"])
            // The waiting songs keep their order among the new ones, and the new ones aren't in the list's.
            #expect(order.filter { ["2", "7", "1", "9"].contains($0) } == ["2", "7", "1", "9"])
            #expect(order.filter(page.contains) != page)
            #expect(order[3..<47] != ArraySlice(["2", "7", "1", "9"] + order.filter(page.contains)))
        }
        // The song that comes next stays next (it may be prepared already).
        #expect(adding(page, to: "5", shuffled: true).first == "5")
        #expect(Set(adding(page, to: "", shuffled: true)) == Set(page))
    }

    /// Songs another device sent on count as the list's while shuffling, not as put next.
    @Test func aPageIsMixedInAmongSongsThatWereSentOn() {
        let sent = (0..<20).map { "q\($0)" }, page = (0..<20).map { "p\($0)" }
        var random = Seeded(state: 5)
        let order = QueueOrder.adding(page, to: items((["qx"] + sent + ["a1"]).joined(separator: " ")), sent: Set(sent), shuffled: true, using: &random)
        #expect(order.first == "qx")
        #expect(order.last == "a1")
        #expect(order.filter(sent.contains) == sent)
        #expect(order.prefix(21).contains(where: page.contains))
        // In order it still goes before what was added by hand, and those can't be told apart there.
        #expect(QueueOrder.adding(["p"], to: items("1 q1"), sent: ["q1"], shuffled: false, using: &random) == ["1", "p", "q1"])
    }

    private struct Seeded: RandomNumberGenerator {
        var state: UInt64
        mutating func next() -> UInt64 {
            state &+= 0x9E37_79B9_7F4A_7C15
            var z = state
            z = (z ^ (z >> 30)) &* 0xBF58_476D_1CE4_E5B9
            z = (z ^ (z >> 27)) &* 0x94D0_49BB_1331_11EB
            return z ^ (z >> 31)
        }
    }
}
