import Foundation
import Testing
@testable import SonglessLogic

/// Which song of a service a file is, Your Files in Search, and that own songs are never downloaded. The Windows twins are
/// OwnMatchingTests.cs and OwnSearchTests.cs; both read Fixtures/own-matching.json, own-search.json and own-downloads.json.
@Suite struct OwnMatchingTests {
    struct Named: Decodable {
        var title: String, artists: [String], id: String?, seconds: Double?, isrc: String?, plays: Bool?, alsoOn: [String]?, album: String?, guessed: Bool?

        var track: Track {
            let parts = (id ?? "local:own").split(separator: ":", maxSplits: 1).map(String.init)
            var extra: [String: String] = [:]
            extra["isrc"] = isrc
            extra["alsoOn"] = alsoOn?.joined(separator: ",")
            return Track(providerID: parts[1], provider: ProviderID(rawValue: parts[0])!, title: title, artists: artists.map { ArtistRef(name: $0) },
                         album: album.map { AlbumRef(title: $0) }, duration: seconds, isPlayable: plays ?? true, extra: extra)
        }
    }

    private struct Song: Decodable {
        var id: String, title: String, artists: [String], album: String?, albumArtist: String?, cover: String?, text: String?
        var link: String?, none: Bool?, looked: Int64?, textLooked: Int64?, places: Int?, state: OwnSong.State?, hidden: Bool?, guessed: Bool?

        func put(in library: inout OwnLibrary) {
            var song = OwnSong(id: id, print: id, title: title)
            (song.artists, song.album, song.albumArtist, song.cover, song.text) = (artists, album, albumArtist, cover, text)
            (song.looked, song.textLooked, song.state, song.isGuessed) = (looked, textLooked, state ?? .ok, guessed ?? false)
            song.places = (0..<(places ?? 1)).map { OwnPlace(root: "R", path: "\(id)-\($0).mp3", size: 1, changed: 1) }
            if let link { song.link = OwnMatch(song: Track(id: link, images: []), byHand: false, at: 1) }
            if none == true { song.link = OwnMatch(song: nil, byHand: true, at: 1) }
            library.take(song)
            if hidden == true { library.hide([id]) }
        }
    }

    private struct Cases: Decodable {
        struct Answer: Decodable {
            struct Expect: Decodable { var answer: String, song: String?, maybe: [String] }
            var name: String, song: Named, candidates: [Named], expect: Expect
        }
        struct Asks: Decodable {
            struct Expect: Decodable { var asked: [String], answer: String, looked: Bool }
            var name: String, says: [String: String], expect: Expect
        }
        struct Next: Decodable { var name: String, now: Int64, songs: [Song], expect: String? }
        struct List: Decodable { var name: String, now: Int64, songs: [Song], expect: [String] }
        var answers: [Answer], asks: [Asks], next: [Next], covers: [List], lyrics: [List]
    }

    private let cases: Cases

    init() throws { cases = try JSONDecoder().decode(Cases.self, from: fixture("own-matching")) }

    private func shown(_ songs: [Song]) -> [OwnSong] {
        var library = OwnLibrary()
        for song in songs { song.put(in: &library) }
        return library.shown
    }

    @Test func onlyTheSameRecordingIsSure() {
        #expect(cases.answers.count >= 38)
        for c in cases.answers {
            let answer = OwnMatching.answer(c.candidates.map(\.track), c.song.track, isrc: c.song.isrc, isGuessed: c.song.guessed == true)
            #expect(answer.kind.rawValue == c.expect.answer && answer.song?.id == c.expect.song, "\(c.name)")
            #expect(answer.maybe.map(\.id) == c.expect.maybe, "\(c.name)")
        }
    }

    private actor Asked {
        private(set) var services: [String] = []
        func note(_ service: String) { services.append(service) }
    }

