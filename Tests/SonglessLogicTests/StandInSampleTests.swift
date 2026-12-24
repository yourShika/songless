import Foundation
import Testing
@testable import SonglessLogic

/// Titles as uploads really have them: whether the one hit there is stands in. The Windows twin is
/// windows/tests/OpenMusic.Core.Tests/StandInSampleTests.cs; both read Fixtures/stand-in-sample.json.
@Suite struct StandInSampleTests {
    struct File: Decodable { var pairs: [Pair] }
    struct Pair: Decodable, CustomTestStringConvertible {
        var name: String, song: StandInRulesTests.Song, hit: StandInRulesTests.Hit, same: Bool
        var testDescription: String { name }
    }

    static let pairs = (try? JSONDecoder().decode(File.self, from: fixture("stand-in-sample")).pairs) ?? []

    @Test func thereAreSome() { #expect(!Self.pairs.isEmpty) }

    @Test(arguments: pairs) func theHitStandsInOrNot(_ pair: Pair) {
        let hit = Track(providerID: "hit", provider: .youtubeMusic, title: pair.hit.title, artists: pair.hit.artists.map { ArtistRef(name: $0) },
                        duration: pair.hit.seconds, extra: ["musicVideoType": "MUSIC_VIDEO_TYPE_" + pair.hit.type])
        #expect((StandInRules.best([hit], for: pair.song.track) != nil) == pair.same)
    }
}
