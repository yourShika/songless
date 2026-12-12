import Foundation
import Testing
@testable import SonglessLogic

/// What smart playlists choose from. C# twin: SmartLibraryTests.cs.
@Suite struct SmartLibraryTests {
    private func song(_ id: String, _ service: ProviderID = .spotify, extra: [String: String] = [:]) -> Track {
        Track(providerID: id, provider: service, title: "Song " + id, artists: [ArtistRef(id: "artist", name: "A")], extra: extra)
    }

    private func play(_ track: Track, _ at: Int) -> PlayRecord { PlayRecord(track: track, at: Date(timeIntervalSince1970: TimeInterval(at)), seconds: 60) }

    @Test func theFirstLookIsNoNews() throws {
        var dates = SongDates()
        let first = dates.look(at: "liked", ["a", "b"], now: 1000)
        let second = dates.look(at: "mix:1", ["b", "c"], since: 500, now: 1000)
        #expect(first && second)
        #expect(dates.date("a") == nil && dates.date("b") == nil && dates.date("c") == 500)
        let unchanged = dates.look(at: "liked", ["a"], now: 2000)
        #expect(!unchanged)
        let changed = dates.look(at: "liked", ["a", "d"], now: 2000)
        #expect(changed)
        #expect(dates.date("d") == 2000)
        var again = try JSONDecoder().decode(SongDates.self, from: JSONEncoder().encode(dates))
        #expect(again == dates)
        let damaged = try JSONDecoder().decode(SongDates.self, from: Data(#"{"added":null}"#.utf8))
        #expect(damaged == SongDates())
        again.forget(except: ["d"], over: 10)
        #expect(again.date("c") == 500)
        again.forget(except: ["d"], over: 2)
        #expect(again.date("c") == nil && again.date("d") == 2000)
    }

    @Test func everythingKnownAboutASongComesTogether() {
        var dates = SongDates()
        dates.look(at: "liked", [], now: 0)
        dates.look(at: "liked", ["spotify:1"], now: 900)
        let standIn = song("yt", .youtubeMusic, extra: ["substituteFor": "spotify:1"])
        let downloads: [(track: Track, date: Int64)] = [(track: song("3"), date: 400), (track: song("1"), date: 700)]
        let plays: [PlayRecord] = [play(song("2"), 50), play(standIn, 70), play(song("1"), 60)]
        let liked: [Track] = [song("1")], lists: [Track] = [song("3")]
        let songs: [SmartSong] = SmartLibrary.songs(plays: plays, liked: liked, lists: lists, downloads: downloads, dates: dates, bpm: { $0 == "spotify:3" ? 120 : nil })
        #expect(songs.map(\.track.id) == ["spotify:1", "spotify:3", "spotify:2"])
        #expect(songs[0].isLiked && songs[0].isDownloaded && songs[0].added == 700 && songs[0].bpm == nil && songs[0].plays == [60, 70])
        #expect(!songs[1].isLiked && songs[1].isDownloaded && songs[1].added == 400 && songs[1].bpm == 120 && songs[1].plays.isEmpty)
        #expect(!songs[2].isLiked && !songs[2].isDownloaded && songs[2].added == nil)
    }

    @Test func whoWritesWhatWasFound() {
        var rules = SmartRules(rules: [.init(.liked)], order: .newest)
        rules.filled = 5
        func writes(_ found: String, _ here: String, _ look: SmartLibrary.Look, mine: Int64? = nil, whole: Bool = true, rules other: SmartRules? = nil) -> Bool {
            SmartLibrary.writes(other ?? rules, found: found.map { "\($0)" }, here: here.map { "\($0)" }, isWhole: whole, mine: mine, look: look)
        }
        // The same songs are never written again.
        #expect(!writes("ab", "ab", .edited, mine: 5))
        #expect(writes("ba", "ab", .opened))
        // In the background only the device that filled it last.
        #expect(!writes("ba", "ab", .background))
        #expect(!writes("ba", "ab", .background, mine: 4))
        #expect(writes("ba", "ab", .background, mine: 5))
        // Nothing found: only who filled it empties it, or the listener who changed the rules.
        #expect(!writes("", "ab", .opened, mine: 4))
        #expect(writes("", "ab", .opened, mine: 5))
        #expect(writes("", "ab", .edited, whole: false))
        // The liked songs aren't read yet.
        #expect(!writes("a", "ab", .opened, mine: 5, whole: false))
        // Rules of a later version.
        var later = rules
        later.order = "weather"
        #expect(!writes("a", "ab", .edited, rules: later))
    }

    @Test func playlistsThatFillThemselvesStayWhereTheyAre() {
        var smart = Mix(title: "Smart", created: Date(timeIntervalSince1970: 1000))
        let normal = Mix(title: "Normal", created: Date(timeIntervalSince1970: 2000))
        smart.updated = Date(timeIntervalSince1970: 3000)
        #expect(Mix.libraryOrder([smart, normal]).map(\.title) == ["Smart", "Normal"])
        #expect(Mix.libraryOrder([smart, normal]) { $0 == smart.id }.map(\.title) == ["Normal", "Smart"])
    }
}
