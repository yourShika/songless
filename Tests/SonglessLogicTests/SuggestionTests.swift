import Foundation
import Testing
@testable import SonglessLogic

/// What Songless suggests and what it shouldn't: blocks, finds, Your Mix, Continue Listening, New Releases. The same cases
/// as windows/tests/OpenMusic.Core.Tests/SuggestionTests.cs.
@Suite struct SuggestionTests {
    private let now = utc("2026-03-14T18:00:00Z")
    private let all: Set<ProviderID> = [.youtubeMusic, .spotify, .soundcloud]

    private func ago(_ days: Double) -> Date { now.addingTimeInterval(-days * 86400) }

    private func song(_ title: String, _ artist: String, id: String? = nil, duration: TimeInterval? = 200, provider: ProviderID = .youtubeMusic,
                      artistID: String? = nil, more: String...) -> Track {
        Track(providerID: id ?? "\(title)-\(artist)", provider: provider, title: title,
              artists: [ArtistRef(id: artistID, name: artist)] + more.map { ArtistRef(name: $0) }, duration: duration)
    }

    // MARK: Blocks

    @Test func aBlockedSongIsKnownOnEveryService() {
        let espresso = song("Espresso (Official Video)", "Sabrina Carpenter")
        let blocks = SuggestionBlocks([(SuggestionBlocks.id(song: espresso), espresso)])
        #expect(SuggestionBlocks.id(song: espresso) == "song:youtubeMusic:Espresso (Official Video)-Sabrina Carpenter")
        #expect(blocks.blocks(espresso))
        #expect(blocks.blocks(song("Espresso", "Sabrina Carpenter", id: "x", provider: .spotify)))
        #expect(!blocks.blocks(song("Espresso", "Somebody Else")))
        #expect(!blocks.blocks(song("Taste", "Sabrina Carpenter")))
        // A record without its song (from a later version, or damaged) still blocks by its id.
        #expect(SuggestionBlocks([("song:spotify:1", nil)]).blocks(song("a", "b", id: "1", provider: .spotify)))
        #expect(!SuggestionBlocks().blocks(espresso))
    }

    @Test func aBlockedArtistIsBlockedAlsoAsAGuest() {
        let blocks = SuggestionBlocks(["Beyoncé", "!!!"].map { (id: SuggestionBlocks.id(artist: $0)!, track: nil) })
        #expect(SuggestionBlocks.id(artist: "Beyoncé") == "artist:beyonce")
        #expect(SuggestionBlocks.id(artist: " !!! ") == "artist:!!!")
        #expect(SuggestionBlocks.id(artist: "  ") == nil)
        #expect(blocks.blocks(song("Halo", "BEYONCE")))
        #expect(blocks.blocks(song("Telephone", "Lady Gaga", more: "Beyoncé")))
        #expect(blocks.blocks(artist: "!!!") && !blocks.blocks(artist: "???"))
        #expect(!blocks.blocks(song("Halo", "Somebody Else")))
    }

    // MARK: Finds

    @Test func aFindWasSuggestedHeardAndIsNew() {
        #expect(Finds.heardMost(141, of: 200))
        #expect(!Finds.heardMost(139, of: 200))
        #expect(!Finds.heardMost(500, of: nil))
        #expect(!Finds.heardMost(20, of: 20))
        #expect(Finds.isFind(suggested: true, known: .init()))
        #expect(!Finds.isFind(suggested: false, known: .init()))
        #expect(!Finds.isFind(suggested: true, known: .init(isListed: true)))
        #expect(!Finds.isFind(suggested: true, known: .init(isLiked: true)))
        #expect(!Finds.isFind(suggested: true, known: .init(isInPlaylist: true)))
        #expect(!Finds.isFind(suggested: true, known: .init(isBlocked: true)))
    }

