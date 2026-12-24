import Foundation
import Testing
@testable import SonglessLogic

/// Transitions moved by beats before places were kept: which end they are counted back from (`TransitionPlaces.movedLength`),
/// and the places the iPhone writes down for them (`TransitionChoice.withPlaces`). The shared cases are in
/// Fixtures/transition-moved.json, which Windows runs too (and writes: MovedTransitionTests.cs).
struct MovedTransitionTests {
    private struct Shared: Decodable {
        struct Length: Decodable { var stated: Double?, real: Double?, moved: Double? }
        struct Expected: Decodable {
            var style: TransitionStyle, recipe: FlowRecipe?, blend: FlowBlend?, beats: Int
            var outStart: Double, outEnd: Double, inStart: Double, rate: Double
        }
        struct Plan: Decodable {
            var name: String, tail: String, intro: String, real: Double, stated: Double, rateA: Double
            var choice: TransitionChoice, taste: FlowTaste?, expect: Expected, settled: TransitionChoice?
        }
        var length: [Length], grids: [String: BeatGrid], plan: [Plan]
    }

    private static func shared() throws -> Shared { try JSONDecoder().decode(Shared.self, from: fixture("transition-moved")) }

    private static func edges(_ real: Double, _ stated: Double?) -> FlowEdges {
        FlowEdges(startA: 0, endA: real, startB: 0, endB: 200, repeats: false, movedFrom: TransitionPlaces.movedLength(stated: stated, real: real))
    }

