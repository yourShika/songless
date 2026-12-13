import Foundation
import Testing
@testable import SonglessLogic

/// The wishes of a party's guests in the queue; the Windows app has the same cases (PartyQueueTests.cs).
struct PartyQueueTests {
    struct Cases: Decodable {
        struct Place: Decodable { var upNext: [PartyQueue.Slot]; var at: Int }
        struct Sort: Decodable { var upNext: [String?]; var order: [String]; var result: [String?] }
        var place: [Place]
        var sort: [Sort]
    }

    private var cases: Cases {
        get throws {
            let url = try #require(Bundle.module.url(forResource: "party-queue", withExtension: "json", subdirectory: "Fixtures"))
            return try JSONDecoder().decode(Cases.self, from: Data(contentsOf: url))
        }
    }

    @Test func aNewWishHasItsPlace() throws {
        for c in try cases.place { #expect(PartyQueue.place(in: c.upNext) == c.at) }
    }

    @Test func votesOrderTheWishesAlone() throws {
        for c in try cases.sort {
            var list = c.upNext
            var steps = 0
            while let move = PartyQueue.nextMove(list, order: c.order), steps < 20 {
                list.insert(list.remove(at: move.from), at: move.to)
                steps += 1
            }
            #expect(list == c.result)
        }
    }
}