    /// A YouTube Music copy that played for a Spotify song.
    private func copy(_ title: String, _ artist: String, of id: String) -> Track {
        var copy = song(title, artist, id: "yt-\(id)", artistID: "UC-\(artist)")
        copy.extra = ["substituteFor": "spotify:\(id)", "substituteFrom": "spotify"]
        return copy
    }

    @Test func aRadiosOwnSongIsNoFindAlsoWhenACopyPlays() {
        let playing = copy("Song", "Artist", of: "x")
        #expect(Finds.isSeed(playing, of: "x")) // the radio of the Spotify song
        #expect(Finds.isSeed(playing, of: "yt-x")) // the radio of the copy
        #expect(!Finds.isSeed(song("Other", "Artist"), of: "x"))
    }

    // MARK: Continue Listening

    @Test func aLongMixIsAPlaceOnItsOwn() {
        #expect(ContinueListening.isLongPlace(position: 1800, length: 3600))
        #expect(!ContinueListening.isLongPlace(position: 1800, length: nil))
        #expect(!ContinueListening.isLongPlace(position: 100, length: 240)) // a song
        #expect(!ContinueListening.isLongPlace(position: 30, length: 3600)) // just begun
        #expect(!ContinueListening.isLongPlace(position: 3570, length: 3600)) // over
        let alone = QueueOutline(songs: [.init(id: "set")], isInLongSong: true)
        #expect(alone.isWorthKeeping)
        #expect(!QueueOutline(songs: [.init(id: "set", isAutoplay: true)], isInLongSong: true).isWorthKeeping)
        #expect(!QueueOutline(songs: [.init(id: "set")]).isWorthKeeping)
    }

    @Test func placesAreTheNewestOnceEach() {
        let places: [ContinueListening.Place] = [
            .init(kind: .now, list: "album a", at: ago(3)),
            .init(kind: .queue, list: "playlist b", at: ago(2)),
            .init(kind: .queue, at: ago(1)), // a radio
            .init(kind: .history, list: "playlist b", at: ago(0.1)), // the kept queue knows the exact place
            .init(kind: .history, list: "album c", at: ago(0.5)),
            .init(kind: .history, at: ago(0.2)), // a search
            .init(kind: .history, list: "album c", at: ago(0.6)),
            .init(kind: .history, list: "album a", at: ago(4)),
            .init(kind: .history, list: "album old", at: ago(61)),
        ]
        #expect(ContinueListening.pick(places, now: now) == [0, 4, 2, 1])
        #expect(ContinueListening.pick(places, now: now, limit: 2) == [0, 4])
        #expect(ContinueListening.pick([], now: now).isEmpty)
    }

    /// Fixtures/continue-listening.json, the Windows app's cases.
    @Test func aSongIsOnePlaceWhereverItWasLeft() throws {
        struct File: Decodable { var cases: [Case] }
        struct Case: Decodable { var name: String, limit: Int?, places: [Entry], shown: [Int] }
        struct Entry: Decodable {
            var kind: String, list: String?, days: Double, song: Track
            init(from decoder: any Decoder) throws {
                var c = try decoder.unkeyedContainer()
                kind = try c.decode(String.self)
                list = try c.decodeIfPresent(String.self)
                days = try c.decode(Double.self)
                var s = try c.nestedUnkeyedContainer()
                let service = try s.decode(ProviderID.self), id = try s.decode(String.self), title = try s.decode(String.self)
                let artist = try s.decode(String.self), seconds = try s.decode(Double.self)
                song = Track(providerID: id, provider: service, title: title, artists: [ArtistRef(name: artist)], duration: seconds)
                if !s.isAtEnd { song.extra["substituteFor"] = try s.decode(String.self) }
            }
        }
        let kinds: [String: ContinueListening.Place.Kind] = ["now": .now, "queue": .queue, "history": .history, "over": .over, "pinned": .pinned]
        for test in try JSONDecoder().decode(File.self, from: fixture("continue-listening")).cases {
            let places = test.places.map { ContinueListening.Place(kind: kinds[$0.kind]!, list: $0.list, at: ago($0.days), song: $0.song) }
            #expect(ContinueListening.pick(places, now: now, limit: test.limit ?? ContinueListening.limit) == test.shown, "\(test.name)")
        }
    }

