import Foundation
import Testing
@testable import SonglessLogic

/// The Main Service, and pages without repeats from several services. The Windows twin is
/// windows/tests/OpenMusic.Core.Tests/MainServiceTests.cs; both read Fixtures/main-service.json and shelf-merge.json.
@Suite struct MainServiceTests {
    private struct Choices: Decodable {
        struct Of: Decodable { var saved: String, only: Bool, usable: [ProviderID], main: String }
        struct Shown: Decodable { var main: String, only: Bool, services: [ProviderID], shown: [ProviderID] }
        struct Plays: Decodable { var main: String, only: Bool, song: ProviderID, listed: Bool, from: ProviderID?, itself: Bool }
        struct Copy: Decodable {
            var service: ProviderID, playable: Bool, elsewhere: Bool
            init(from decoder: any Decoder) throws {
                var c = try decoder.unkeyedContainer()
                service = try c.decode(ProviderID.self)
                playable = try c.decode(Bool.self)
                elsewhere = try c.decode(Bool.self)
            }
        }
        struct Rows: Decodable { var main: String, copies: [Copy], row: ProviderID }
        struct Kept: Decodable {
            var service: ProviderID, elsewhere: Bool, saved: Bool, declined: Bool
            init(from decoder: any Decoder) throws {
                var c = try decoder.unkeyedContainer()
                service = try c.decode(ProviderID.self)
                elsewhere = try c.decode(Bool.self)
                saved = try c.decode(Bool.self)
                declined = try c.decode(Bool.self)
            }
        }
        struct Saved: Decodable { var main: String, copies: [Kept], saves: ProviderID }
        struct Heard: Decodable {
            var service: ProviderID, days: Double
            init(from decoder: any Decoder) throws {
                var c = try decoder.unkeyedContainer()
                service = try c.decode(ProviderID.self)
                days = try c.decode(Double.self)
            }
        }
        struct Mix: Decodable { var main: String, heard: [Heard], liked: [ProviderID], takes: ProviderID }
        var of: [Of], shown: [Shown], plays: [Plays], rows: [Rows], saved: [Saved], mix: [Mix]
    }

    private func choices() throws -> Choices { try JSONDecoder().decode(Choices.self, from: fixture("main-service")) }

    private func main(_ saved: String, only: Bool) -> MainService { .of(saved, only: only) { _ in true } }

