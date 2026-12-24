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

    private func copy(_ id: String, _ title: String, _ channel: String, type: String = "UGC", duration: Double = 200) -> Track {
        Track(providerID: id, provider: .youtubeMusic, title: title, artists: [ArtistRef(name: channel)], duration: duration,
              extra: ["musicVideoType": "MUSIC_VIDEO_TYPE_" + type])
    }
    private let song = Track(providerID: "s", provider: .spotify, title: "Some Song", artists: [ArtistRef(name: "Artist")], duration: 200)

    /// What the app looks with when `copy` plays and its song is only known from it (a queue from before); else the queue has the
    /// song itself (`PlayerController.song(for:)`).
    private func asked(_ copy: Track) -> Track { StandInMatch.original(of: StandInMatch.standIn(copy, for: song))! }

    private func picked(from hits: [Track], playing: Track) -> [String] {
        StandInMatch.choices(hits, for: asked(playing)).map(\.providerID)
    }

    /// An 8D copy plays, and the listener opens the version picker to get away from it: the song itself comes first.
    @Test func thePickerPutsTheSongFirstNotWhatIsLikeTheCopyThatPlays() {
        let edit = copy("8d", "Some Song (8D Audio)", "Artist")
        #expect(picked(from: [edit, copy("plain", "Some Song", "Artist", type: "ATV")], playing: edit) == ["plain", "8d"])
    }

    /// A copy from somebody else's channel plays: the picker offers the artist's own song, too.
    @Test func thePickerOffersTheArtistsSongWhileAnUploadPlays() {
        #expect(picked(from: [copy("plain", "Some Song", "Artist", type: "ATV")], playing: copy("up", "Artist - Some Song (Official Audio)", "Fan Uploads")) == ["plain"])
    }

    /// "Automatic" after an edit was picked: the artist is read from the upload's title, not from its channel.
    @Test(arguments: [("Artist - Some Song (8D Audio)", "8D Tunes", 200.0), ("Some Song - Artist (Slowed)", "Fan Uploads", 240.0)])
    func automaticFindsTheSongAgain(_ title: String, _ channel: String, _ seconds: Double) {
        #expect(StandInMatch.best([copy("plain", "Some Song", "Artist", type: "ATV")], for: asked(copy("edit", title, channel, duration: seconds))) != nil)
    }
}