    @Test func pinnedPlaylistsFollowWhereThereIsRoom() {
        let pins: [ContinueListening.Place] = [
            .init(kind: .pinned, list: "playlist x", at: ago(0)), .init(kind: .pinned, list: "playlist b", at: ago(0)), .init(kind: .pinned, list: "playlist y", at: ago(0)),
        ]
        let places: [ContinueListening.Place] = [
            .init(kind: .now, list: "playlist b", at: ago(0)), .init(kind: .history, list: "album c", at: ago(1)), .init(kind: .over, list: "playlist y", at: ago(2)),
        ]
        // In their own order, not the one that is there already; one that is over can be started again.
        #expect(ContinueListening.pick(places + pins, now: now, limit: 6) == [0, 1, 3, 5])
        #expect(ContinueListening.pick(pins, now: now, limit: 6) == [0, 1, 2])
        // A playlist that the limit left out is there as a pinned one.
        #expect(ContinueListening.pick([places[1], .init(kind: .history, list: "playlist x", at: ago(3))] + pins, now: now, limit: 1) == [0, 2, 3, 4])
        // Six places and two pinned ones.
        let many = (1...9).map { ContinueListening.Place(kind: .history, list: "album \($0)", at: ago(Double($0))) }
        #expect(ContinueListening.pick(many + pins, now: now, limit: 6) == [0, 1, 2, 3, 4, 5, 9, 10])
    }

    @Test func aListThatIsOverIsNoPlace() {
        func end(_ isAutoplay: Bool, _ isLast: Bool, _ position: TimeInterval, _ length: TimeInterval? = 200) -> ContinueListening.End {
            ContinueListening.end(isAutoplay: isAutoplay, isLast: isLast, position: position, length: length)
        }
        #expect(end(false, false, 195) == .none)
        #expect(end(false, true, 100) == .none)
        #expect(end(false, true, 100, nil) == .none)
        #expect(end(false, true, 190) == .finished)
        #expect(end(false, true, 0) == .finished) // the player went back to the start at the end
        #expect(end(true, true, 100) == .autoplay)
        // What the history says of it is none either, until it is played again.
        let places: [ContinueListening.Place] = [
            .init(kind: .over, list: "album a", at: ago(2)), .init(kind: .queue, at: ago(2)), .init(kind: .history, list: "album a", at: ago(2.1)),
            .init(kind: .over, list: "album b", at: ago(3)), .init(kind: .history, list: "album b", at: ago(1)),
        ]
        #expect(ContinueListening.pick(places, now: now) == [4, 1])
    }

    @Test func aPlaceFindsItsSongAlsoWhenACopyPlayed() {
        let list = [song("One", "A", id: "1", provider: .spotify), song("Two", "A", id: "2", provider: .spotify), song("Three", "A", id: "3", provider: .spotify)]
        #expect(ContinueListening.index(of: copy("Two", "A", of: "2"), in: list) == 1)
        #expect(ContinueListening.index(of: list[2], in: list) == 2)
        // The list has the copy (a download), the history the song.
        #expect(ContinueListening.index(of: list[1], in: [copy("One", "A", of: "1"), copy("Two", "A", of: "2")]) == 1)
        // The service lists it under another id now.
        #expect(ContinueListening.index(of: song("Three", "A", id: "old", provider: .spotify), in: list) == 2)
        #expect(ContinueListening.index(of: song("Four", "A"), in: list) == nil)
        #expect(ContinueListening.index(of: song("", "", id: "4"), in: [song("", "", id: "5")]) == nil)
    }

    // MARK: Your Mix

