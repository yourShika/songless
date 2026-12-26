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
        var messages: [String] = []
        var taken: [String] = []

        /// "-a" is a removal, "a/0" a part of the playlist "a".
        static func record(_ name: some StringProtocol) -> HubLibraryRecord {
            let gone = name.hasPrefix("-")
            let id = String(gone ? name.dropFirst() : name[...])
            let collection = id == "cleared" ? "play" : id.contains("/") ? "mix.part" : "mix"
            return HubLibraryRecord(collection: collection, id: id, updatedAt: 1, deleted: gone, data: gone ? nil : .object([:]))
        }

        static func name(_ record: HubLibraryRecord) -> String { (record.isDeleted ? "-" : "") + record.id }

        func put(_ records: [HubLibraryRecord]) -> HubLibraryPut.Answer {
            messages.append(records.map(Self.name).joined(separator: " "))
            if records.contains(where: { $0.id.hasPrefix("bad") }) { return .refused }
            return isFull && !records.allSatisfy { $0.isDeleted || $0.id == "cleared" } ? .full : .taken
        }

        func send(_ messages: String..., saidFull: Bool = false) async throws -> Bool {
            try await HubLibraryPut.send(messages.map { $0.split(separator: " ").map { Self.record($0) } }, isFull: saidFull,
                                         put: { self.put($0) }, taken: { self.taken += $0.map(Self.name) })
        }
    }

    @Test func whatTheHubTakesGoesAsOneMessage() async throws {
        let hub = Hub()
        #expect(try await hub.send("a -b c", "d") == false)
        #expect(hub.messages == ["a -b c", "d"])
        #expect(hub.taken == ["a", "-b", "c", "d"])
    }

    @Test func aRefusedRecordIsLeftOut() async throws {
        let hub = Hub()
        #expect(try await hub.send("a bad b", "c") == false)
        #expect(hub.taken == ["a", "b", "c"])
        hub.messages = []
        #expect(try await hub.send("bad") == false)
        #expect(hub.messages.count == 1)
    }

    /// Else a full library could never have room again. The rest isn't uploaded for nothing.
    @Test func aFullLibraryStillTakesRemovals() async throws {
        let hub = Hub()
        hub.isFull = true
        #expect(try await hub.send("a -b cleared c -d", "e", "f -g", "-h"))
        #expect(hub.messages == ["a -b cleared c -d", "-b -d", "cleared", "-g", "-h"])
        #expect(hub.taken == ["-b", "-d", "cleared", "-g", "-h"])
        hub.messages = []
        #expect(try await hub.send("a", "b", "c"))
        #expect(hub.messages == ["a"])
        #expect(try await hub.send("-a") == false)
    }

    /// What the line carries is asked before each part; both rules hold together.
    @Test func overASlowLineAMessageGoesInParts() async throws {
        let hub = Hub()
        var asked = 0
        func send(_ message: String) async throws -> Bool {
            try await HubLibraryPut.send([message.split(separator: " ").map { Hub.record($0) }], count: { _, _ in
                asked += 1
                return asked <= 2 ? 1 : .max
            }, put: { hub.put($0) }, taken: { hub.taken += $0.map(Hub.name) })
        }
        #expect(try await send("a -b c d") == false)
        #expect(hub.messages == ["a", "-b", "c d"])
        #expect(hub.taken == ["a", "-b", "c", "d"])
        (hub.isFull, hub.messages, hub.taken, asked) = (true, [], [], 0)
        #expect(try await send("a -b c -d"))
        #expect(hub.messages == ["a", "-b", "-d"])
        #expect(hub.taken == ["-b", "-d"])
    }

    @Test func whatWasFullBeforeOnlyGetsRemovals() async throws {
        let hub = Hub()
        #expect(try await hub.send("a -b", saidFull: true))
        #expect(hub.messages == ["-b"])
        #expect(hub.taken == ["-b"])
    }

    @Test func aFullLibraryAndARefusedRecord() async throws {
        let hub = Hub()
        hub.isFull = true
        #expect(try await hub.send("a bad b -c", "-bad -d"))
        #expect(hub.messages == ["a bad b -c", "a", "-c", "-bad -d", "-bad", "-d"])
        #expect(hub.taken == ["-c", "-d"])
    }

    /// The hub's version of a playlist needs its parts until the new one is there. A deleted one's go, also when its own
    /// removal is in a later message.
    @Test func aFullLibraryKeepsThePartsOfAPlaylistThatStays() async throws {
        let hub = Hub()
        hub.isFull = true
        #expect(try await hub.send("new kept/0 -kept/1 -kept/cover kept -gone/0", "-gone/1 -gone"))
        #expect(hub.taken == ["-gone/0", "-gone/1", "-gone"])
        hub.isFull = false
        hub.taken = []
        #expect(try await hub.send("kept/0 -kept/1 kept") == false)
        #expect(hub.taken == ["kept/0", "-kept/1", "kept"])
    }

    @Test func nothingMoreGoesOnceTheHubIsGone() async throws {
        var messages = 0
        await #expect(throws: HubError.disconnected) {
            _ = try await HubLibraryPut.send([[Hub.record("a"), Hub.record("-b")], [Hub.record("-c")]], put: { _ in
                messages += 1
                if messages == 1 { return .full }
                throw HubError.disconnected
            }, taken: { _ in Issue.record("the hub took nothing") })
        }
        #expect(messages == 2)
    }
}
