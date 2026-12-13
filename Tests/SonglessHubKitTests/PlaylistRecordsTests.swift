import Foundation
import SonglessLogic
import Testing
@testable import SonglessHubKit

/// The collections `rule` and `link`. C# twin: PlaylistToolsTests.RulesAndLinksAreSharedRecords.
@MainActor
@Suite struct PlaylistRecordsTests {
    @Test func rulesAndLinksAreSharedRecords() throws {
        let store = SharedRecordStore(directory: nil, now: { 1000 })
        var rules = SmartRules(rules: [.init(.artist, text: "X", not: true), .init(.yearAgo, days: 3)], order: .random, limit: 50)
        rules.filled = 9
        #expect(store[.rule].set(rules, for: "M1").isDone)
        var link = PlaylistLink(source: .init(provider: "spotify", id: "p", title: "P"))
        link.daily = true
        link.songs = ["spotify:1"]
        #expect(store[.link].set(link, for: "M2").isDone)

        let backup = try #require(store.backup())
        let expected = try JSONDecoder().decode(HubJSON.self, from: Data("""
            {"rule": {"M1": {"all": true, "filled": 9, "limit": 50, "order": "random", "rules": [{"kind": "artist", "not": true, "text": "X"}, {"kind": "yearAgo", "days": 3}]}},
             "link": {"M2": {"daily": true, "removed": "ask", "songs": ["spotify:1"], "source": {"id": "p", "provider": "spotify", "title": "P"}}}}
            """.utf8))
        #expect(backup == expected)
        let other = SharedRecordStore(directory: nil, now: { 2000 })
        #expect(other.restore(backup) == 2)
        #expect(other[.rule]["M1"] == rules && other[.link]["M2"] == link)
    }

    /// What another app or an edited backup wrote: a record that can't be used isn't one, a damaged list counts as none.
    @Test func damagedRulesAndLinks() throws {
        let store = SharedRecordStore(directory: nil, now: { 1000 })
        let backup = try JSONDecoder().decode(HubJSON.self, from: Data("""
            {"rule": {"A": {"rules": [null]}, "B": {"rules": [{"kind": "liked"}], "without": ["a", null]},
                      "C": {"rules": [{"kind": "liked"}], "without": ["a"], "order": "newest"}},
             "link": {"A": {"source": {"provider": "spotify", "id": "p", "title": "P"}, "songs": [null], "gone": 5, "own": ["x"]},
                      "B": {"source": null},
                      "C": {"source": {"provider": "spotify", "id": "p", "title": "P"}, "songs": ["a"], "own": [1], "gone": ["b"]}}}
            """.utf8))
        #expect(store.restore(backup) == 6)
        let rules = store[.rule], links = store[.link]
        #expect(rules["A"] == nil && rules.all.count == 2)
        #expect(rules["B"]?.rules.count == 1 && rules["B"]?.without == nil)
        #expect(rules["C"]?.without == ["a"])
        let first = try #require(links["A"]), last = try #require(links["C"])
        #expect(first.songs == nil && first.gone == nil && first.own == ["x"])
        #expect(links["B"] == nil)
        #expect(last.songs == ["a"] && last.own == nil && last.gone == ["b"])
    }

    @Test func recordsOfDeletedPlaylistsMakeRoom() {
        var now: Int64 = 1_000_000_000_000
        let store = SharedRecordStore(directory: nil, now: { now })
        let links = store[.link]
        let link = PlaylistLink(source: .init(provider: "spotify", id: "p", title: "P"))
        links.set(["here": link, "recent": link, "gone": link])
        // Of playlists that didn't come from the other device yet.
        for i in links.count..<(links.cap - 1) { links.set(link, for: "other \(i)") }
        let here: Set<String> = ["here", "recent"], gone: Set<String> = ["recent", "gone"]
        // Not full: nothing goes.
        let early = links.makeRoom(here: here, gone: gone)
        #expect(early && links["gone"] != nil)
        links.set(link, for: "one more")
        let full = links.set(link, for: "too many")
        #expect(full == .full)
        let made = links.makeRoom(here: here, gone: gone)
        #expect(made && links["gone"] == nil && links["recent"] != nil && links.count == links.cap - 1)
        links.set(link, for: "again")
        let none = links.makeRoom(here: here, gone: gone)
        #expect(!none)
        // After a month the others won't come anymore.
        now += 31 * 86_400_000
        let later = links.makeRoom(here: ["here"], gone: [])
        #expect(later && Set(links.all.keys) == ["here"])
    }
}