    @Test func aDayBeginsAtFour() {
        var berlin = utcCalendar
        berlin.timeZone = TimeZone(secondsFromGMT: 3600)!
        #expect(DailyMix.day(utc("2026-03-14T02:59:00Z"), calendar: berlin) == "2026-03-13")
        #expect(DailyMix.day(utc("2026-03-14T03:00:00Z"), calendar: berlin) == "2026-03-14")
        #expect(DayText.number("1970-01-01") == 0)
        #expect(DayText.number("2026-03-14T10:00:00Z") == 20526)
        #expect(DayText.number("2024-02-29") == 19782)
        #expect(DayText.number("2026") == nil)
        #expect(DayText.number("2026-13-01") == nil)
    }

    private func listener(_ songs: Int) -> DailyMix.Source {
        DailyMix.Source(
            heard: (0..<songs).flatMap { i in (0..<(1 + i % 4)).map { DailyMix.Heard(track: song("Heard \(i)", "Artist \(i % 12)"), at: ago(Double(1 + i + $0))) } },
            liked: (0..<(songs / 2)).map { song("Liked \($0)", "Singer \($0 % 9)", provider: .spotify) })
    }

    private func radios(_ count: Int) -> [[Track]] {
        (0..<count).map { r in (0..<20).map { song("New \(r * 5 + $0)", "Band \((r + $0) % 15)") } }
    }

    @Test func aMixIsTwoThirdsKnownAndTheSameAllDay() throws {
        let source = listener(40)
        let known = DailyMix.familiar(source, day: "2026-03-14", now: now, services: all)
        #expect(known.count == DailyMix.size)
        #expect(Set(known.map(ShuffleDiscovery.key)).count == known.count)
        #expect(Dictionary(grouping: known.prefix(30), by: \.artistLine).values.allSatisfy { $0.count <= 3 })
        #expect(known == DailyMix.familiar(source, day: "2026-03-14", now: now, services: all))
        #expect(known != DailyMix.familiar(source, day: "2026-03-15", now: now, services: all))

        let mix = try #require(DailyMix.arrange(known, radios: radios(6), known: source.keys, day: "2026-03-14", services: all))
        #expect(mix.tracks.count == DailyMix.size)
        #expect(mix.fresh.count == DailyMix.newSongs)
        #expect(!mix.fresh.contains(mix.tracks[0].id))
        #expect(zip(mix.tracks, mix.tracks.dropFirst()).allSatisfy { $0.artistLine != $1.artistLine })
        #expect(mix.fresh.allSatisfy { $0.hasPrefix("youtubeMusic:New") })
        #expect(mix == DailyMix.arrange(known, radios: radios(6), known: source.keys, day: "2026-03-14", services: all))
        // The other app makes the same of it (SuggestionTests.cs).
        #expect(known.prefix(6).map(\.title).joined(separator: ",") == "Heard 12,Liked 5,Heard 3,Liked 11,Heard 21,Liked 15")
        #expect(mix.tracks.prefix(6).map(\.title).joined(separator: ",") == "Liked 6,Heard 21,New 0,Heard 26,Liked 15,New 10")
    }

    @Test func aMixLeavesOutWhatDoesntBelong() {
        let blocked = song("Blocked", "Nobody")
        let source = DailyMix.Source(heard: [
            .init(track: song("Set", "DJ", duration: 3600), at: ago(1)), .init(track: song("Jingle", "DJ", duration: 20), at: ago(1)),
            .init(track: blocked, at: ago(1)), .init(track: song("Elsewhere", "B", provider: .soundcloud), at: ago(1)),
            .init(track: song("Fine", "A"), at: ago(400)), .init(track: song("Name", "C", id: ImportedSong.idPrefix + "x"), at: ago(1)),
        ], liked: [song("Fine (Lyrics)", "A", id: "other")])
        let blocks = SuggestionBlocks([(SuggestionBlocks.id(song: blocked), blocked)])
        let known = DailyMix.familiar(source, day: "2026-03-14", now: now, blocks: blocks, services: [.youtubeMusic])
        #expect(known.map(\.title) == ["Fine"])
        #expect(DailyMix.arrange(known, radios: [], known: source.keys, day: "2026-03-14", services: all) == nil)
    }

