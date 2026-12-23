import Foundation
import Testing
@testable import SonglessLogic

/// What playlists fill, tidy and sort themselves by: SameSongs, SmartPlaylist, PlaylistLink and FlowOrder. The Windows
/// twin is windows/tests/OpenMusic.Core.Tests/PlaylistToolsTests.cs; both read the same fixtures.
@Suite struct PlaylistToolsTests {
    private static func song(_ id: String, _ title: String = "T", _ artists: String = "A", _ seconds: Double? = 200, playable: Bool = true) -> Track {
        let colon = id.firstIndex(of: ":")!
        return Track(providerID: String(id[id.index(after: colon)...]), provider: ProviderID(rawValue: String(id[..<colon]))!, title: title,
                     artists: artists.components(separatedBy: ", ").filter { !$0.isEmpty }.map { ArtistRef(name: $0) }, duration: seconds, isPlayable: playable)
    }

    // MARK: The same song

    @Test func theSameSongMoreThanOnce() throws {
        struct File: Decodable { var cases: [Case] }
        struct Case: Decodable {
            var name: String
            var songs: [Song]
            var duplicates: [[Int]]
            var versions: [[Int]]
        }
        struct Song: Decodable {
            var track: Track
            init(from decoder: any Decoder) throws {
                var c = try decoder.unkeyedContainer()
                let service = try c.decode(String.self), id = try c.decode(String.self)
                let title = try c.decode(String.self), artists = try c.decode(String.self)
                track = PlaylistToolsTests.song(service + ":" + id, title, artists, try c.decodeIfPresent(Double.self))
            }
        }
        for test in try JSONDecoder().decode(File.self, from: fixture("same-songs")).cases {
            let found = SameSongs.find(in: test.songs.map(\.track))
            #expect(found.duplicates == test.duplicates, "\(test.name)")
            #expect(found.versions == test.versions, "\(test.name)")
        }
    }

    @Test func songsWhoseRecordingIsThereAreNotNew() throws {
        struct File: Decodable { var more: [Case] }
        struct Case: Decodable { var name: String, have: [Song], songs: [Song], fresh: [String] }
        struct Song: Decodable {
            var track: Track
            init(from decoder: any Decoder) throws {
                var c = try decoder.unkeyedContainer()
                let service = try c.decode(String.self), id = try c.decode(String.self)
                let title = try c.decode(String.self), artists = try c.decode(String.self)
                track = PlaylistToolsTests.song(service + ":" + id, title, artists, try c.decodeIfPresent(Double.self))
            }
        }
        for test in try JSONDecoder().decode(File.self, from: fixture("same-songs")).more {
            #expect(SameSongs.notAmong(test.have.map(\.track), test.songs.map(\.track)).map(\.providerID) == test.fresh, "\(test.name)")
        }
        // A stand-in in the queue is the song it plays for.
        var standIn = Self.song("youtubeMusic:9", "Some Upload", "A Channel", 230)
        standIn.extra = ["substituteFor": "spotify:1"]
        #expect(SameSongs.notAmong([standIn], [Self.song("spotify:1", "Song", "Band")]).isEmpty)
    }

    @Test func theNextPagesOfAListHaveEachSongOnce() throws {
        struct File: Decodable { var later: [Case] }
        struct Case: Decodable { var name: String, have: [Song], songs: [Song], here: [String]?, follow: [String] }
        struct Song: Decodable {
            var track: Track
            init(from decoder: any Decoder) throws {
                var c = try decoder.unkeyedContainer()
                let service = try c.decode(String.self), id = try c.decode(String.self)
                let title = try c.decode(String.self), artists = try c.decode(String.self), seconds = try c.decodeIfPresent(Double.self)
                track = PlaylistToolsTests.song(service + ":" + id, title, artists, seconds, playable: c.isAtEnd)
            }
        }
        for test in try JSONDecoder().decode(File.self, from: fixture("same-songs")).later {
            let have = test.have.map(\.track), songs = test.songs.map(\.track)
            let here = Set((have + songs).filter { test.here?.contains($0.providerID) == true }.map(\.id))
            #expect(SameSongs.withoutCopies(songs, of: have, here: here).map(\.providerID) == test.follow, "\(test.name)")
        }
        #expect(SameSongs.withoutCopies([], of: [Self.song("spotify:1")]).isEmpty)
    }

