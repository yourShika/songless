import Foundation
import Testing
@testable import SonglessHubKit

/// The records of what is suggested and what isn't (collections `block`, `find`, `daily`). C# twin: the records in
/// SuggestionTests.cs.
@MainActor
@Suite struct SuggestionRecordsTests {
    private let song = HubTrack(id: "1", provider: "youtubeMusic", title: "Espresso", artists: [HubArtist(name: "Sabrina Carpenter")])

    private func store(private isPrivate: Bool = false) -> SharedRecordStore {
        let store = SharedRecordStore(directory: nil, now: { 1000 })
        store.isPrivate = { isPrivate }
        store.adopt(hub: "hub", seen: 0)
        return store
    }

    @Test func theyReachTheOtherDevice() {
        let mine = store(), other = store()
        #expect(mine[.block].set(BlockRecord(track: song, at: 5), for: "song:youtubeMusic:1").isDone)
        #expect(mine[.find].set(FindRecord(track: song, at: 7, state: .gone), for: "youtubeMusic:1").isDone)
        #expect(mine[.daily].set(DailyMixRecord(tracks: [song], fresh: ["youtubeMusic:1"], at: 9), for: "2026-03-14").isDone)
        other.apply(mine.pending(hubNow: 1000, limit: .max))
        #expect(other[.block]["song:youtubeMusic:1"]?.track?.title == "Espresso")
        #expect(other[.find]["youtubeMusic:1"]?.state == .gone)
        #expect(other[.daily]["2026-03-14"]?.fresh == ["youtubeMusic:1"])
    }

    /// What a later version writes: a state nobody knows, a wrong time.
    @Test func theyAreReadForgivingly() throws {
        let find = try JSONDecoder().decode(FindRecord.self, from: Data(#"{"track":{"id":"1","provider":"tape","title":"T"},"at":"soon","state":"archived"}"#.utf8))
        #expect(find.state == .kept && find.at == 0)
        let block = try JSONDecoder().decode(BlockRecord.self, from: Data(#"{"track":7,"name":{},"at":1e300}"#.utf8))
        #expect(block == BlockRecord(at: 0))
    }

    @Test func aPrivateSessionRemembersNothing() {
        let store = store(private: true)
        #expect(store[.find].set(FindRecord(track: song, at: 1), for: "youtubeMusic:1") == .paused)
        #expect(store[.daily].set(DailyMixRecord(tracks: [song], fresh: [], at: 1), for: "d") == .paused)
        // Blocking is the listener's own doing.
        #expect(store[.block].set(BlockRecord(track: song, at: 1), for: "song:x").isDone)
    }
}