    @Test func aMixHasTheSongNotTheCopyThatPlayed() {
        let source = DailyMix.Source(heard: [.init(track: copy("Song", "Artist", of: "x"), at: ago(1))], listed: [song("Song", "Artist", id: "x", provider: .spotify)])
        func mix(_ services: Set<ProviderID>) -> [String] {
            DailyMix.familiar(source, day: "2026-03-14", now: now, services: services).map(\.id)
        }
        #expect(mix(all) == ["spotify:x"])
        // Spotify doesn't play here now: the copy does.
        #expect(mix([.youtubeMusic]) == ["youtubeMusic:yt-x"])
        // New in the mix and played by a copy: known by the song's id.
        #expect(copy("Song", "Artist", of: "x").settingsID == "spotify:x")
    }

    @Test func withLittleHistoryTheMixIsShorterAndWithoutRadiosOnlyKnown() throws {
        let known = (0..<6).map { song("S\($0)", "A\($0)") }
        let small = try #require(DailyMix.arrange(known, radios: radios(6), known: [], day: "2026-03-14", services: all))
        #expect(small.tracks.count == 12 && small.fresh.count == 6)
        #expect(small.tracks.indices.filter { small.fresh.contains(small.tracks[$0].id) } == [1, 3, 5, 7, 9, 11])
        let offline = try #require(DailyMix.arrange(known, radios: [], known: [], day: "2026-03-14", services: all))
        #expect(offline.tracks.count == 6 && offline.fresh.isEmpty)
        // Nothing the listener has counts as new, and nothing blocked comes in.
        let radio = [[song("S1 [Official Audio]", "A1", id: "z"), song("Nope", "Bad"), song("Yes", "Good")]]
        let blocks = SuggestionBlocks([(SuggestionBlocks.id(artist: "Bad")!, nil)])
        let mix = try #require(DailyMix.arrange(known, radios: radio, known: Set(known.map(ShuffleDiscovery.key)), day: "2026-03-14", blocks: blocks, services: all))
        #expect(mix.fresh == ["youtubeMusic:Yes-Good"])
    }

    @Test func yesterdaysSongsStayAwayWhileThereAreOthers() {
        let source = listener(60)
        let yesterday = Set(DailyMix.familiar(source, day: "2026-03-13", now: now, services: all).map(ShuffleDiscovery.key))
        let today = DailyMix.familiar(source, day: "2026-03-14", now: now, avoid: yesterday, services: all)
        #expect(today.allSatisfy { !yesterday.contains(ShuffleDiscovery.key($0)) })
        let few = listener(10)
        let everything = Set(DailyMix.familiar(few, day: "2026-03-13", now: now, services: all).map(ShuffleDiscovery.key))
        #expect(!DailyMix.familiar(few, day: "2026-03-14", now: now, avoid: everything, services: all).isEmpty)
    }

    @Test func radiosAreAskedOfEveryServiceByTurns() {
        let known = [
            song("a", "A"), song("b", "A"), song("c", "C"), song("d", "D"), song("e", "E"),
            song("f", "F", provider: .spotify), song("g", "G", provider: .soundcloud), song("h", "H"), song("i", "I"),
        ]
        #expect(DailyMix.seeds(from: known, services: all).map(\.title) == ["a", "f", "g", "c", "d", "e"])
        #expect(DailyMix.seeds(from: known, services: [.spotify]).map(\.title) == ["f"])
        #expect(DailyMix.seeds(from: known, services: []).isEmpty)
    }

    // MARK: New Releases

