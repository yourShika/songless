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

    /// A backup brings the rules back, not which device filled the playlist: the one that restores it does from then on.
    @Test func aRestoredPlaylistIsFilledHere() {
        var old = SmartRules(rules: [.init(.downloaded)], order: .newest)
        old.filled = 1_000
        var undated = old
        undated.filled = nil
        var mine: [String: Int64] = ["OLD": 9_000, "OTHER": 3]
        #expect(SmartLibrary.isFilledElsewhere(old, mine: mine["OLD"], now: 10_000))
        // One without a time gets one, and is written with it.
        let written = SmartLibrary.takeOver(["OLD": old, "UNDATED": undated], mine: &mine, now: 10_000)
        #expect(mine == ["OLD": 1_000, "UNDATED": 10_000, "OTHER": 3])
        #expect(written.keys.sorted() == ["UNDATED"] && written["UNDATED"]?.filled == 10_000 && written["UNDATED"]?.asksTheSame(as: old) == true)
        #expect(!SmartLibrary.isFilledElsewhere(old, mine: mine["OLD"], now: 10_000))
        #expect(SmartLibrary.writes(old, found: ["a"], here: [], liked: .whole, mine: mine["OLD"], look: .background, now: 20_000))
    }

    /// Such a playlist would change with every song saved for it.
    @Test func whatAsksForDownloadsIsntKeptDownloaded() {
        #expect(SmartLibrary.asksForDownloads(SmartRules(rules: [.init(.liked), .init(.downloaded, not: true)], order: .random)))
        #expect(!SmartLibrary.asksForDownloads(SmartRules(rules: [.init(.liked)], order: .newest)))
    }

    @Test func whoWritesWhatWasFound() {
        var rules = SmartRules(rules: [.init(.liked)], order: .random)
        rules.filled = 5
        let day: Int64 = 86_400_000
        func writes(_ found: String, _ here: String, _ look: SmartLibrary.Look, mine: Int64? = nil, liked: SmartLibrary.Liked = .whole,
                    rules other: SmartRules? = nil, now: Int64 = 10) -> Bool {
            SmartLibrary.writes(other ?? rules, found: found.map { "\($0)" }, here: here.map { "\($0)" }, liked: liked, mine: mine, look: look, now: now)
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
        #expect(writes("", "ab", .edited, liked: .part))
        // The liked songs aren't read yet.
        #expect(!writes("a", "ab", .opened, mine: 5, liked: .part))
        #expect(!writes("a", "ab", .background, mine: 5, liked: .part))
        // Every service was signed out: what was liked is still liked.
        for look in [SmartLibrary.Look.opened, .background] {
            #expect(!writes("", "ab", look, mine: 5, liked: .none))
            #expect(!writes("a", "ab", look, mine: 5, liked: .none))
        }
        // Other rules choose from the liked songs too. Who never signed in goes without them, another device doesn't.
        var artist = SmartRules(rules: [.init(.artist, text: "A")], order: .random)
        artist.filled = 5
        #expect(!writes("a", "ab", .opened, mine: 5, liked: .part, rules: artist))
        #expect(writes("a", "ab", .background, mine: 5, liked: .none, rules: artist))
        #expect(!writes("a", "ab", .opened, liked: .none, rules: artist))
        #expect(writes("a", "ab", .opened, liked: .none, rules: artist, now: 15 * day))
        #expect(writes("a", "ab", .opened, rules: artist))
        // Songs that were played are known without them.
        #expect(!SmartLibrary.needsLiked(SmartRules(rules: [.init(.yearAgo, days: 3)], order: .mostPlayed)))
        #expect(SmartLibrary.needsLiked(SmartRules(rules: [.init(.yearAgo, days: 3, not: true)], order: .mostPlayed)))
        var played = SmartRules(rules: [.init(.played)], order: .mostPlayed)
        played.filled = 5
        var fewer = played, any = played
        fewer.rules[0].not = true
        any.all = false
        #expect(writes("a", "ab", .opened, liked: .part, rules: played))
        #expect(!writes("a", "ab", .opened, liked: .part, rules: fewer))
        #expect(!writes("a", "ab", .opened, liked: .part, rules: any))
        // Downloads, measured tempos and the day a song was first seen are each device's own: opening doesn't write over the
        // other one's.
        let own: [SmartRules] = [
            SmartRules(rules: [.init(.downloaded)], order: .random), SmartRules(rules: [.init(.added, days: 30)], order: .random),
            SmartRules(rules: [.init(.tempo, from: 100)], order: .random), SmartRules(rules: [.init(.artist, text: "A")], order: .newest),
            SmartRules(rules: [.init(.played)], order: .tempo),
        ]
        for unfilled in own {
            var filled = unfilled
            filled.filled = 5
            #expect(!writes("a", "ab", .opened, mine: 4, rules: filled))
            #expect(writes("a", "ab", .opened, mine: 5, rules: filled))
            #expect(writes("a", "ab", .edited, rules: filled))
            #expect(!writes("a", "ab", .opened, rules: filled, now: 14 * day))
            #expect(writes("a", "ab", .opened, rules: filled, now: 15 * day))
            #expect(!writes("a", "ab", .background, rules: filled, now: 15 * day))
            #expect(writes("a", "ab", .opened, rules: unfilled)) // nobody ever filled it
            #expect(SmartLibrary.isFilledElsewhere(filled, mine: 4, now: 10))
            #expect(!SmartLibrary.isFilledElsewhere(filled, mine: 5, now: 10))
            #expect(!SmartLibrary.isFilledElsewhere(filled, mine: 4, now: 15 * day))
        }
        #expect(!SmartLibrary.isFilledElsewhere(played, mine: 4, now: 10))
        // Rules of a later version.
        var later = rules
        later.order = "weather"
        #expect(!writes("a", "ab", .edited, rules: later))
    }

    @Test func whatIsKnownOfTheLikedSongs() {
        func known(_ signedIn: [Bool], _ signedOut: [Int64]) -> SmartLibrary.Liked {
            SmartLibrary.likedKnown(signedIn: signedIn, signedOut: signedOut.map { $0 * 86_400 }, now: 100 * 86_400)
        }
        #expect(known([true, true], []) == .whole)
        #expect(known([true, false], []) == .part)
        #expect(known([], []) == .none)
        // Signed out: its songs are missing for a month, then the listener goes without them.
        #expect(known([], [99]) == .part)
        #expect(known([true], [71]) == .part)
        #expect(known([true], [70]) == .whole)
        #expect(known([], [1]) == .none)
    }

    @Test func playlistsThatFillThemselvesStayWhereTheyAre() {
        var smart = Mix(title: "Smart", created: Date(timeIntervalSince1970: 1000))
        let normal = Mix(title: "Normal", created: Date(timeIntervalSince1970: 2000))
        smart.updated = Date(timeIntervalSince1970: 3000)
        #expect(Mix.libraryOrder([smart, normal]).map(\.title) == ["Smart", "Normal"])
        #expect(Mix.libraryOrder([smart, normal]) { $0 == smart.id }.map(\.title) == ["Normal", "Smart"])
    }
}
