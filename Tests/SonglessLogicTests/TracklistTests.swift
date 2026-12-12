import Foundation
import Testing
@testable import SonglessLogic

/// The songs of a DJ set. The Windows twin is windows/tests/OpenMusic.Core.Tests/TracklistTests.cs; both read
/// Fixtures/tracklists.json (made-up sets).
@Suite struct TracklistTests {
    private struct Cases: Decodable {
        struct List: Decodable { var name: String; var duration: Double?; var text: String; var songs: [TracklistEntry]? }
        struct Search: Decodable { var title: String; var artist: String?; var search: String? }
        struct Walk: Decodable { var starts: [Double]; var duration: Double; var at: [[Double]]; var next: [[Double?]]; var previous: [[Double]] }
        var lists: [List]
        var searches: [Search]
        var walk: Walk
    }

    private let cases: Cases
    init() throws { cases = try JSONDecoder().decode(Cases.self, from: fixture("tracklists")) }

    @Test func lists() {
        for c in cases.lists { #expect(Tracklist.parse(c.text, duration: c.duration)?.entries == c.songs, "\(c.name)") }
    }

    @Test func searches() {
        for c in cases.searches { #expect(TracklistEntry(start: 0, title: c.title, artist: c.artist).searchText == c.search, "\(c.title)") }
    }

    @Test func walking() {
        let walk = cases.walk
        let list = Tracklist(entries: walk.starts.map { TracklistEntry(start: $0, title: "a") })
        for c in walk.at { #expect(list.index(at: c[0]) == Int(c[1]), "\(c)") }
        for c in walk.next { #expect(list.next(after: c[0]!) == c[1], "\(c)") }
        for c in walk.previous { #expect(list.previous(before: c[0]) == c[1], "\(c)") }
        #expect(list.end(of: 0, duration: walk.duration) == walk.starts[1])
        #expect(list.end(of: 2, duration: walk.duration) == walk.duration)
        #expect(Tracklist(entries: [TracklistEntry(start: 5, title: "a")]).index(at: 1) == nil)
    }
}
