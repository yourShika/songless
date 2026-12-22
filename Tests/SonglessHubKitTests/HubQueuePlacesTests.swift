import Foundation
import Testing
@testable import SonglessHubKit

/// The commands a device announces and the queue they work on.
@Suite struct HubQueuePlacesTests {
    // The same cases as the hub's AnnouncedCommandTests.
    @Test(arguments: [
        ("a b c d", 2, "c", 2),
        ("a b c d", 3, "c", 2),
        ("a b c b d", 2, "b", 1),
        ("a b c d b", 3, "b", 4),
        ("a b", 9, "a", 0),
        ("a b", 1, "z", nil),
        ("", 0, "a", nil),
    ] as [(String, Int, String, Int?)])
    func anEntryIsFoundByPlaceAndSong(queue: String, index: Int, song: String, expected: Int?) {
        #expect(HubQueuePlaces.find(queue.split(separator: " ").map(String.init), index: index, song: song) == expected)
    }

    // The same cases as the hub's AnnouncedCommandTests.
    @Test(arguments: [
        (0, false, []),
        (1, true, [0..<1]),
        (500, false, [0..<500]),
        (1200, false, [0..<500, 500..<1000, 1000..<1200]),
        (1200, true, [1000..<1200, 500..<1000, 0..<500]),
    ] as [(Int, Bool, [Range<Int>])])
    func aLongListGoesInPieces(count: Int, next: Bool, expected: [Range<Int>]) {
        #expect(HubQueuePlaces.pieces(count, next: next) == expected)
    }

    // The same cases as the hub's AnnouncedCommandTests.
    @Test(arguments: [
        (10, 4, 0..<10),
        (1000, 0, 0..<401),
        (1000, 500, 450..<901),
        (1000, 999, 949..<1000),
        (1, 0, 0..<1),
        (3, 9, 0..<3),
        (0, 0, 0..<0),
    ] as [(Int, Int, Range<Int>)])
    func aQueueTravelsAroundItsSong(count: Int, index: Int, expected: Range<Int>) {
        #expect(HubQueuePlaces.window(count, index: index, before: 50, after: 400) == expected)
    }

    // The same steps as the hub's AnnouncedCommandTests.
    @Test func anEntryIsRemovedOnce() {
        func queue(_ songs: String) -> [String] { songs.split(separator: " ").map(String.init) }
        var removals = HubPendingRemovals()
        let first = removals.add("a#1", song: "a", queue: queue("b a c a"))
        #expect(first)
        let twice = removals.add("a#1", song: "a", queue: queue("b a c a"))
        #expect(!twice)
        removals.update(queue("b a c a")) // something else changed there
        #expect(removals.contains("a#1"))
        removals.update(queue("a c a"))
        #expect(removals.contains("a#1"))
        removals.update(queue("c a")) // gone: what is first now is the other copy
        #expect(!removals.contains("a#1"))
        let other = removals.add("a#1", song: "a", queue: queue("c a"))
        #expect(other)
        removals.drop("a#1") // it failed
        #expect(!removals.contains("a#1"))
    }

    private func track(_ id: String) -> HubTrack { HubTrack(id: id, provider: "spotify", title: id.uppercased()) }

    @Test func upcomingSongsKnowTheirPlaceInTheWholeQueue() {
        let window = HubQueueSnapshot(tracks: ["a", "b", "c", "d"].map(track), index: 1, total: 50, start: 20)
        let state = HubPlaybackState(track: track("b"), positionMs: 0, isPlaying: true, queue: window)
        #expect(state.upcoming.map(\.track.id) == ["c", "d"])
        #expect(state.upcoming.map(\.index) == [22, 23])
        #expect(state.upcomingBeyond == 26)

        // An older app's queue can be looked at, not changed.
        let old = HubPlaybackState(track: track("b"), positionMs: 0, isPlaying: true,
                                   queue: HubQueueSnapshot(tracks: ["a", "b", "c"].map(track), index: 1, total: 3))
        #expect(old.upcoming.map(\.index) == [nil])
        #expect(old.upcomingBeyond == 0)
        #expect(HubPlaybackState(track: track("b"), positionMs: 0, isPlaying: true).upcoming.isEmpty)
    }

    @Test func aDeviceRunsWhatItAnnounces() throws {
        let json = #"{"id":"pc","name":"Desktop","kind":"pc","online":true,"lastSeenAt":1,"pairedAt":2,"commands":["like","somethingNew"]}"#
        let device = try JSONDecoder().decode(HubDeviceView.self, from: Data(json.utf8))
        #expect(device.runs(HubCommandKind.like))
        #expect(device.runs(HubCommandKind.seek))
        #expect(!device.runs(HubCommandKind.queueNext))
        let old = try JSONDecoder().decode(HubDeviceView.self, from: Data(#"{"id":"pc"}"#.utf8))
        #expect(old.commands == nil)
        #expect(HubCommandKind.announced.allSatisfy { !old.runs($0) })
    }

    @Test func theStateCarriesLikeOfferAndStart() throws {
        let json = #"{"positionMs":1,"isPlaying":false,"liked":true,"offered":true,"queue":{"tracks":[],"index":0,"total":9,"start":4}}"#
        let state = try JSONDecoder().decode(HubPlaybackState.self, from: Data(json.utf8))
        #expect(state.liked == true)
        #expect(state.offered == true)
        #expect(state.queue?.start == 4)
    }

    @Test func newCommandsCarryOnlyTheirFields() throws {
        func fields(_ command: HubCommand) throws -> Set<String> {
            let object = try JSONSerialization.jsonObject(with: JSONEncoder().encode(command)) as? [String: Any]
            return Set(try #require(object).keys)
        }
        #expect(try fields(.setShuffle(true)) == ["kind", "shuffle"])
        #expect(try fields(.setRepeat("one")) == ["kind", "repeat"])
        #expect(try fields(.like(track("a"), false)) == ["kind", "track", "liked"])
        #expect(try fields(.queueNext([track("a")])) == ["kind", "tracks"])
        #expect(try fields(.playIndex(3, track("a"))) == ["kind", "index", "track"])
        #expect(try fields(.queueRemove(3, track("a"))) == ["kind", "index", "track"])
        #expect(HubCommand.queueAdd(Array(repeating: track("a"), count: 700)).tracks?.count == 500)
    }
}