    private static func songs(_ root: Shared, _ c: Shared.Plan) throws -> (a: FlowInfo, b: FlowInfo) {
        (FlowInfo(intro: nil, tail: try #require(root.grids[c.tail]), lead: 0.1, length: c.real),
         FlowInfo(intro: try #require(root.grids[c.intro]), tail: nil, lead: 0.2, length: 200))
    }

    private static func plan(_ songs: (a: FlowInfo, b: FlowInfo), _ c: Shared.Plan, _ choice: TransitionChoice, _ edges: FlowEdges) -> FlowPlan? {
        var (a, b) = songs
        let held = choice.fitted(edges)
        a.place = held.outAt.flatMap { TransitionPlaces.knownAt(a, place: Double($0) / 1000, leaving: true) }
        b.place = held.inAt.flatMap { TransitionPlaces.knownAt(b, place: Double($0) / 1000, leaving: false) }
        return FlowPlanner.plan(a: a, b: b, aEnd: edges.endA, choice: held, rateA: c.rateA, rateB: 1, taste: c.taste, edges: edges)
    }

    private static func same(_ e: Shared.Expected, _ plan: FlowPlan?, _ name: String) {
        guard let plan else {
            Issue.record("\(name): no plan")
            return
        }
        #expect(plan.style == e.style && plan.recipe == e.recipe && plan.score?.blend == e.blend && plan.beats == e.beats, "\(name): \(plan.way), \(plan.beats)")
        #expect(abs(plan.outStart - e.outStart) <= 0.0005 && abs(plan.outEnd - e.outEnd) <= 0.0005 && abs(plan.inStart - e.inStart) <= 0.0005, "\(name): \(plan.outStart)")
        #expect(abs(plan.rate - e.rate) < 1e-6, "\(name)")
    }

    @Test func theLengthTheyWereMadeWith() throws {
        let cases = try Self.shared().length
        #expect(cases.count >= 10)
        for c in cases { #expect(TransitionPlaces.movedLength(stated: c.stated, real: c.real) == c.moved, "\(c)") }
    }

    @Test func whereTheyPlayAndWhatIsWrittenDown() throws {
        let root = try Self.shared()
        #expect(root.plan.count >= 40)
        for c in root.plan {
            let songs = try Self.songs(root, c), edges = Self.edges(c.real, c.stated)
            let made = Self.plan(songs, c, c.choice, edges)
            Self.same(c.expect, made, c.name)
            guard let made else { continue }
            let placed = c.choice.withPlaces(of: made, a: songs.a, b: songs.b, measuredA: songs.a, measuredB: songs.b, edges: edges, rateA: c.rateA, rateB: 1, taste: c.taste)
            #expect(placed == c.settled, "\(c.name)")
            // Written down they lie there whatever the song's length is taken to be, and are written down only once.
            guard let placed else { continue }
            for stated in [nil, c.stated, 179, 181] as [Double?] { Self.same(c.expect, Self.plan(songs, c, placed, Self.edges(c.real, stated)), c.name + ", settled") }
            #expect(placed.withPlaces(of: made, a: songs.a, b: songs.b, measuredA: songs.a, measuredB: songs.b, edges: edges, rateA: c.rateA, rateB: 1, taste: c.taste) == nil)
        }
    }

    /// The released iPhone took the service's length where iOS reported twice the real one, else the reported one: a song streamed or
    /// kept as YouTube hands it out, but not HLS or the flat file a PC sent. Moved transitions are counted from that very end.
    @Test func onTheIPhoneAsItsReleasedPlayer() {
        func released(_ reported: Double, _ expected: Double) -> Double { reported > expected * 1.5 ? expected : reported }
        func real(_ reported: Double, _ expected: Double) -> Double { reported > expected * 1.5 ? reported / 2 : reported }
        for expected in stride(from: 40.0, through: 600, by: 7) {
            for off in [-1.4, -0.93, -0.5, 0.07, 0.49, 0.99, 1.6] {
                for reported in [(expected + off) * 2, expected + off] {
                    let length = real(reported, expected)
                    let moved = TransitionPlaces.movedLength(stated: expected, reported: reported, real: length)
                    #expect(abs((moved ?? length) - released(reported, expected)) < 1e-9, "\(reported), \(expected)")
                }
            }
        }
        #expect(TransitionPlaces.movedLength(stated: 160, reported: 160.07, real: 160.07) == nil)
        #expect(TransitionPlaces.movedLength(stated: 160, reported: 320.14, real: 160.07) == 160)
        #expect(TransitionPlaces.movedLength(stated: 160, reported: nil, real: 160.07) == nil)
        #expect(TransitionPlaces.movedLength(stated: nil, reported: 320.14, real: 320.14) == nil)
    }

    /// Where the beat isn't measured, nothing is written down: it goes on being counted from the length it was made with.
    @Test func notWithoutTheBeatThere() throws {
        let root = try Self.shared()
        let c = try #require(root.plan.first { $0.settled != nil })
        let songs = try Self.songs(root, c), edges = Self.edges(c.real, c.stated)
        let made = try #require(Self.plan(songs, c, c.choice, edges))
        var unknown = songs.a
        unknown.tail = nil
        #expect(c.choice.withPlaces(of: made, a: songs.a, b: songs.b, measuredA: unknown, measuredB: songs.b, edges: edges, rateA: 1, rateB: 1, taste: c.taste) == nil)
    }

    /// The moves stay beside the places, for apps that don't know those. Once a place doesn't count they don't either: Flow's own
    /// transition follows.
    @Test func movesBesideAPlaceDontCount() {
        var kept = TransitionChoice(style: .blend, beats: 16)
        (kept.outShift, kept.inShift, kept.outAt, kept.inAt) = (-32, 4, 154_100, 2_167)
        let edges = Self.edges(179.07, 180), held = kept.fitted(edges), passed = kept.fitted(edges, now: 160)
        #expect(held.outAt == 154_100 && held.inAt == 2_167 && held.outShift == 0 && held.inShift == 0)
        #expect(passed.outAt == nil && passed.inAt == 2_167 && passed.outShift == 0 && passed.inShift == 0)
        #expect(edges.end(for: passed) == 179.07)
        let moved = kept.withoutPlaces()
        #expect(moved.fitted(edges) == moved && edges.end(for: moved) == 180)
    }

    /// What the iPhone writes down is only just newer than what there was: it takes its place on the other devices, but not that
    /// of a change made there meanwhile, and it isn't stamped as one made here.
    @Test func theLedgerSettlesAPair() {
        let moved = TransitionChoice(style: .blend, beats: 16, outShift: -32)
        var placed = moved
        (placed.outAt, placed.inAt, placed.version) = (154_100, 200, .classic)
        var ledger = TransitionLedger()
        ledger.observe(songs: [:], pairs: ["a>b": moved], now: 5_000)
        let settled = ledger.settle(pair: "a>b", placed), unknown = ledger.settle(pair: "a>c", placed)
        #expect(settled && !unknown)
        #expect(ledger.changes == ["pair:a>b": TransitionLedger.legacyStamp + 1])
        let changed = ledger.observe(songs: [:], pairs: ["a>b": placed], now: 6_000)
        #expect(!changed && ledger.changes == ["pair:a>b": TransitionLedger.legacyStamp + 1])
        #expect(ledger.pending(known: ["pair:a>b": TransitionLedger.legacyStamp], songs: [:], pairs: ["a>b": placed]).map(\.choice) == [placed])
        // A device where it was changed meanwhile keeps its own.
        #expect(TransitionLedger.takes(updatedAt: 1_001, deleted: false, changed: 1_000, removed: nil))
        #expect(!TransitionLedger.takes(updatedAt: 1_001, deleted: false, changed: 4_000, removed: nil))
    }

    /// Two iPhones that wrote a pair down while neither knew of the other end up with the same one, whichever reaches the hub first.
    /// A change made on a third device meanwhile stands on both.
    @Test func twoIPhonesSettleTheSamePair() throws {
        let key = "a>b", id = "pair:a>b", moved = TransitionChoice(style: .blend, beats: 16, outShift: -32)
        for changedMeanwhile in [false, true] {
            for first in 0...1 {
                var choices = [moved, moved], ledgers = [TransitionLedger(), TransitionLedger()]
                // The hub: a later record replaces the one there, the first of two equally old ones stays.
                var hub: (at: Int64, choice: TransitionChoice) = (9_000, moved)
                func give(_ record: (at: Int64, choice: TransitionChoice)) { if record.at > hub.at { hub = record } }
                for i in 0...1 {
                    ledgers[i].observe(songs: [:], pairs: [:], now: 8_000)
                    let taken = ledgers[i].receive(id: id, updatedAt: hub.at, deleted: false, choice: moved)
                    #expect(taken?.choice == moved)
                    (choices[i].outAt, choices[i].inAt) = (154_100 + i, 200)
                    let settled = ledgers[i].settle(pair: key, choices[i])
                    #expect(settled)
                }
                let own = TransitionChoice(style: .cut, beats: 4, outShift: -8)
                if changedMeanwhile { give((9_500, own)) }
                for i in [first, 1 - first] {
                    for record in ledgers[i].pending(known: [id: 9_000], songs: [:], pairs: [key: choices[i]]) { give((record.updatedAt, try #require(record.choice))) }
                    if let taken = ledgers[i].receive(id: id, updatedAt: hub.at, deleted: false, choice: hub.choice)?.choice { choices[i] = taken }
                }
                if let taken = ledgers[first].receive(id: id, updatedAt: hub.at, deleted: false, choice: hub.choice)?.choice { choices[first] = taken }
                #expect(choices[0] == choices[1] && choices[0] == hub.choice)
                #expect(changedMeanwhile ? hub.choice == own : hub.choice.outAt == 154_100 + first && hub.at == 9_001)
            }
        }
    }
}
