import Foundation
import Testing
@testable import SonglessLogic

/// One search's songs from every service (audit 2026-12-20, BUG-09 and UX-04). The Windows twin is
/// windows/tests/OpenMusic.Core.Tests/SearchMergeTests.cs; both read Fixtures/search-merge.json.
@Suite struct SearchMergeTests {
    struct File: Decodable { var cases: [Case] }
    struct Case: Decodable {
        var name: String
        var services: [Service]
        var rows: [String]
    }
    struct Service: Decodable {
        var tracks: [Track]
        init(from decoder: any Decoder) throws {
            var c = try decoder.unkeyedContainer()
            let provider = ProviderID(rawValue: try c.decode(String.self))!
            var songs = try c.nestedUnkeyedContainer()
            var tracks: [Track] = []
            while !songs.isAtEnd {
                var s = try songs.nestedUnkeyedContainer()
                let id = try s.decode(String.self), title = try s.decode(String.self), artist = try s.decode(String.self)
                var track = song(title, artist, duration: try s.decodeIfPresent(Double.self), provider: provider, id: id)
                if !s.isAtEnd { track.isPlayable = try s.decode(Bool.self) }
                tracks.append(track)
            }
            self.tracks = tracks
        }
    }

    @Test func servicesTakeTurnsAndOneRecordingIsOneRow() throws {
        for test in try JSONDecoder().decode(File.self, from: fixture("search-merge")).cases {
            let merged = SearchMerge.merge(test.services.map { SearchResults(tracks: $0.tracks) })
            let rows = merged.tracks.map { t in t.id + (t.extra["alsoOn"].map { " +" + $0 } ?? "") }
            #expect(rows == test.rows, "\(test.name)")
        }
    }
}
