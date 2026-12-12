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
