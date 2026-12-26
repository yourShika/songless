import Foundation
import Testing
@testable import SonglessHubKit

/// What still goes after a hub refused a message (`HubLibraryPut`). The C# twin runs the same cases
/// (windows/tests/OpenMusic.Core.Tests/LibraryPutTests.cs).
@MainActor
@Suite struct HubLibraryPutTests {
    /// Refuses as the hub does: a message as a whole.
    @MainActor final class Hub {
        var isFull = false
        var messages: [[String]] = []
        var taken: [String] = []

        func put(_ records: [HubLibraryRecord]) -> HubLibraryPut.Answer {
            messages.append(records.map(\.id))
            if records.contains(where: { $0.id.hasPrefix("bad") }) { return .refused }
            return isFull && !records.allSatisfy { $0.isDeleted || $0.id == "cleared" || $0.id.hasPrefix("smaller") } ? .full : .taken
        }

        func send(_ ids: String...) async throws -> Bool {
            let records = ids.map { id in
                let gone = id.hasPrefix("gone")
                return HubLibraryRecord(collection: id == "cleared" ? "play" : "mix", id: id, updatedAt: 1, deleted: gone, data: gone ? nil : .object([:]))
            }
            return try await HubLibraryPut.send(records, put: { self.put($0) }, taken: { self.taken += $0.map(\.id) })
        }
    }

    @Test func whatTheHubTakesGoesAsOneMessage() async throws {
        let hub = Hub()
        #expect(try await hub.send("a", "gone1", "b") == false)
        #expect(hub.messages == [["a", "gone1", "b"]])
        #expect(hub.taken == ["a", "gone1", "b"])
    }

    @Test func aRefusedRecordIsLeftOut() async throws {
        let hub = Hub()
        #expect(try await hub.send("a", "bad", "b") == false)
        #expect(hub.taken == ["a", "b"])
        #expect(try await hub.send("bad") == false)
        #expect(hub.messages.count == 5)
    }

    /// Else a full library could never have room again.
    @Test func aFullLibraryStillTakesRemovals() async throws {
        let hub = Hub()
        hub.isFull = true
        #expect(try await hub.send("a", "gone1", "cleared", "b", "gone2"))
        #expect(hub.messages == [["a", "gone1", "cleared", "b", "gone2"], ["gone1", "gone2"], ["cleared"]])
        #expect(hub.taken == ["gone1", "gone2", "cleared"])
        hub.messages = []
        #expect(try await hub.send("a", "b"))
        #expect(hub.messages.count == 1)
        #expect(try await hub.send("gone3") == false)
    }

    @Test func aFullLibraryAndARefusedRecord() async throws {
        let hub = Hub()
        hub.isFull = true
        #expect(try await hub.send("a", "bad", "smaller", "gone1"))
        #expect(hub.taken == ["smaller", "gone1"])
    }

    @Test func nothingMoreGoesOnceTheHubIsGone() async throws {
        var messages = 0
        let records = ["a", "gone1"].map { HubLibraryRecord(collection: "mix", id: $0, updatedAt: 1, deleted: $0 == "gone1", data: .object([:])) }
        await #expect(throws: HubError.disconnected) {
            _ = try await HubLibraryPut.send(records, put: { _ in
                messages += 1
                if messages == 1 { return .full }
                throw HubError.disconnected
            }, taken: { _ in Issue.record("the hub took nothing") })
        }
        #expect(messages == 2)
    }
}
