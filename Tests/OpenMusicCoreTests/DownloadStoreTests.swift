import Foundation
import Testing
@testable import OpenMusicCore

/// The index is written a moment after the songs came, once for many: what the next launch reads must still be right.
struct DownloadStoreTests {
    let folder = FileManager.default.temporaryDirectory.appending(path: "openmusic-tests/downloads-\(UUID().uuidString)")

    private func song(_ number: Int) throws -> DownloadedSong {
        let file = "song\(number).m4a"
        try Data([1]).write(to: folder.appending(path: file))
        return DownloadedSong(track: Track(providerID: "\(number)", provider: .youtubeMusic, title: "Song \(number)"), source: nil, file: file, bytes: 1)
    }

    @Test func manySongsAreAllThereAfterAFlush() throws {
        let store = DownloadStore(folder: folder)
        for number in 0..<300 { store.save(try song(number)) }
        #expect(store.count == 300)
        #expect(store.flush())
        #expect(DownloadStore(folder: folder).count == 300)
    }

    @Test func aRemovedSongStaysRemovedWithoutAFlushToo() throws {
        let store = DownloadStore(folder: folder)
        let songs = try (0..<5).map(song)
        for song in songs { store.save(song) }
        store.flush()
        store.remove([songs[0].id, songs[1].id])
        // As after the app ended before the index was written: the files are gone.
        #expect(DownloadStore(folder: folder).count == 3)
        store.flush()
        let next = DownloadStore(folder: folder)
        #expect(Set(next.all.map(\.id)) == Set(songs[2...].map(\.id)))
        store.removeAll()
        store.flush()
        #expect(DownloadStore(folder: folder).count == 0)
    }

    /// An edited index or list of downloads: removing the song would delete the file it leads to.
    @Test func aSongWhoseFileIsElsewhereIsNotTaken() throws {
        let own = folder.deletingLastPathComponent().appending(path: "own-\(UUID().uuidString).json")
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        try Data([1]).write(to: own)
        defer { try? FileManager.default.removeItem(at: own) }
        var stray = try song(1)
        stray.file = "../" + own.lastPathComponent
        try JSONEncoder().encode([stray, try song(2)]).write(to: folder.appending(path: "index.json"))
        let store = DownloadStore(folder: folder)
        store.adopt([stray])
        #expect(store.all.map(\.track.providerID) == ["2"])
        store.removeAll()
        #expect(FileManager.default.fileExists(atPath: own.path))
    }

    /// An older version saved an 8D edit for a song: it isn't played and doesn't pass for the song, and its file stays until the
    /// song is saved again.
    @Test func aFileWithAnotherVersionIsKeptButNotPlayed() throws {
        func saved(_ number: Int, copy title: String?) throws -> DownloadedSong {
            var song = try song(number)
            song.track = Track(providerID: "store-\(number)", provider: .spotify, title: "Quiet Harbour", artists: [ArtistRef(name: "Lena Fuchs")], duration: 200)
            song.source = title.map { Track(providerID: "store-copy-\(number)", provider: .youtubeMusic, title: $0, artists: song.track.artists, duration: 200) }
            return song
        }
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        let songs = [try saved(1, copy: "Quiet Harbour"), try saved(2, copy: "Quiet Harbour (8D Audio)"), try saved(3, copy: nil)]
        try JSONEncoder().encode(songs).write(to: folder.appending(path: "index.json"))
        let store = DownloadStore(folder: folder)
        let wrong = songs[1]
        #expect(songs.map { store.holdsAnotherVersion($0.id) } == [false, true, false])
        #expect(store.count == 3 && store.song(wrong.id) != nil && store.playableSong(wrong.id) == nil)
        #expect(songs.map { store.playableStream(for: $0.track) != nil } == [true, false, true])
        #expect(FileManager.default.fileExists(atPath: store.fileURL(wrong.file).path))
        // Saved again, with the right one.
        store.save(try saved(2, copy: "Quiet Harbour (Official Audio)"))
        #expect(!store.holdsAnotherVersion(wrong.id) && store.playableStream(for: wrong.track) != nil)
        store.removeAll()
    }
}
