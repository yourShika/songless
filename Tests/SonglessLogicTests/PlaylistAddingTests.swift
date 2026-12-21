import Foundation
import Testing
@testable import SonglessLogic

/// Adding songs to a playlist on a service: after a write that may have landed anyway, nothing goes in twice (audit
/// 2026-12-20, BUG-11). The Windows twin is PlaylistAddsTests.cs.
@MainActor
@Suite struct PlaylistAddingTests {
    private struct Failed: Error { var landed = false }

    /// A playlist on a service, whose requests can fail.
    @MainActor
    private final class Service {
        var entries: [String] = []
        var sends = 0
        /// The request of this number fails; `landed`: after its songs went in.
        var failing: [Int: Failed] = [:]
        var readable = true

        func send(_ songs: [String], _ range: Range<Int>) throws {
            sends += 1
            if let failure = failing[sends] {
                if failure.landed { entries += songs[range] }
                throw failure
            }
            entries += songs[range]
        }

        func read() throws -> [String] {
            guard readable else { throw Failed() }
            return entries
        }
    }

    private func add(_ songs: [String], with service: Service, adding: PlaylistAdding) async throws {
        try await adding.add(songs, to: "spotify:p1", send: { try service.send($0, $1) }, read: { try service.read() },
                             mayHaveLanded: { $0 is Failed })
    }

    @Test func theSecondBatchFailingThenAgainAddsEachSongOnce() async throws {
        let service = Service(), adding = PlaylistAdding()
        let songs = (0..<150).map { "s\($0)" }
        service.failing[2] = Failed()
        await #expect(throws: PlaylistAdding.Stopped.self) { try await add(songs, with: service, adding: adding) }
        #expect(service.entries.count == 100)
        try await add(songs, with: service, adding: adding)
        #expect(service.entries == songs)
    }

    @Test func aLostAnswerWhoseSongsArrivedIsDone() async throws {
        let service = Service()
        service.failing[1] = Failed(landed: true)
        try await add(["a", "b", "c"], with: service, adding: PlaylistAdding())
        #expect(service.entries == ["a", "b", "c"])
    }

    @Test func offlineAfterALostAnswerTheNextTryLooksFirst() async throws {
        let service = Service(), adding = PlaylistAdding()
        service.failing[1] = Failed(landed: true)
        service.readable = false
        await #expect(throws: Failed.self) { try await add(["a", "b", "c"], with: service, adding: adding) }
        service.readable = true
        try await add(["a", "b", "c"], with: service, adding: adding)
        #expect(service.entries == ["a", "b", "c"])
    }

    @Test func otherSongsStartAfresh() async throws {
        let service = Service(), adding = PlaylistAdding()
        service.failing[2] = Failed()
        await #expect(throws: PlaylistAdding.Stopped.self) { try await add((0..<150).map { "s\($0)" }, with: service, adding: adding) }
        try await add(["x", "y"], with: service, adding: adding)
        #expect(service.entries.count == 102)
    }
}
