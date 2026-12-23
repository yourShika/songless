import Foundation
import Testing
@testable import SonglessLogic

/// History and Recently Played show a recording once. The Windows twin is
/// windows/tests/OpenMusic.Core.Tests/HeardOnceTests.cs; both read Fixtures/heard-once.json.
@Suite struct HeardOnceTests {
    private struct Cases: Decodable {
        struct Song: Decodable {
            var track: Track
            init(from decoder: any Decoder) throws {
                var c = try decoder.unkeyedContainer()
                let service = try c.decode(ProviderID.self), id = try c.decode(String.self)
                let title = try c.decode(String.self), artist = try c.decode(String.self)
                track = song(title, artist, duration: try c.decode(Double.self), provider: service, id: id)
                if !c.isAtEnd { track.extra["substituteFor"] = try c.decode(String.self) }
            }
        }
        struct Row: Decodable {
            var row: HeardOnce.Row
            init(from decoder: any Decoder) throws {
                var c = try decoder.unkeyedContainer()
                row = HeardOnce.Row(shown: try c.decode(Int.self), places: try c.decode([Int].self))
            }
        }
        struct Day: Decodable { var name: String, main: String, songs: [Song], rows: [Row] }
        struct Heard: Decodable { var song: Song, from: [String]?, remembered: Bool }
        struct Shelf: Decodable { var name: String, main: String, limit: Int, heard: [Heard], tiles: [String] }
        var rows: [Day], shelf: [Shelf]
    }

    private func cases() throws -> Cases { try JSONDecoder().decode(Cases.self, from: fixture("heard-once")) }

    @Test func aDayOfHistoryShowsARecordingOnce() throws {
        for test in try cases().rows {
            #expect(HeardOnce.rows(test.songs.map(\.track), main: ProviderID(rawValue: test.main)) == test.rows.map(\.row), "\(test.name)")
        }
    }

    @Test func recentlyPlayedShowsASongOnce() throws {
        for test in try cases().shelf {
            let heard = test.heard.map { heard in
                let song = heard.song.track
                let tile: MediaItem = heard.from.map { from in
                    let service = ProviderID(rawValue: from[1])!
                    return from[0] == "album" ? .album(Album(providerID: from[2], provider: service, title: from[3], artists: song.artists))
                        : .playlist(Playlist(providerID: from[2], provider: service, title: from[3]))
                } ?? .track(song)
                return HeardOnce.Heard(song: song, tile: tile, isRemembered: heard.remembered)
            }
            #expect(HeardOnce.shelf(heard, main: ProviderID(rawValue: test.main), limit: test.limit).map(\.id) == test.tiles, "\(test.name)")
        }
    }
}
