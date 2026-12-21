import Foundation
import Testing
@testable import SonglessLogic

/// A song that can't be read (a damaged entry) costs only itself: in mixes.json and in a
/// backup (audit 2026-12-20, BUG-27). The Windows twin is ASongThatCantBeReadCostsOnlyItself in BackupTests.cs.
@Suite struct BackupLeniencyTests {
    /// Track has no optional `extra`: a song as the iPhone writes it carries it, empty or not.
    private let good = #"{"artists":[{"name":"A"}],"extra":{},"isExplicit":false,"isPlayable":true,"provider":"youtubeMusic","providerID":"y1","title":"One"}"#
    /// Damaged: a null where Track needs a value.
    private let foreign = #"{"artists":[{"name":"A"}],"extra":{},"isExplicit":false,"isPlayable":true,"provider":"spotify","providerID":"z1","title":null}"#

    @Test func aSongThatCantBeReadCostsOnlyItsPlace() throws {
        let json = """
            [{"created":"2026-11-01T10:00:00Z","id":"6A1F3C2E-0B7D-4E59-9C4A-1D2E3F405162","title":"Mine","updated":"2026-11-02T10:00:00Z",
              "about":"Words","tracks":[\(good),\(foreign)]},
             {"id":"not a uuid","title":"Broken","tracks":[]},
             {"created":"2026-11-01T10:00:00Z","id":"7B2F3C2E-0B7D-4E59-9C4A-1D2E3F405163","title":"Fine","updated":"2026-11-01T10:00:00Z","tracks":[\(good)]}]
            """
        let read = LenientMix.read(try Mix.decoder.decode([LenientMix].self, from: Data(json.utf8)))
        #expect(read.mixes.map(\.title) == ["Mine", "Fine"])
        #expect(read.mixes[0].tracks.map(\.providerID) == ["y1"])
        #expect(read.mixes[0].about == "Words")
        #expect(read.mixes[0].updated == utc("2026-11-02T10:00:00Z"))
        #expect(read.unreadablePlaylists == 1)
        #expect(read.unreadableSongs == 1)
    }

    @Test func aListReadEntryByEntryKeepsTheRest() throws {
        let songs = try JSONDecoder().decode([LenientEntry<Track>].self, from: Data("[\(foreign),\(good),7]".utf8))
        #expect(songs.compactMap(\.value).map(\.providerID) == ["y1"])
        #expect(songs.count == 3)
    }
}
