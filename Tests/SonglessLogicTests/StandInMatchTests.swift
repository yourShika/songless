import Foundation
import Testing
@testable import SonglessLogic

/// Which YouTube Music copy stands in for a song (audit 2026-12-20, BUG-09). The Windows twin is
/// windows/tests/OpenMusic.Core.Tests/StandInMatchTests.cs; both read Fixtures/stand-in-matches.json.
@Suite struct StandInMatchTests {
    struct File: Decodable { var cases: [Case] }
    struct Case: Decodable {
        var name: String
        var song: Song
        var candidates: [Candidate]
        var plays: String?
    }
    struct Song: Decodable {
        var title: String
        var seconds: Double?
        init(from decoder: any Decoder) throws {
            var c = try decoder.unkeyedContainer()
            title = try c.decode(String.self)
            seconds = try c.decodeIfPresent(Double.self)
        }
    }
    struct Candidate: Decodable {
        var title: String, artist: String
        var seconds: Double?
        init(from decoder: any Decoder) throws {
            var c = try decoder.unkeyedContainer()
            title = try c.decode(String.self)
            artist = try c.decode(String.self)
            seconds = try c.decodeIfPresent(Double.self)
        }
    }

    @Test func theStandInIsTheSameRecording() throws {
        for test in try JSONDecoder().decode(File.self, from: fixture("stand-in-matches")).cases {
            let target = song(test.song.title, "Artist", duration: test.song.seconds, provider: .spotify)
            let candidates = test.candidates.map { song($0.title, $0.artist, duration: $0.seconds) }
            let best = StandInMatch.best(candidates, for: target, lengthSlack: 10)
            #expect(best?.title == test.plays, "\(test.name)")
        }
    }

    @Test func everyVersionCanBeChosen() {
        let target = song("Song", "Artist", duration: 200, provider: .spotify)
        let found = [song("Song (Live)", "Artist", duration: 260), song("Other Song", "Artist", duration: 200),
                     song("Song (Instrumental)", "Artist", duration: 200), song("Song", "Artist", duration: 205),
                     song("Song", "Somebody", duration: 200)]
        // The same recording first, then the others by length; another song or artist isn't offered.
        #expect(StandInMatch.choices(found, for: target).map(\.title) == ["Song", "Song (Instrumental)", "Song (Live)"])
    }
}