    private func album(_ title: String, _ date: String?, id: String? = nil, provider: ProviderID = .youtubeMusic) -> ArtistRelease {
        ArtistRelease(item: .album(Album(providerID: id ?? title, provider: provider, title: title)), date: date)
    }

    private let queen = ReleaseRadar.Artist(name: "Queen", provider: .youtubeMusic, id: "UCq")

    /// Whom the listener follows is asked for once a day, also when Songless was closed in between; YouTube isn't after its
    /// check, and the ones known from before stand in.
    @Test func theFollowedArtistsAreAskedForOnceADay() throws {
        var radar = ReleaseRadar()
        #expect(radar.asksFollowed(on: .youtubeMusic, day: "2026-03-14") && radar.followed(on: [.youtubeMusic]).isEmpty)
        radar.follow([queen], on: .youtubeMusic, day: "2026-03-14")
        radar = try JSONDecoder().decode(ReleaseRadar.self, from: JSONEncoder().encode(radar))
        #expect(!radar.asksFollowed(on: .youtubeMusic, day: "2026-03-14") && radar.asksFollowed(on: .spotify, day: "2026-03-14"))
        #expect(radar.knowsFollowed(on: .youtubeMusic, day: "2026-03-14"))
        #expect(radar.asksFollowed(on: .youtubeMusic, day: "2026-03-15"))
        radar.stopYouTube(day: "2026-03-15")
        #expect(!radar.asksFollowed(on: .youtubeMusic, day: "2026-03-15") && !radar.knowsFollowed(on: .youtubeMusic, day: "2026-03-15"))
        #expect(radar.followed(on: [.spotify, .youtubeMusic]) == [queen])
        #expect(radar.asksFollowed(on: .youtubeMusic, day: "2026-03-16"))
        // A file from before has none.
        #expect(try JSONDecoder().decode(ReleaseRadar.self, from: Data(#"{"asked": {}, "count": 0, "releases": []}"#.utf8)).followed(on: [.spotify]).isEmpty)
    }

    @Test func theFirstAnswerOnlySaysWhatIsOut() throws {
        var radar = ReleaseRadar()
        #expect(radar.learn([album("Old", "1975"), album("This Year", "2026")], of: queen, day: "2026-03-14").isEmpty)
        let found = radar.learn([album("Brand New", "2026"), album("Older", "1980"), album("Undated", nil), album("This Year", "2026")], of: queen, day: "2026-03-15")
        #expect(found.map(\.item.title) == ["Brand New"])
        #expect(found.first?.day == "2026-03-15")
        #expect(radar.learn([album("Brand New", "2026")], of: queen, day: "2026-03-16").isEmpty)
        #expect(!radar.isDone(day: "2026-03-16"))
        radar.finish(day: "2026-03-16")
        #expect(radar.isDone(day: "2026-03-16") && !radar.isDone(day: "2026-03-17"))
        // Also after it is saved and read.
        var again = try JSONDecoder().decode(ReleaseRadar.self, from: JSONEncoder().encode(radar))
        #expect(again == radar)
        #expect(again.shown(day: "2026-03-16").map(\.item.title) == ["Brand New"])
        #expect(again.learn([album("Brand New", "2026")], of: queen, day: "2026-03-17").isEmpty)
    }

    @Test func aServiceThatNamesTheDaySaysItAtOnce() {
        var radar = ReleaseRadar()
        let artist = ReleaseRadar.Artist(name: "Queen", provider: .spotify, id: "1")
        let found = radar.learn([album("Fresh", "2026-03-01"), album("Winter", "2026-01-02"), album("Soon", "2026-04-01")], of: artist, day: "2026-03-14")
        #expect(found.map(\.item.title) == ["Fresh"] && found.first?.day == "2026-03-01")
        // The same single on another service is no second release.
        radar.learn([], of: queen, day: "2026-03-14")
        #expect(radar.learn([album("Fresh (Deluxe)", "2026", id: "yt")], of: queen, day: "2026-03-15").isEmpty)
        #expect(radar.shown(day: "2026-07-01").isEmpty)
        #expect(radar.shown(day: "2026-03-15", blocks: SuggestionBlocks([("artist:queen", nil)])).isEmpty)
        // In January last year's still counts, later it doesn't.
        radar.learn([album("New Year", "2026")], of: queen, day: "2027-01-10")
        #expect(radar.shown(day: "2027-01-10").map(\.item.title) == ["New Year"])
        #expect(radar.learn([album("Late", "2026")], of: queen, day: "2027-03-10").isEmpty)
    }