    @Test func servicesAreAskedInTurn() async throws {
        let song = Track(providerID: "a", provider: .local, title: "Testton 1", artists: [ArtistRef(name: "Testkünstler")], duration: 200)
        for c in cases.asks {
            let asked = Asked()
            var services: [ProviderID: @Sendable (String) async throws -> [Track]] = [:]
            for (name, says) in c.says {
                let service = try #require(ProviderID(rawValue: name))
                services[service] = { query in
                    await asked.note(name)
                    #expect(query == "Testton 1 Testkünstler")
                    if says == "failed" { throw URLError(.notConnectedToInternet) }
                    guard says != "none" else { return [] }
                    return [Track(providerID: "1", provider: service, title: "Testton 1", artists: song.artists, duration: says == "sure" ? 200 : 210)]
                }
            }
            let answer = try await OwnMatching.ask(song, isrc: nil, services)
            #expect(await asked.services == c.expect.asked, "\(c.name)")
            #expect(answer.kind.rawValue == c.expect.answer && answer.isLooked == c.expect.looked, "\(c.name)")
            #expect((answer.kind == .unsure) == !answer.maybe.isEmpty, "\(c.name)")
        }
    }

    @Test func aStoppedSearchSaysNothing() async {
        let song = Track(providerID: "a", provider: .local, title: "Testton 1", artists: [ArtistRef(name: "Testkünstler")], duration: 200)
        let search = Task {
            try await OwnMatching.ask(song, isrc: nil, [.youtubeMusic: { _ in
                try await Task.sleep(for: .seconds(60))
                return []
            }])
        }
        search.cancel()
        await #expect(throws: CancellationError.self) { try await search.value }
    }

