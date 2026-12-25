import Foundation
import Testing
@testable import OpenMusicCore

/// The versions Choose Lyrics… offers, and the tracklists kept from descriptions. The Windows twin:
/// windows/tests/OpenMusic.Core.Tests/LyricsVersionsTests.cs.
@Suite struct LyricsVersionsTests {
    private func synced(_ id: Int, _ length: Double?) -> LRCLibClient.Record { .init(id: id, duration: length, syncedLyrics: "[00:01.00]first test line") }
    private func plain(_ id: Int, _ length: Double?) -> LRCLibClient.Record { .init(id: id, duration: length, plainLyrics: "first test line") }

    @Test func choicesPutTheSameLengthFirst() {
        let records = [plain(1, 200), synced(2, 240), synced(3, 208), synced(4, 202), .init(id: 5, duration: 200), synced(4, 202), plain(6, 207)]
        #expect(LRCLibClient.choices(in: records, duration: 200).map(\.id) == [4, 1, 3, 6, 2])
        // Without a length: synced before plain, otherwise as LRCLIB sorted them.
        #expect(LRCLibClient.choices(in: records, duration: nil).map(\.id) == [2, 3, 4, 1, 6])
    }

    @Test func asksForOneVersionAndForWords() async throws {
        let client = LRCLibClient { request in
            switch request.url!.path {
            case "/api/get/7": (200, Data(#"{"id":7,"syncedLyrics":"[00:01.00]first test line"}"#.utf8))
            case "/api/search": (200, Data(#"[{"id":8,"plainLyrics":"first test line"}]"#.utf8))
            default: (404, Data("{}".utf8))
            }
        }
        #expect(try await client.get(id: 7)?.id == 7)
        #expect(try await client.get(id: 9) == nil)
        #expect(try await client.search(text: "sample words").map(\.id) == [8])
    }

    @MainActor private final class Asked {
        var paths: [String] = []
    }

    /// A Private Session begins while LRCLIB answers the first request for one of the listener's files.
    @MainActor @Test func aLookupForAnOwnFileEndsBetweenTwoRequests() async throws {
        let asked = Asked()
        let client = LRCLibClient { request in
            let path = request.url!.path
            await MainActor.run { asked.paths.append(path) }
            return (404, Data("{}".utf8))
        }
        await #expect(throws: OwnLookup.Ended.self) {
            try await OwnLookup.$mayAsk.withValue({ asked.paths.isEmpty }) {
                try await client.lyrics(title: "Test Song", artist: "Test Artist", album: "Test Album", duration: 200)
            }
        }
        #expect(asked.paths == ["/api/get"])
        // A service's song: both.
        #expect(try await client.lyrics(title: "Test Song", artist: "Test Artist", album: "Test Album", duration: 200) == nil)
        #expect(asked.paths == ["/api/get", "/api/get", "/api/search"])
    }

    @MainActor @Test func tracklistsAreKeptButNotPrivateOnes() {
        func list(_ titles: String...) -> Tracklist {
            Tracklist(entries: titles.enumerated().map { TracklistEntry(start: Double($0.offset) * 300, title: $0.element, artist: nil) })
        }
        let store = TracklistStore(file: nil)
        store.put(list("First", "Second"), for: "youtubeMusic:a")
        store.isPrivate = { true }
        store.put(list("Secret"), for: "youtubeMusic:b")
        // A set from before, heard again: its list is kept as it was.
        store.put(list("First", "Second", "Third"), for: "youtubeMusic:a")
        #expect(store.tracklist(for: "youtubeMusic:b")?.entries.first?.title == "Secret")
        store.dropPrivate()
        #expect(store.tracklist(for: "youtubeMusic:b") == nil)
        #expect(store.tracklist(for: "youtubeMusic:a") == list("First", "Second"))
        store.isPrivate = { false }
        for i in 0...TracklistStore.cap { store.put(list("Song"), for: "youtubeMusic:\(i)", at: Date(timeIntervalSince1970: Double(i) * 60)) }
        #expect(store.tracklist(for: "youtubeMusic:0") == nil)
    }
}