    @Test func aSongIsKnownByWhatItIsCalledNow() {
        // Names are kept by id: another title or artist under the same id counts at once.
        let kept = Self.song("spotify:kept", "Hello", "Adele"), other = Self.song("youtubeMusic:other", "Hello", "Adele")
        #expect(SameSongs.recordings([kept, other]).count == 1)
        #expect(SameSongs.recordings([Self.song("spotify:kept", "Goodbye", "Adele"), other]).count == 2)
        #expect(SameSongs.recordings([Self.song("spotify:kept", "Hello", "Lionel Richie"), other]).count == 2)
        #expect(SameSongs.recordings([kept, other]).count == 1)
    }

    @Test func aCopyThatCantBePlayedIsWorthLess() {
        let gone = Self.song("spotify:1", playable: false), fine = Self.song("spotify:2")
        func worth(_ track: Track, downloaded: Bool = false, failed: Bool = false, liked: Bool = false) -> Int {
            SameSongs.worth(track, isDownloaded: downloaded, isFailed: failed, isLiked: liked)
        }
        // Its service still lists it, but the download said it can't be played.
        #expect(worth(fine) > worth(fine, failed: true, liked: true))
        #expect(worth(fine) > worth(gone, liked: true))
        // What is on this device plays, whatever became of it.
        #expect(worth(gone, downloaded: true) > worth(fine, liked: true))
        #expect(SameSongs.plays(gone, isDownloaded: true, isFailed: true) && !SameSongs.plays(fine, isDownloaded: false, isFailed: true))
    }

    @Test func aSongOnSeveralServicesIsOneRow() {
        let list = [Self.song("spotify:1", "Hello"), Self.song("youtubeMusic:2", "Other", "B"), Self.song("youtubeMusic:3", "Hello"),
                    Self.song("soundcloud:4", "Hello"), Self.song("spotify:5", "Goodbye"), Self.song("spotify:6", "Hello"), Self.song("youtubeMusic:7", "Hello")]
        let rows = SameSongs.oneRow(list) { $0.provider == .youtubeMusic ? 2 : 1 }
        #expect(rows.map(\.id) == ["youtubeMusic:3", "youtubeMusic:2", "spotify:5", "youtubeMusic:7"])
        #expect(rows[0].extra["alsoOn"] == "spotify,soundcloud")
        #expect(rows[1].extra["alsoOn"] == nil)
        #expect(SameSongs.oneRow(list.filter { $0.provider == .spotify }) { _ in 1 }.count == 3)
        // Downloads leave the same ones out, without noting copies for a row that isn't shown.
        let saved = SameSongs.leftOut(list) { $0.provider == .soundcloud ? 2 : 1 }
        #expect(saved == ["spotify:1", "youtubeMusic:3", "spotify:6", "youtubeMusic:7"])
        #expect(SameSongs.copies(of: list[3]).isEmpty)
        #expect(SameSongs.leftOut(list) { $0.provider == .youtubeMusic ? 2 : 1 } == Set(list.map(\.id)).subtracting(rows.map(\.id)))
    }

    @Test func theBestCopyIsTheFirstOfTheWorthiest() {
        #expect(SameSongs.best([1, 4, 6]) { $0 == 1 ? 0 : 5 } == 4)
        #expect(SameSongs.best([1, 4, 6]) { _ in 5 } == 1)
    }

    // MARK: Smart playlists

    private struct SmartFile: Decodable {
        struct Song: Decodable {
            var id: String, title: String, artist: String
            var seconds: Double?
            var plays: [Int64]
            var liked: Bool?, downloaded: Bool?, playable: Bool?
            var added: Int64
            var bpm: Double?
            var key: String?, energy: Double?
        }
        struct Case: Decodable {
            var name: String
            var rules: SmartRules
            var understood: Bool?
            var found: [String]
        }
        var now: Int64, day: String, seed: String
        var songs: [Song]
        var cases: [Case]

        var pool: SmartPool {
            SmartPool(songs.map { s in
                SmartSong(PlaylistToolsTests.song(s.id, s.title, s.artist, s.seconds, playable: s.playable ?? true), plays: s.plays.map { now - $0 * 86_400 },
                          isLiked: s.liked ?? false, isDownloaded: s.downloaded ?? false, added: now - s.added * 86_400, bpm: s.bpm,
                          key: s.key.flatMap { SongTraits.key(camelot: $0) }, energy: s.energy)
            })
        }
    }