    @Test func whatMayBeAskedFor() {
        for c in cases.next { #expect(OwnMatching.next(shown(c.songs), now: c.now)?.id == c.expect, "\(c.name)") }
        for c in cases.covers { #expect(OwnMatching.forCovers(shown(c.songs), now: c.now).map(\.id) == c.expect, "\(c.name)") }
        for c in cases.lyrics { #expect(OwnMatching.forLyrics(shown(c.songs), now: c.now).map(\.id) == c.expect, "\(c.name)") }
    }

    @Test func suggestionsAreKeptUntilThereIsAMatch() throws {
        var library = OwnLibrary()
        try #require(cases.next.first?.songs.last).put(in: &library)
        let song = try #require(library.shown.first)
        let found = Track(providerID: "9", provider: .soundcloud, title: "Testton 1", artists: [ArtistRef(name: "Testkünstler")], duration: 9,
                          artwork: Artwork(url: URL(string: "https://i1.sndcdn.com/artworks-x-t500x500.jpg")))
        library.setLooked(song.id, OwnAnswer(kind: .unsure, maybe: Array(repeating: found, count: 7), isLooked: false), now: 50)
        #expect(library.song(song.id)?.looked == nil && library.song(song.id)?.maybe.count == 5)
        #expect(library.song(song.id)?.maybe.first?.track == found)
        library.setLooked(song.id, OwnAnswer(kind: .none, isLooked: true), now: 50)
        #expect(library.song(song.id)?.looked == 50 && library.song(song.id)?.maybe == [])
        library.setLink(song.id, OwnMatch(song: found, byHand: true, at: 60))
        #expect(library.song(song.id)?.looked == nil && library.song(song.id)?.track.extra == [OwnShare.linkKey: "soundcloud:9"])
        library.setTextLooked(song.id, now: 70)
        #expect(library.song(song.id)?.textLooked == 70)
        library.setText(song.id, "lrclib")
        #expect(library.song(song.id)?.textLooked == nil)
    }

    // MARK: Search

    private struct Search: Decodable {
        struct Entry: Decodable {
            var id: String, title: String, artists: [String], album: String?, albumArtist: String?, added: Int64, guessed: Bool?, file: String?
            var hidden: Bool?, places: Int?, state: OwnSong.State?
        }
        struct Query: Decodable { var query: String, expect: [String] }
        struct Own: Decodable {
            var id: String, title: String, artists: [String], seconds: Double, here: Bool?, guessed: Bool?, format: String?, kbps: Int?
        }
        struct Join: Decodable {
            struct Row: Decodable, Equatable { var id: String, alsoOn: [String] }
            struct Expect: Decodable { var own: [Row], services: [String], more: Bool }
            var name: String, own: [Own], services: [Named], expect: Expect
        }
        var library: [Entry], search: [Query], join: [Join]
    }

    @Test func everyWordIsSomewhere() throws {
        let cases = try JSONDecoder().decode(Search.self, from: fixture("own-search"))
        var library = OwnLibrary()
        for entry in cases.library {
            var song = OwnSong(id: entry.id, print: entry.id, title: entry.title)
            (song.artists, song.album, song.albumArtist, song.added) = (entry.artists, entry.album, entry.albumArtist, entry.added)
            (song.isGuessed, song.state) = (entry.guessed ?? false, entry.state ?? .ok)
            song.places = entry.places == 0 ? [] : [OwnPlace(root: "R", path: entry.file ?? "\(entry.id).mp3", size: 1, changed: 1)]
            library.take(song)
            if entry.hidden == true { library.hide([entry.id]) }
        }
        for c in cases.search { #expect(library.search(c.query).map(\.id) == c.expect, "\(c.query)") }
        // A name the listener took counts at once.
        library.setNames("local:c", OwnSong.Names(title: "Zirpen", artists: ["Grille"]))
        #expect(library.search("zirpen grille").map(\.id) == ["local:c"] && library.search("rauschen").isEmpty)
    }

    @Test func aSingleFilesNameIsItsRoots() {
        var library = OwnLibrary()
        library.addRoot(OwnRoot(id: "F", kind: .file, name: "Aufnahme 9.mp3"))
        var song = OwnSong(id: "local:a", print: "a", title: "Klick")
        song.isGuessed = true
        song.places = [OwnPlace(root: "F", path: "", size: 1, changed: 1)]
        library.take(song)
        #expect(library.search("aufnahme").count == 1)
    }

    @Test func aFileHereTakesTheServicesRows() throws {
        for c in try JSONDecoder().decode(Search.self, from: fixture("own-search")).join {
            let own = c.own.map { entry in
                var song = OwnSong(id: entry.id, print: entry.id, title: entry.title)
                (song.artists, song.seconds, song.format, song.kbps) = (entry.artists, entry.seconds, entry.format ?? "mp3", entry.kbps)
                song.isGuessed = entry.guessed ?? false
                return OwnHit(song, isHere: entry.here ?? true)
            }
            let found = OwnSearch.join(own, c.services.map(\.track))
            let rows = found.own.map { Search.Join.Row(id: $0.id, alsoOn: ($0.extra["alsoOn"] ?? "").split(separator: ",").map(String.init)) }
            #expect(rows == c.expect.own, "\(c.name)")
            #expect(found.services.map(\.id) == c.expect.services && found.hasMore == c.expect.more, "\(c.name)")
        }
    }

    // MARK: Downloads

    private struct Downloads: Decodable {
        struct List: Decodable {
            struct Expect: Decodable { var state: String?, done: Int?, count: Int? }
            var name: String, songs: [[String]], expect: Expect
        }
        struct Queue: Decodable { var name: String, songs: [String], standsFor: [String: String]?, expect: [String] }
        var lists: [List], queue: [Queue]
    }

    @Test func ownSongsAreNeverDownloaded() throws {
        let cases = try JSONDecoder().decode(Downloads.self, from: fixture("own-downloads"))
        for c in cases.lists {
            let tracks = c.songs.enumerated().map { Track(id: "\($1[0]):\($0)", images: []) }
            let standing = Dictionary(uniqueKeysWithValues: zip(tracks.map(\.id), c.songs.map { $0[1] }))
            let row = CollectionDownloads(tracks) { track -> CollectionDownloads.Song in
                switch standing[track.id] {
                case "waiting": .waiting
                case "saved": .saved
                case "failed": .failed
                default: .none
                }
            }
            #expect(row.map { "\($0.state)" } == c.expect.state, "\(c.name)")
            #expect(row?.done == c.expect.done && row?.count == c.expect.count, "\(c.name)")
        }
        for c in cases.queue {
            let tracks = c.songs.map { id in
                var track = Track(id: id, images: [])
                track.extra["substituteFor"] = c.standsFor?[id]
                return track
            }
            #expect(CollectionDownloads.downloadable(tracks).map(\.id) == c.expect, "\(c.name)")
        }
        // A list that is still empty is what it was.
        #expect(CollectionDownloads([], standing: { _ in .none })?.state == .downloaded)
    }
}
