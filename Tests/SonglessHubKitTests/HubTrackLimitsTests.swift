import Foundation
import Testing
@testable import SonglessHubKit

/// A track cut to the hub's limits: the same cases as the hub's HandoverTests (C# `TrackLimits.Fit`).
@Suite struct HubTrackLimitsTests {
    private struct Case: Decodable {
        var name: String
        var track: HubTrack
        var fitted: HubTrack
    }

    private struct Cases: Decodable {
        var cases: [Case]
    }

    @Test func theSharedCases() throws {
        let file = URL(fileURLWithPath: #filePath).deletingLastPathComponent().deletingLastPathComponent()
            .appendingPathComponent("SonglessLogicTests/Fixtures/hub-track-limits.json")
        let cases = try JSONDecoder().decode(Cases.self, from: Data(contentsOf: file)).cases
        #expect(cases.count >= 10)
        for c in cases {
            #expect(c.track.withinLimits() == c.fitted, "\(c.name)")
        }
    }

    @Test func aCutKeepsWholeCharacters() {
        #expect(HubTrackLimits.cut("abc", 5) == "abc")
        #expect(HubTrackLimits.cut("ab\u{1F600}", 3) == "ab")
        #expect(HubTrackLimits.cut("ab\u{1F600}", 4) == "ab\u{1F600}")
    }
}