    @Test func rulesFindTheirSongs() throws {
        let file = try JSONDecoder().decode(SmartFile.self, from: fixture("smart-playlists"))
        let pool = file.pool
        for test in file.cases {
            let found = SmartPlaylist.find(test.rules, in: pool, now: file.now, day: file.day, seed: file.seed).map(\.id)
            #expect(found == test.found, "\(test.name)")
            #expect(test.rules.isUnderstood == test.understood ?? true, "\(test.name)")
            // As the hub gets them they are read the same again.
            #expect(try JSONDecoder().decode(SmartRules.self, from: JSONEncoder().encode(test.rules)) == test.rules, "\(test.name)")
        }
    }

    @Test func theRandomOrderLastsADay() throws {
        let file = try JSONDecoder().decode(SmartFile.self, from: fixture("smart-playlists"))
        let pool = file.pool
        let rules = SmartRules(rules: [.init(.played, count: 1)], order: .random, limit: nil)
        func find(_ day: String, _ seed: String) -> [String] { SmartPlaylist.find(rules, in: pool, now: file.now, day: day, seed: seed).map(\.id) }
        #expect(find("2027-01-15", "x") == find("2027-01-15", "x"))
        #expect(Set((1...9).map { find("2027-01-0\($0)", "x") }).count > 1)
        #expect(Set((1...9).map { find("2027-01-15", "\($0)") }).count > 1)
        #expect(SmartPlaylist.day(utc("2026-03-04T23:59:00Z"), calendar: utcCalendar) == "2026-03-04")
    }

    @Test func songsTakenOutAreRememberedAndComeBack() {
        let rules = SmartRules(rules: [.init(.liked)], order: .newest)
        var less = rules
        less.leaveOut(["a", "b", "a"])
        #expect(less.without == ["a", "b"] && !less.asksTheSame(as: rules))
        var later = less
        later.filled = 5
        #expect(later.asksTheSame(as: less))
        less.takeBack(["a"])
        #expect(less.without == ["b"])
        less.takeBack(["b"])
        #expect(less == rules)
        less.leaveOut((0..<1200).map { "\($0)" })
        #expect(less.without?.count == SmartRules.mostLeftOut && less.without?.last == "1199")
    }

    // MARK: Keep Linked

    @Test func aLinkTakesWhatIsNewAndKnowsWhatIsGone() throws {
        struct File: Decodable { var compare: [Compare]; var due: [Due] }
        struct Compare: Decodable {
            struct After: Decodable { var songs: String?, own: String?, gone: String?, version: String? }
            var name: String, removed: String
            var songs: String?, own: String?, gone: String?
            var there: String, here: String
            var whole: Bool
            var add: String, remove: String
            var after: After
        }
        struct Due: Decodable { var daily: Bool?, checked: Int64?, tried: Int64?, opened: Bool, now: Int64, due: Bool }
        func ids(_ text: String?) -> [String]? { text.map { $0.map { "spotify:\($0)" } } }

        let file = try JSONDecoder().decode(File.self, from: fixture("linked-playlists"))
        for test in file.compare {
            var link = PlaylistLink(source: .init(provider: "spotify", id: "p", title: "P"))
            link.removed = test.removed
            link.version = "v1"
            link.songs = ids(test.songs)
            link.own = ids(test.own)
            link.gone = ids(test.gone)
            let change = link.compare(there: test.there.map { Self.song("spotify:\($0)") }, isWhole: test.whole, here: ids(test.here)!, version: "v2", now: 77)
            #expect(change.add.map(\.id) == ids(test.add), "\(test.name)")
            #expect(change.remove == ids(test.remove), "\(test.name)")
            #expect(change.link.songs == ids(test.after.songs), "\(test.name)")
            #expect(change.link.own == ids(test.after.own), "\(test.name)")
            #expect(change.link.gone == ids(test.after.gone), "\(test.name)")
            #expect(change.link.version == test.after.version && change.link.checked == 77, "\(test.name)")
        }
        for test in file.due {
            var link = PlaylistLink(source: .init(provider: "spotify", id: "p", title: "P"))
            link.daily = test.daily
            link.checked = test.checked
            #expect(link.isDue(now: test.now, opened: test.opened, tried: test.tried) == test.due, "\(test)")
        }
    }

