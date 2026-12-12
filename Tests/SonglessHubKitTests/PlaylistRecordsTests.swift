import Foundation
import SonglessLogic
import Testing
@testable import SonglessHubKit

/// The collections `rule` and `link`. C# twin: PlaylistToolsTests.RulesAndLinksAreSharedRecords.
@MainActor
@Suite struct PlaylistRecordsTests {
    @Test func rulesAndLinksAreSharedRecords() throws {
        let store = SharedRecordStore(directory: nil, now: { 1000 })
        var rules = SmartRules(rules: [.init(.artist, text: "X", not: true)], order: .random, limit: 50)
        rules.filled = 9
        #expect(store[.rule].set(rules, for: "M1").isDone)
        var link = PlaylistLink(source: .init(provider: "spotify", id: "p", title: "P"))
        link.daily = true
        link.songs = ["spotify:1"]
        #expect(store[.link].set(link, for: "M2").isDone)

        let backup = try #require(store.backup())
        let expected = try JSONDecoder().decode(HubJSON.self, from: Data("""
            {"rule": {"M1": {"all": true, "filled": 9, "limit": 50, "order": "random", "rules": [{"kind": "artist", "not": true, "text": "X"}]}},
             "link": {"M2": {"daily": true, "removed": "ask", "songs": ["spotify:1"], "source": {"id": "p", "provider": "spotify", "title": "P"}}}}
            """.utf8))
        #expect(backup == expected)
        let other = SharedRecordStore(directory: nil, now: { 2000 })
        #expect(other.restore(backup) == 2)
        #expect(other[.rule]["M1"] == rules && other[.link]["M2"] == link)
    }
}
