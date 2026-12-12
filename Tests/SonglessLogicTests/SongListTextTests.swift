import Foundation
import Testing
@testable import SonglessLogic

/// Songs out of text and screenshots. The Windows twin is windows/tests/OpenMusic.Core.Tests/SongListTextTests.cs; both
/// read Fixtures/song-lists.json (made-up songs, places as text recognition gives them).
@Suite struct SongListTextTests {
    private struct Cases: Decodable {
        struct Song: Decodable { var artist: String; var title: String; var duration: Double?; var album: String; var link: String }
        struct Line: Decodable { var text: String; var x: Double; var y: Double; var width: Double; var height: Double }
        struct Case: Decodable {
            var name: String
            var text: String?
            var lines: [Line]?
            var titleFirst: Bool?
            var listName: String?
            var songs: [Song]
            var wanted: [PlaylistFileEntry] {
                songs.map { PlaylistFileEntry(title: $0.title, artist: $0.artist, album: $0.album, duration: $0.duration, link: $0.link) }
            }
        }
        var texts: [Case]
        var pictures: [Case]
    }

    private let cases: Cases
    init() throws { cases = try JSONDecoder().decode(Cases.self, from: fixture("song-lists")) }

    @Test func texts() {
        for c in cases.texts {
            let found = SongListText.parse(c.text ?? "", titleFirst: c.titleFirst ?? false)
            #expect(found.songs == c.wanted, "\(c.name)")
            #expect(found.name == c.listName, "\(c.name)")
        }
    }

    @Test func pictures() {
        for c in cases.pictures {
            let found = SongListText.parse((c.lines ?? []).map { SeenLine(text: $0.text, x: $0.x, y: $0.y, width: $0.width, height: $0.height) })
            #expect(found.songs == c.wanted, "\(c.name)")
            #expect(found.name == c.listName, "\(c.name)")
        }
    }

    /// The lines shown for checking read back as the same songs.
    @Test func textReadsBack() {
        let songs = [PlaylistFileEntry(title: "Paper Moon", artist: "Blue Foxes", duration: 185), PlaylistFileEntry(title: "Nacht - Live", artist: "Duo X"),
                     PlaylistFileEntry(title: "Regen"), PlaylistFileEntry(title: "B", artist: "A")]
        #expect(SongListText.parse(SongListText.text(of: songs)).songs == songs)
        #expect(SongListText.joined(songs, Array(songs.dropFirst())).count == 4)
    }

    @Test func listedSongsAreTold() {
        let track = Track(listed: PlaylistFileEntry(title: "Paper Moon", artist: "Blue Foxes, Anna & Kim"), service: .spotify)
        #expect(track.isListed)
        #expect(track.artists.map(\.name) == ["Blue Foxes", "Anna", "Kim"])
        #expect(!song("A", "B").isListed)
    }
}