    @Test func aReleaseByTwoArtistsIsOne() throws {
        func duet(_ id: String, _ provider: ProviderID = .spotify) -> ArtistRelease {
            ArtistRelease(item: .album(Album(providerID: id, provider: provider, title: "Die With A Smile", artists: [ArtistRef(name: "Lady Gaga"), ArtistRef(name: "Bruno Mars")])),
                          date: "2026-03-10")
        }
        var radar = ReleaseRadar()
        let gaga = ReleaseRadar.Artist(name: "Lady Gaga", provider: .spotify, id: "g"), bruno = ReleaseRadar.Artist(name: "Bruno Mars", provider: .spotify, id: "b")
        #expect(radar.learn([duet("1")], of: gaga, day: "2026-03-14").count == 1)
        #expect(radar.learn([duet("1")], of: bruno, day: "2026-03-14").isEmpty)
        #expect(radar.learn([duet("yt", .youtubeMusic)], of: .init(name: "Bruno Mars", provider: .youtubeMusic, id: "UCb"), day: "2026-03-14").isEmpty)
        #expect(radar.shown(day: "2026-03-14").map(\.item.id) == ["album:spotify:1"])
        // Somebody else's of the same name is another one.
        #expect(radar.learn([album("Die With A Smile", "2026-03-11", id: "c")], of: queen, day: "2026-03-14").count == 1)

        // A file that has one twice already (it was saved like that once) shows it once.
        let saved = try JSONEncoder().encode(radar)
        var file = try #require(JSONSerialization.jsonObject(with: saved) as? [String: Any])
        let releases = try #require(file["releases"] as? [[String: Any]])
        file["releases"] = releases + releases
        let healed = try JSONDecoder().decode(ReleaseRadar.self, from: JSONSerialization.data(withJSONObject: file))
        #expect(healed.releases.count == 4 && healed.shown(day: "2026-03-14").count == 2)
    }

    @Test func tomorrowsReleaseIsOutAndALaterOneWaits() {
        var radar = ReleaseRadar()
        let artist = ReleaseRadar.Artist(name: "Queen", provider: .soundcloud, id: "1")
        // It is already the next day where the service is.
        let found = radar.learn([album("Tonight", "2026-03-15T00:30:00Z"), album("Announced", "2026-04-01")], of: artist, day: "2026-03-14")
        #expect(found.map(\.item.title) == ["Tonight"] && found.first?.day == "2026-03-14")
        #expect(radar.learn([album("Tonight", "2026-03-15T00:30:00Z"), album("Announced", "2026-04-01")], of: artist, day: "2026-03-15").isEmpty)
        #expect(radar.learn([album("Announced", "2026-04-01")], of: artist, day: "2026-04-01").map(\.day) == ["2026-04-01"])
    }

