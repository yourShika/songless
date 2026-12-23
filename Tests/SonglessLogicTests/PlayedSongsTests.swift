import Foundation
import Testing
@testable import SonglessLogic

/// Port of windows/tests/OpenMusic.Core.Tests/PlayedSongsTests.cs.
@Suite final class PlayedSongsTests {
    private final class Clock: @unchecked Sendable { var now = Date(timeIntervalSince1970: 1_800_000_000) }
    private struct Refused: Error {}

    private let folder = FileManager.default.temporaryDirectory.appendingPathComponent("songless-played-" + UUID().uuidString)
    private let clock = Clock()

    deinit { try? FileManager.default.removeItem(at: folder) }

    private func open(limit: Int64 = 1000, free: Int64 = .max) -> PlayedSongs {
        PlayedSongs(folder: folder, limit: limit, now: { [clock] in clock.now }, freeSpace: { _ in free })
    }

    private func song(_ id: String, _ provider: ProviderID = .youtubeMusic, length: Double? = 180) -> Track {
        Track(providerID: id, provider: provider, title: id, artists: [], duration: length)
    }

    private func keep(_ songs: PlayedSongs, _ id: String, bytes: Int = 300) async -> Bool {
        await songs.keep(song(id)) { folder in
            try Data(count: bytes).write(to: folder.appendingPathComponent(id + ".m4a"))
            return .init(file: id + ".m4a", bytes: Int64(bytes), duration: 181.5, loudnessDB: -3.5)
        }
    }

    @Test func aKeptSongPlaysFromItsFileAlsoAfterARestart() async {
        #expect(await keep(open(), "a"))
        let songs = open()
        let kept = songs.song(song("a"))
        #expect(kept?.entry.duration == 181.5 && kept?.entry.loudnessDB == -3.5)
        #expect(kept.map { songs.holds($0.url) } == true)
        #expect(!songs.holds(FileManager.default.temporaryDirectory.appendingPathComponent("a.m4a")))
        #expect(songs.song(song("b")) == nil)
    }

    /// An edited index: clearing the songs would delete what it leads to.
    @Test func aSongWhoseFileIsElsewhereIsNotTaken() throws {
        let own = folder.appendingPathComponent("own"), kept = own.appendingPathComponent("kept")
        try FileManager.default.createDirectory(at: kept, withIntermediateDirectories: true)
        for file in ["..", ".", "../own", ""] {
            try Data(#"[{"id":"youtubeMusic:a","file":"\#(file)","bytes":5,"used":0}]"#.utf8).write(to: kept.appendingPathComponent("played.json"))
            let songs = PlayedSongs(folder: kept, limit: 1000)
            #expect(songs.totalBytes == 0, "\(file)")
            songs.clear()
            #expect(FileManager.default.fileExists(atPath: kept.path), "\(file)")
        }
    }

    @Test func theLongestUnheardMakesRoom() async {
        let songs = open()
        for id in ["a", "b", "c"] {
            _ = await keep(songs, id)
            clock.now += 300
        }
        #expect(songs.song(song("a")) != nil) // heard again: "b" is the oldest now
        clock.now += 300
        _ = await keep(songs, "d")
        #expect(["a", "b", "c", "d"].map { songs.has(song($0)) } == [true, false, true, true])
        #expect(!FileManager.default.fileExists(atPath: folder.appendingPathComponent("b.m4a").path))
        #expect(songs.totalBytes <= songs.limit)
    }

    @Test func onlyWhatHelpsIsKept() async {
        let songs = open()
        #expect(songs.wants(song("a")))
        #expect(songs.wants(song("a", length: nil)))
        #expect(!songs.wants(song("a", .soundcloud)))
        #expect(!songs.wants(song("a", length: 3600)))
        _ = await keep(songs, "a")
        #expect(!songs.wants(song("a")))
        #expect(!open(limit: 0).wants(song("b")))
        // (That emptied the folder.) Larger than the limit, or hardly any space left.
        #expect(!(await keep(songs, "big", bytes: 5000)))
        #expect(!FileManager.default.fileExists(atPath: folder.appendingPathComponent("big.m4a").path))
        #expect(!(await keep(open(free: 1), "b")))
    }

    @Test func aFailedSongRests() async {
        let songs = open()
        #expect(!(await songs.keep(song("a")) { _ in throw Refused() }))
        #expect(!songs.wants(song("a")))
        clock.now += PlayedSongs.rest
        #expect(await keep(songs, "a"))
    }

    @Test func aDamagedFileGoesAndOthersStay() async throws {
        let songs = open()
        _ = await keep(songs, "a")
        _ = await keep(songs, "b")
        #expect(!songs.drop(song("a"), folder.appendingPathComponent("b.m4a")))
        #expect(!songs.drop(song("a"), URL(string: "https://example.com/a.m4a")!))
        #expect(songs.drop(song("a"), try #require(songs.song(song("a"))).url))
        #expect(songs.song(song("a")) == nil)
        #expect(songs.song(song("b")) != nil)
        #expect(!songs.wants(song("a"))) // not fetched again at once
    }

    @Test func turnedOffItIsEmptyAndStrayFilesGo() async throws {
        _ = await keep(open(), "a")
        try Data("x".utf8).write(to: folder.appendingPathComponent("half.m4a"))
        let songs = open()
        #expect(!FileManager.default.fileExists(atPath: folder.appendingPathComponent("half.m4a").path))
        #expect(songs.count == 1)
        songs.limit = 0
        #expect(songs.count == 0 && songs.totalBytes == 0)
        #expect(try FileManager.default.contentsOfDirectory(atPath: folder.path) == ["played.json"])
    }

    @Test func aDamagedListOnlyStartsOver() async throws {
        _ = await keep(open(), "a")
        try Data("{ not json".utf8).write(to: folder.appendingPathComponent("played.json"))
        #expect(open().count == 0)
    }
}