    @Test func chosenSongsArentAskedAboutAgain() {
        var link = PlaylistLink(source: .init(provider: "spotify", id: "p", title: "P"))
        link.gone = ["a", "b"]
        link.settle(["a", "x"])
        #expect(link.gone == ["b"])
        link.settle(["b"])
        #expect(link.gone == nil)
    }

    @Test func anotherChoiceIsMadeForWaitingSongsToo() {
        var link = PlaylistLink(source: .init(provider: "spotify", id: "p", title: "P"))
        link.gone = ["a", "b"]
        var asked = link, kept = link, removed = link
        let none = asked.choose(.ask), stay = kept.choose(.keep), go = removed.choose(.remove)
        #expect(asked.gone == ["a", "b"] && none.isEmpty)
        #expect(kept.gone == nil && kept.removed == "keep" && stay.isEmpty)
        #expect(removed.gone == nil && removed.removed == "remove" && go == ["a", "b"])
    }

    // MARK: Sort for Flow

    @Test func sortedForFlow() throws {
        struct File: Decodable { var cases: [Case]; var long: Long }
        struct Long: Decodable { var count: Int; var order: [Int] }
        struct Case: Decodable {
            var name: String
            var keepsStart: Bool
            var songs: [Song?]
            var order: [Int]
            var before: Int, after: Int
            var unmeasured: [Int]?
        }
        struct Song: Decodable {
            var song: FlowOrder.Song
            init(from decoder: any Decoder) throws {
                var c = try decoder.unkeyedContainer()
                song = FlowOrder.Song(artist: try c.decode(String.self), start: try c.decodeIfPresent(Double.self), end: try c.decodeIfPresent(Double.self),
                                      startEnergy: try c.decode(Double.self), endEnergy: try c.decode(Double.self), key: try c.decodeIfPresent(Int.self))
            }
        }
        let file = try JSONDecoder().decode(File.self, from: fixture("flow-order"))
        for test in file.cases {
            let result = FlowOrder.arrange(test.songs.map { $0?.song ?? FlowOrder.Song(artist: "", isMeasured: false) }, keepsStart: test.keepsStart)
            #expect(result.order == test.order, "\(test.name)")
            #expect(result.before == test.before && result.after == test.after, "\(test.name)")
            #expect(result.unmeasured == test.unmeasured ?? [], "\(test.name)")
        }
        let many = FlowOrder.arrange(Self.many(file.long.count), keepsStart: true)
        #expect(many.order == file.long.order && many.after > many.before)
    }

    private static func many(_ count: Int) -> [FlowOrder.Song] {
        (0..<count).map { i in
            let tempo = 80 + (i * 37) % 97
            let bpm: Double? = i % 9 == 8 ? nil : Double(tempo)
            let start: Double = Double((i * 13) % 10) / 10
            let end: Double = Double((i * 7) % 10) / 10
            return FlowOrder.Song(artist: "\(i % 7)", start: bpm, end: bpm, startEnergy: start, endEnergy: end)
        }
    }

    // MARK: Long lists

    /// Five thousand songs are no reason to wait.
    @Test func fiveThousandSongs() {
        let songs: [Track] = (0..<5000).map { (i: Int) -> Track in
            let pair = i / 2
            let service = i % 2 == 0 ? "spotify" : "youtubeMusic"
            let seconds = Double(180 + pair % 90)
            return Self.song("\(service):\(i)", "Song \(pair)", "Artist \(pair % 300)", seconds)
        }
        #expect(SameSongs.find(in: songs).duplicates.count == 2500)
        let known: [SmartSong] = songs.enumerated().map { (i: Int, track: Track) -> SmartSong in
            SmartSong(track, plays: [Int64(i), Int64(i + 5000)], isLiked: i % 3 == 0)
        }
        let rules = SmartRules(rules: [.init(.played)], order: .random, limit: nil)
        let found = SmartPlaylist.find(rules, in: SmartPool(known), now: 1_000_000, day: "1", seed: "x")
        #expect(found.count == 1000)
    }
}
