import Foundation
import Testing
@testable import SonglessLogic

/// What the queue looks like when shuffle goes off, and where a playlist's later pages go.
@Suite struct QueueOrderTests {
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
        return result.order.joined(separator: " ")
    }

    @Test(arguments: [
        // The song that plays is the 4th of the list: the 5th comes next, the ones before it lie behind.
        ("5 1 3 4 2 0", "3", "0 1 2 3 4 5", "0 1 2 3 4 5"),
        ("2 0 1", "2", "0 1 2", "0 1 2"),
        // Play Next's songs still come first; what was added since goes after the list, Autoplay's last.
        ("2 0 q1 q2 1 3 q3 a1", "0", "0 1 2 3", "0 q1 q2 1 2 3 q3 a1"),
        // A queued song and a discovery heard while shuffled stay behind the current song.
        ("3 q1 d1 1 2 d2 0", "1", "0 1 2 3", "0 q1 d1 1 2 3 d2"),
        // A queued song plays: the list goes on after the song before it.
        ("2 q1 0 1 3", "q1", "0 1 2 3", "0 1 2 q1 3"),
        // The same with a discovery right at the start.
        ("d1 1 0 2", "d1", "0 1 2", "d1 0 1 2"),
        // Autoplay plays, shuffled or added later: the whole list lies behind it.
        ("1 0 a2 a1", "a2", "0 1 a1 a2", "0 1 a1 a2"),
        ("1 0 a1 a2", "a1", "0 1", "0 1 a1 a2"),
        // A song queued before the shuffle and heard already isn't played again.
        ("0 q1 2 1", "0", "0 1 q1 2", "0 q1 1 2"),
        ("q1 0 2 1", "0", "0 1 q1 2", "q1 0 1 2"),
        // One that still waits is never left behind: its place has passed, so it comes next.
        ("4 5 q1 1 3 2", "4", "1 2 q1 3 4 5", "1 2 3 4 q1 5"),
        ("4 q2 5 q1 1 3 2", "4", "1 2 q1 3 4 5", "1 2 3 4 q2 q1 5"),
        // Its place is still to come: it waits there.
        ("2 4 q1 1 3", "2", "1 2 3 q1 4", "1 2 3 q1 4"),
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