    @Test func aNotificationComesOnceADayAndForgetsNothing() throws {
        var radar = ReleaseRadar()
        let artist = ReleaseRadar.Artist(name: "Queen", provider: .spotify, id: "1")
        #expect(!radar.hasUntold && radar.tell(day: "2026-03-14").isEmpty)
        radar.learn([album("One", "2026-03-13")], of: artist, day: "2026-03-14")
        // Closed before it was told: it is after the next start.
        radar = try JSONDecoder().decode(ReleaseRadar.self, from: JSONEncoder().encode(radar))
        #expect(radar.hasUntold)
        #expect(radar.tell(day: "2026-03-14").map(\.item.title) == ["One"])
        #expect(!radar.hasUntold)
        radar.learn([album("Two", "2026-03-14")], of: queen, day: "2026-03-14")
        radar.learn([album("Two", "2026-03-14"), album("Three", "2026-03-14")], of: artist, day: "2026-03-14")
        #expect(radar.tell(day: "2026-03-14").isEmpty && radar.hasUntold)
        radar = try JSONDecoder().decode(ReleaseRadar.self, from: JSONEncoder().encode(radar))
        #expect(Set(radar.tell(day: "2026-03-15").map(\.item.title)) == ["Two", "Three"])
        // Nothing of a blocked artist, and nothing from the time it was off.
        radar.learn([album("Four", "2026-03-16")], of: artist, day: "2026-03-16")
        #expect(radar.tell(day: "2026-03-16", blocks: SuggestionBlocks([("artist:queen", nil)])).isEmpty)
        radar.learn([album("Five", "2026-03-16")], of: artist, day: "2026-03-16")
        radar.keepQuiet()
        #expect(radar.tell(day: "2026-03-17").isEmpty)
    }

    @Test func everyArtistGetsATurn() {
        var radar = ReleaseRadar()
        let artists = (0..<30).map { ReleaseRadar.Artist(name: "A\($0)", provider: $0 % 2 == 0 ? .youtubeMusic : .spotify, id: "\($0)") }
        let first = radar.due(artists, day: "2026-03-14")
        #expect(first == Array(artists.prefix(ReleaseRadar.perDay)))
        radar.learn([], of: first[0], day: "2026-03-14")
        radar.missed(first[1], day: "2026-03-14")
        #expect(radar.due(artists, day: "2026-03-14") == Array(artists.dropFirst(2).prefix(ReleaseRadar.perDay - 2)))
        radar.stopYouTube(day: "2026-03-14")
        #expect(radar.due(artists, day: "2026-03-14").allSatisfy { $0.provider == .spotify })
        for artist in first.dropFirst(2) { radar.learn([], of: artist, day: "2026-03-14") }
        #expect(radar.due(artists, day: "2026-03-14").isEmpty)
        // Tomorrow the ones that waited come first.
        #expect(radar.due(artists, day: "2026-03-15") == Array(artists.dropFirst(ReleaseRadar.perDay) + artists.prefix(ReleaseRadar.perDay - 6)))
    }

    @Test func theHeardArtistsComeFirst() {
        func play(_ track: Track, _ days: Double) -> PlayRecord { PlayRecord(track: track, at: ago(days), seconds: 200) }
        let queen = song("a", "Queen", artistID: "UCq"), spotify = song("a", "QUEEN", provider: .spotify, artistID: "sp")
        let abba = song("b", "ABBA", artistID: "UCa"), nameless = song("c", "Upload")
        let plays = [queen, spotify, spotify, abba, abba, abba, abba, nameless, nameless, nameless].enumerated().map { play($1, Double($0 + 1)) }
            + (0..<5).map { _ in play(song("d", "Long Ago", artistID: "UCl"), 400) } + [play(song("e", "Once", artistID: "UCo"), 1)]
        let followed: [ReleaseRadar.Artist] = [.init(name: "Followed", provider: .soundcloud, id: "9"), .init(name: "Abba", provider: .spotify, id: "x"),
                                               .init(name: "Blocked", provider: .spotify, id: "b")]
        let artists = ReleaseRadar.artists(plays: plays, followed: followed, now: now, blocks: SuggestionBlocks([("artist:blocked", nil)]))
        #expect(artists.map { "\($0.provider.rawValue):\($0.id)" } == ["youtubeMusic:UCa", "spotify:sp", "soundcloud:9"])
    }
}
