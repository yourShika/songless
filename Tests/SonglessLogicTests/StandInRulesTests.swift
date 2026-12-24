import Foundation
import Testing
@testable import SonglessLogic

/// Which recording may stand in for a song that can't play. The Windows twin is
/// windows/tests/OpenMusic.Core.Tests/StandInRulesTests.cs; both read Fixtures/stand-in-rules.json.
@Suite struct StandInRulesTests {
    struct File: Decodable {
        var versions: [Said]
        var queries: [Search]
        var matches: [Match]
        var descriptions: [Description]
    }
    struct Said: Decodable { var title: String, artists: [String]?, album: String?, versions: Set<SongMatching.Version> }
    struct Song: Decodable {
        var title: String, artists: [String], uploader: Bool?, seconds: Double?

        var track: Track {
            Track(providerID: "song", provider: uploader == true ? .soundcloud : .spotify, title: title, artists: artists.map { ArtistRef(name: $0) }, duration: seconds)
        }
    }
    struct Search: Decodable { var name: String, song: Song, queries: [String] }
    struct Hit: Decodable { var title: String, artists: [String], album: String?, seconds: Double?, type: String }
    struct Match: Decodable { var name: String, song: Song, hits: [Hit], plays: Int? }
    struct Description: Decodable { var text: String, versions: Set<SongMatching.Version> }

    private let file: File

    init() throws { file = try JSONDecoder().decode(File.self, from: fixture("stand-in-rules")) }

    private func upload(_ title: String, _ artist: String, type: String = "UGC", duration: Double? = 200) -> Track {
        Track(providerID: title + artist, provider: .youtubeMusic, title: title, artists: [ArtistRef(name: artist)], duration: duration,
              extra: ["musicVideoType": "MUSIC_VIDEO_TYPE_" + type])
    }

    @Test func whatASongSaysItIs() {
        for test in file.versions {
            let track = Track(providerID: "x", provider: .youtubeMusic, title: test.title, artists: (test.artists ?? ["Artist"]).map { ArtistRef(name: $0) },
                              album: test.album.map { AlbumRef(title: $0) })
            #expect(StandInRules.versions(track) == test.versions, "\(test.title) \(test.artists ?? []) \(test.album ?? "")")
        }
    }

    @Test func whatIsSearched() {
        func plain(_ text: String) -> String { SongMatching.words(text.lowercased()).joined(separator: " ") }
        for test in file.queries {
            #expect(StandInRules.queries(test.song.track).map(plain) == test.queries.map(plain), "\(test.name)")
        }
    }

    @Test func onlyTheSameRecordingPlays() {
        for test in file.matches {
            let hits = test.hits.enumerated().map { place, hit in
                Track(providerID: "\(place)", provider: .youtubeMusic, title: hit.title, artists: hit.artists.map { ArtistRef(name: $0) },
                      album: hit.album.map { AlbumRef(title: $0) }, duration: hit.seconds, extra: ["musicVideoType": "MUSIC_VIDEO_TYPE_" + hit.type])
            }
            #expect(StandInRules.best(hits, for: test.song.track)?.providerID == test.plays.map(String.init), "\(test.name)")
        }
    }