    @Test func aServiceThatCantBeUsedLeavesAllOfThem() throws {
        for test in try choices().of {
            let main = MainService.of(test.saved, only: test.only) { test.usable.contains($0) }
            #expect(main.main?.rawValue ?? "" == test.main)
            for id in ProviderID.allCases { #expect(main.shows(id) == (main.main == nil || main.main == id)) }
        }
        #expect(["", "spotify", "tidal", nil].map(MainService.valid) == ["", "spotify", "", ""])
        #expect(MainService(main: .spotify, only: false).shows(.soundcloud))
    }

    @Test func theServicesAPageAsks() throws {
        for test in try choices().shown {
            #expect(main(test.main, only: test.only).shown(test.services) { $0 } == test.shown)
        }
    }

    @Test func whereASongPlaysFrom() throws {
        for test in try choices().plays {
            let main = main(test.main, only: test.only)
            #expect(main.playsFrom(test.song, listed: test.listed) == test.from, "\(test)")
            #expect(main.playsItself(test.song, listed: test.listed) == test.itself, "\(test)")
        }
    }

    @Test func whichCopyIsTheRow() throws {
        for test in try choices().rows {
            let songs = test.copies.map { song("Song", "Band", duration: 200, provider: $0.service, id: "1", playable: $0.playable) }
            let rows = SameSongs.oneRow(songs) { track in
                main(test.main, only: false).worth(track, playsElsewhere: test.copies.first { $0.service == track.provider }!.elsewhere)
            }
            #expect(rows.map(\.provider) == [test.row])
        }
    }

    @Test func whichCopyIsSaved() throws {
        for test in try choices().saved {
            let songs = test.copies.map { song("Song", "Band", duration: 200, provider: $0.service, id: "1") }
            let left = SameSongs.leftOut(songs) { track in
                let copy = test.copies.first { $0.service == track.provider }!
                return main(test.main, only: false).worth(track, playsElsewhere: copy.elsewhere, isDownloaded: copy.saved, isDeclined: copy.declined)
            }
            #expect(songs.filter { !left.contains($0.id) }.map(\.provider) == [test.saves], "\(test)")
        }
    }

    @Test func yourMixTakesTheMainServicesCopy() throws {
        let now = utc("2026-03-14T18:00:00Z")
        func copy(_ service: ProviderID) -> Track { song("Song", "Band", duration: 200, provider: service, id: "1") }
        for test in try choices().mix {
            let heard = test.heard.map { DailyMix.Heard(track: copy($0.service), at: now.addingTimeInterval(-$0.days * 86400)) }
            let mix = DailyMix.familiar(DailyMix.Source(heard: heard, liked: test.liked.map(copy), listed: []), day: "2026-03-14", now: now,
                                        services: Set(ProviderID.allCases), main: main(test.main, only: false).main)
            #expect(mix.map(\.provider) == [test.takes], "\(test)")
        }
    }

    // MARK: Pages

    private struct Pages: Decodable {
        struct Case: Decodable { var name: String, services: [Service], shelves: [Shown] }
        struct Service: Decodable {
            var shelves: [Shelf]
            init(from decoder: any Decoder) throws {
                var c = try decoder.unkeyedContainer()
                let service = try c.decode(ProviderID.self)
                var list = try c.nestedUnkeyedContainer()
                shelves = []
                while !list.isAtEnd {
                    var shelf = try list.nestedUnkeyedContainer()
                    let title = try shelf.decode(String.self)
                    var entries = try shelf.nestedUnkeyedContainer()
                    var items: [MediaItem] = []
                    while !entries.isAtEnd {
                        var i = try entries.nestedUnkeyedContainer()
                        let kind = try i.decode(String.self), id = try i.decode(String.self), name = try i.decode(String.self)
                        switch kind {
                        case "song":
                            let artist = try i.decode(String.self)
                            items.append(.track(song(name, artist, duration: try i.decodeIfPresent(Double.self), provider: service, id: id)))
                        case "playlist": items.append(.playlist(Playlist(providerID: id, provider: service, title: name)))
                        default: items.append(.album(MainServiceTests.album(service, id, kind, name, try i.decode(String.self))))
                        }
                    }
                    shelves.append(Shelf(id: title, title: title, style: .carousel, items: items))
                }
            }
        }
        struct Shown: Decodable {
            var text: String
            init(from decoder: any Decoder) throws {
                var c = try decoder.unkeyedContainer()
                text = "\(try c.decode(Int.self)) \(try c.decode(String.self)): \(try c.decode([String].self).joined(separator: ","))"
            }
        }
        struct Releases: Decodable { var name: String, albums: [[String]], shown: [String] }
        var cases: [Case], releases: [Releases]
    }

    private static func album(_ service: ProviderID, _ id: String, _ kind: String, _ title: String, _ artist: String) -> Album {
        Album(providerID: id, provider: service, title: title, artists: artist.isEmpty ? [] : [ArtistRef(name: artist)], kind: AlbumKind(rawValue: kind)!)
    }

    @Test func homeShowsASongOnce() throws {
        for test in try JSONDecoder().decode(Pages.self, from: fixture("shelf-merge")).cases {
            let shown = ShelfMerge.merge(test.services.map(\.shelves)).map { entry in
                "\(entry.service) \(entry.shelf.title): \(entry.shelf.items.map { String($0.id.split(separator: ":").last!) }.joined(separator: ","))"
            }
            #expect(shown == test.shelves.map(\.text), "\(test.name)")
        }
    }

    @Test func aSearchShowsAReleaseOnce() throws {
        for test in try JSONDecoder().decode(Pages.self, from: fixture("shelf-merge")).releases {
            let albums = test.albums.map { Self.album(ProviderID(rawValue: $0[0])!, $0[1], $0[2], $0[3], $0[4]) }
            #expect(ShelfMerge.onceAcrossServices(albums).map(\.providerID) == test.shown, "\(test.name)")
        }
    }
}
