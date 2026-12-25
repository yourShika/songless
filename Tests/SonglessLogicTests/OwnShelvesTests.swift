import Foundation
import Testing
@testable import SonglessLogic

/// Albums of Your Files, and where the iPhone's copies go. The Windows twin of the first is OwnShelvesTests.cs.
struct OwnShelvesTests {
    private struct Cases: Decodable {
        struct Case: Decodable {
            struct Song: Decodable { var title: String, artists: [String], album: String?, albumArtist: String?, path: String }
            var name: String, android: Bool?, songs: [Song], expect: [[String]]
        }
        var cases: [Case]
    }

    @Test func albumsAsTheSharedCasesSay() throws {
        let cases = try JSONDecoder().decode(Cases.self, from: fixture("own-albums")).cases
        #expect(cases.count >= 9)
        for c in cases where c.android != true {
            let songs = c.songs.enumerated().map { at, s in
                var song = OwnSong(id: "local:\(at)", print: "\(at)", title: s.title)
                (song.artists, song.album, song.albumArtist) = (s.artists, s.album, s.albumArtist)
                let parts = s.path.split(separator: "/", maxSplits: 1, omittingEmptySubsequences: false).map(String.init)
                song.places = [OwnPlace(root: parts[0], path: parts[1], size: 1, changed: 1)]
                return song
            }
            var order: [String] = [], albums: [String: [String]] = [:]
            for (song, key) in zip(songs, OwnShelves.albums(songs)) {
                guard let key else { continue }
                if albums[key] == nil { order.append(key) }
                albums[key, default: []].append(song.title)
            }
            #expect(order.map { albums[$0]! } == c.expect, "\(c.name)")
            // Opened from one of its songs or its artist, an album has the key it has in the list of all.
            #expect(songs.map { OwnShelves.album(of: $0, in: songs) } == OwnShelves.albums(songs), "\(c.name)")
        }
    }

    // MARK: Copies

    private static func print(_ letter: String) -> String { String(repeating: letter, count: 40) }

    private func library(_ songs: [(print: String, path: String, state: String, root: String)]) throws -> OwnLibrary {
        let entries = songs.map { s -> [String: Any] in
            ["id": "local:" + Self.print(s.print), "print": Self.print(s.print), "title": s.print, "artists": [String](), "state": s.state, "places": [["root": s.root, "path": s.path, "size": 1, "changed": 1]]]
        }
        let roots = ["copies", "documents"].map { ["id": $0, "kind": $0, "name": $0] }
        let library = try OwnLibrary.decode(JSONSerialization.data(withJSONObject: ["version": 1, "roots": roots, "songs": entries])).value
        #expect(library.songs.all.count == songs.count)
        return library
    }

    @Test func twoSongsNeverShareTheFileOfTheirLyrics() throws {
        var copies = OwnCopies(try library([("a", "Album/01.mp3", "ok", "copies")]), root: "copies")
        #expect(copies.reserve("Album/01.m4a", print: Self.print("b")) == "Album/01 2.m4a")
        #expect(copies.reserve("album/01.FLAC", print: Self.print("c")) == "album/01 3.FLAC")
        #expect(copies.reserve("01.mp3", print: Self.print("d")) == "01.mp3")
        #expect(copies.reserve("02.mp3", print: nil) == "02.mp3")
        #expect(copies.reserve("02.flac", print: nil) == "02 2.flac")
    }

    @Test func aSongAddedAgainGoesWhereItsCopyIs() throws {
        var copies = OwnCopies(try library([("a", "01.mp3", "ok", "copies"), ("b", "02.mp3", "ok", "documents")]), root: "copies")
        #expect(copies.song(Self.print("a")) == "local:" + Self.print("a") && copies.song(Self.print("b")) == "local:" + Self.print("b") && copies.song(Self.print("c")) == nil)
        #expect(copies.copy(Self.print("a"))?.path == "01.mp3" && copies.copy(Self.print("b")) == nil)
        #expect(copies.reserve("Other/x.mp3", print: Self.print("a")) == "01.mp3")
        // The same song twice in one selection: only one of them replaces the copy.
        #expect(copies.copy(Self.print("a")) == nil && copies.song(Self.print("a")) == "local:" + Self.print("a"))
    }

    @Test func theSameSoundTwiceInAFolderLeavesTheCopyAlone() throws {
        var copies = OwnCopies(try library([("a", "01.mp3", "ok", "copies")]), root: "copies")
        copies.keep(Self.print("a"))
        #expect(copies.copy(Self.print("a")) == nil && copies.song(Self.print("a")) != nil)
        #expect(copies.reserve("01.mp3", print: Self.print("b")) == "01 2.mp3")
    }

    @Test func thePlaceOfADamagedOrMissingSongIsKeptForIt() throws {
        var copies = OwnCopies(try library([("a", "01.mp3", "damaged", "copies"), ("b", "02.mp3", "missing", "copies")]), root: "copies")
        #expect(copies.song(Self.print("a")) == nil)
        #expect(copies.reserve("01.mp3", print: Self.print("c")) == "01 2.mp3")
        #expect(copies.reserve("01.mp3", print: Self.print("a")) == "01.mp3")
        #expect(copies.reserve("02.mp3", print: Self.print("d")) == "02 2.mp3")
        #expect(copies.reserve("02.mp3", print: Self.print("b")) == "02.mp3")
    }
}
