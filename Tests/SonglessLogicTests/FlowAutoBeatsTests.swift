import Foundation
import Testing
@testable import SonglessLogic

/// Flow picks a transition's length (beats 0, "Automatic"): the cases shared with the Windows port in
/// windows/tests/OpenMusic.Core.Tests/Fixtures/flow-auto-beats.json (written by scripts/windows-fixtures/flow-auto-beats.py,
/// checked there by FlowAutoBeatsTests.cs), so both planners pick the same length and place it the same way; the old
/// default read as automatic, and the JSON of both.
struct FlowAutoBeatsTests {
    struct Expected: Decodable {
        var style: TransitionStyle
        var beats: Int
        var outStart: Double
        var outEnd: Double
        var inStart: Double
        var rate: Double
    }

    struct Case: Decodable {
        var name: String
        var a: FlowInfo
        var b: FlowInfo
        var aEnd: Double
        var choice: TransitionChoice
        var effects: Bool
        var expect: Expected?
    }

    struct StoredChoice: Decodable {
        var json: TransitionChoice
        var beats: Int
        var written: String?
        var plays: FlowVersion
    }

    struct Fixture: Decodable {
        var cases: [Case]
        var choices: [StoredChoice]
    }

    static func fixture() throws -> Fixture {
        let root = URL(fileURLWithPath: #filePath).deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent()
        let url = root.appendingPathComponent("windows/tests/OpenMusic.Core.Tests/Fixtures/flow-auto-beats.json")
        return try JSONDecoder().decode(Fixture.self, from: Data(contentsOf: url))
    }

    @Test func plansAsTheSharedCasesSay() throws {
        let fixture = try Self.fixture()
        #expect(fixture.cases.count >= 15)
        for c in fixture.cases {
            let plan = FlowPlanner.plan(a: c.a, b: c.b, aEnd: c.aEnd, choice: c.choice, effects: c.effects)
            guard let e = c.expect else {
                #expect(plan == nil, "\(c.name)")
                continue
            }
            guard let plan else {
                Issue.record("\(c.name): no plan")
                continue
            }
            #expect(plan.style == e.style, "\(c.name)")
            #expect(plan.beats == e.beats, "\(c.name)")
            #expect(abs(plan.outStart - e.outStart) < 1e-6, "\(c.name)")
            #expect(abs(plan.outEnd - e.outEnd) < 1e-6, "\(c.name)")
            #expect(abs(plan.inStart - e.inStart) < 1e-6, "\(c.name)")
            #expect(abs(plan.rate - e.rate) < 1e-6, "\(c.name)")
            // The same again (nothing random, nothing remembered).
            #expect(FlowPlanner.plan(a: c.a, b: c.b, aEnd: c.aEnd, choice: c.choice, effects: c.effects) == plan, "\(c.name)")
        }
    }

    @Test func storedChoicesReadAndWrite() throws {
        for c in try Self.fixture().choices {
            #expect(c.json.beats == c.beats, "\(c.beats)")
            #expect(c.json.isAutomaticLength == (c.beats == 0))
            let data = try JSONEncoder().encode(c.json)
            #expect(try JSONDecoder().decode(TransitionChoice.self, from: data) == c.json)
            // An app from before there were two Flows doesn't know "flow" and "blend": it has to see the same length.
            var older = try #require(try JSONSerialization.jsonObject(with: data) as? [String: Any])
            older["flow"] = nil
            older["blend"] = nil
            #expect(try JSONDecoder().decode(TransitionChoice.self, from: JSONSerialization.data(withJSONObject: older)).beats == c.beats)
            // Which Flow plays it: with Flow Classic on, only one kept with the other one isn't Classic's.
            func plays(_ on: FlowVersion) -> FlowVersion {
                c.json.style == .auto && c.json.mix == nil && FlowTaste.used(for: c.json, version: on, taste: FlowTaste()) != nil ? .experimental : .classic
            }
            #expect(plays(.experimental) == c.plays, "\(c.json)")
            #expect(plays(.classic) == (c.json.version == .experimental ? .experimental : .classic), "\(c.json)")
            if let written = c.written {
                let mine = try JSONSerialization.jsonObject(with: data) as? NSDictionary
                let theirs = try JSONSerialization.jsonObject(with: Data(written.utf8)) as? NSDictionary
                #expect(mine != nil && mine == theirs, "\(written)")
            }
        }
    }

    @Test func theDefaultIsAnAutomaticLength() throws {
        let choice = TransitionChoice()
        #expect(choice.style == .auto)
        #expect(choice.beats == TransitionChoice.automaticBeats)
        #expect(choice.isAutomaticLength)
        #expect(TransitionChoice.lengthOptions == [0, 4, 8, 16, 32])
        var sixteen = choice
        sixteen.beats = 16
        #expect(!sixteen.isAutomaticLength)
        // Picked on purpose, the old default's shape stays 16 through a save and a load.
        #expect(try JSONDecoder().decode(TransitionChoice.self, from: JSONEncoder().encode(sixteen)) == sixteen)
        // Written by an older app: the old default becomes automatic, any other length stays.
        let old = try JSONDecoder().decode(TransitionChoice.self, from: Data(#"{"style":"auto","beats":16}"#.utf8))
        #expect(old.isAutomaticLength)
        let blend = try JSONDecoder().decode(TransitionChoice.self, from: Data(#"{"style":"blend","beats":16}"#.utf8))
        #expect(blend.beats == 16)
    }
}