    @Test func whatTheTextUnderAnUploadSays() {
        for test in file.descriptions { #expect(StandInRules.saidBy(description: test.text) == test.versions, "\(test.text)") }
        #expect(StandInRules.saidBy(description: nil).isEmpty)
        // A song's name isn't a kind of recording there either.
        #expect(StandInRules.saidBy(description: "Artist - Live Forever").isEmpty)
    }

    /// Only somebody's upload is judged by its text, and one whose title says the same already isn't another.
    @Test func theTextUnderAnUploadTellsAnotherRecording() {
        let text = "Artist - Some Song (8D Audio)\nUse headphones"
        #expect(StandInRules.isAnother(upload("Artist - Some Song", "Fan Uploads"), description: text))
        #expect(!StandInRules.isAnother(upload("Artist - Some Song [8D]", "Fan Uploads"), description: text))
        #expect(!StandInRules.isAnother(upload("Some Song", "Artist", type: "ATV"), description: text))
        #expect(!StandInRules.isAnother(upload("Some Song", "Artist", type: "OMV"), description: text))
        #expect(!StandInRules.isAnother(upload("Artist - Some Song", "Fan Uploads"), description: nil))
        // As the stand-in it plays as, with the song's title.
        let spotify = Track(providerID: "s", provider: .spotify, title: "Some Song", artists: [ArtistRef(name: "Artist")])
        #expect(StandInRules.isAnother(StandInMatch.standIn(upload("Artist - Some Song", "Fan Uploads"), for: spotify), description: text))
    }

    /// The marks and the titles become the same, whatever this system makes of an accent or of a kana's sound mark, and
    /// however the title is stored.
    @Test func marksFoldAsTitlesDo() {
        let kana = "\u{30EA}\u{30DF}\u{30C3}\u{30AF}\u{30B9}", live = "\u{30E9}\u{30A4}\u{30D6}", short = "\u{043A}\u{043E}\u{0440}\u{043E}\u{0442}\u{043A}\u{0438}\u{0439}"
        for form in [\String.precomposedStringWithCanonicalMapping, \String.decomposedStringWithCanonicalMapping] {
            #expect(StandInRules.versions(upload(("曲 (" + live + ")")[keyPath: form], "Artist")) == [.live])
            #expect(StandInRules.versions(upload(("曲 (" + kana + ")")[keyPath: form], "Artist")) == [.remix])
            #expect(StandInRules.versions(upload("Песня (вживую)"[keyPath: form], "Artist")) == [.live])
            #expect(StandInRules.versions(upload("Песня (акустический вариант)"[keyPath: form], "Artist")) == [.acoustic])
            #expect(StandInRules.versions(upload("노래 (라이브)"[keyPath: form], "Artist")) == [.live])
        }
        // A "й" in the name is no difference between two spellings of one song.
        let song = Track(providerID: "s", provider: .spotify, title: short.precomposedStringWithCanonicalMapping, artists: [ArtistRef(name: "Artist")], duration: 200)
        #expect(StandInRules.isSameRecording(upload(short.decomposedStringWithCanonicalMapping, "Artist"), song))
    }

    @Test func aStandInIsJudgedByItsOwnTitle() {
        let song = Track(providerID: "s", provider: .spotify, title: "Some Song", artists: [ArtistRef(name: "Artist")], duration: 200)
        let wrong = StandInMatch.standIn(upload("Some Song (8D Audio)", "Artist"), for: song)
        #expect(wrong.title == "Some Song")
        #expect(!StandInRules.isSameRecording(wrong, song))
        #expect(StandInRules.isSameRecording(StandInMatch.standIn(upload("Some Song", "Artist"), for: song), song))
        // And Now Playing names it: by its title, its channel or its album.
        func mark(_ title: String, _ channel: String) -> String? { StandInMatch.versionLabel(StandInMatch.standIn(upload(title, channel), for: song), for: song) }
        #expect(StandInMatch.versionLabel(wrong, for: song) == "8D")
        #expect(mark("Some Song", "8D Tunes") == "8D")
        #expect(mark("Some Song", "Artist") == nil)
        // What only the half with the artist says, and a style, count too: neither is the original.
        #expect(mark("Some Song - Artist cover", "Fan Uploads") == "Cover")
        #expect(mark("Some Song (Phonk)", "Artist") == "Phonk")
        #expect(mark("Some Song (8-bit)", "Artist") == "8-Bit")
        // A band's own name says nothing of the recording.
        let band = Track(providerID: "b", provider: .spotify, title: "Some Song", artists: [ArtistRef(name: "Loop Garden")], duration: 200)
        #expect(StandInMatch.versionLabel(StandInMatch.standIn(upload("Loop Garden - Some Song", "Loop Garden"), for: band), for: band) == nil)
    }

    /// What says itself to be something else is never read as "the artist's song".
    @Test func whatFollowsTheNameCounts() {
        let song = Track(providerID: "s", provider: .spotify, title: "Some Song", artists: [ArtistRef(name: "Artist")], duration: 200)
        #expect(!StandInRules.isSameRecording(upload("Some Song - Live Session Berlin", "Artist"), song))
        #expect(!StandInRules.isSameRecording(upload("Some Song Hardstyle", "Artist"), song))
        #expect(!StandInRules.isSameRecording(upload("Some Song", "Artist Tribute Band"), song))
        // The length: ten seconds for a song, fifteen for a video.
        #expect(StandInRules.isSameRecording(upload("Some Song", "Artist", type: "ATV", duration: 210), song))
        #expect(!StandInRules.isSameRecording(upload("Some Song", "Artist", type: "ATV", duration: 212), song))
        #expect(StandInRules.isSameRecording(upload("Some Song (Official Video)", "Artist", type: "OMV", duration: 215), song))
        #expect(!StandInRules.isSameRecording(upload("Some Song (Official Video)", "Artist", type: "OMV", duration: 216), song))
        // Half of a longer name isn't it, and neither is a numbered one.
        #expect(StandInRules.isSameRecording(upload("Some Song Again", "Artist", duration: 202), song))
        #expect(!StandInRules.isSameRecording(upload("Some Song 2", "Artist", duration: 200), song))
        #expect(!StandInRules.isSameRecording(upload("Some Song Again", "Artist", duration: 205), song))
        // Its artist only as the guest, and the radio edit of the same length.
        #expect(StandInRules.isSameRecording(upload("Somebody - Some Song (feat. Artist)", "Uploads"), song))
        #expect(StandInRules.isSameRecording(upload("Some Song (Radio Edit)", "Artist"), song))
    }

    /// The listener may choose what never plays by itself, also for a song whose artist isn't known.
    @Test func everyRecordingCanBeChosen() {
        let song = Track(providerID: "s", provider: .soundcloud, title: "Some Longer Song", artists: [ArtistRef(name: "user 123")], duration: 200)
        let hits = [upload("Artist - Some Longer Song (8D Audio)", "8D Tunes"), upload("Some Longer Song", "Artist", type: "ATV", duration: 260),
                    upload("Another One", "Artist")]
        #expect(StandInMatch.best(hits, for: song) == nil)
        #expect(Set(StandInMatch.choices(hits, for: song).map(\.title)) == ["Some Longer Song", "Artist - Some Longer Song (8D Audio)"])
    }
}
