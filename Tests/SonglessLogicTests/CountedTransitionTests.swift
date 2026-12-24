import Foundation
import Testing
@testable import SonglessLogic

/// Transitions moved by beats, on songs whose beat is found elsewhere now than when they were made (`FlowInfo.tailBefore`):
/// they stay where they were, but for the half beat it takes for the two songs' beats to meet. The shared cases are in
/// Fixtures/transition-counted.json, which Windows runs too (and writes: CountedTransitionTests.cs, which has the rules one by one).
struct CountedTransitionTests {
    private struct Shared: Decodable {
        struct Expected: Decodable {
            var style: TransitionStyle, recipe: FlowRecipe?, blend: FlowBlend?, beats: Int
            var outStart: Double, outEnd: Double, inStart: Double, rate: Double
        }
        struct Plan: Decodable {
            var name: String, a: String, b: String, rateA: Double
            var choice: TransitionChoice, taste: FlowTaste?, expect: Expected, settled: TransitionChoice?
        }
        var songs: [String: FlowInfo], plan: [Plan]
    }

    private static let edges = FlowEdges(startA: 0, endA: 179.07, startB: 0, endB: 200, repeats: false, movedFrom: 180)

    private static func plan(_ a: FlowInfo, _ b: FlowInfo, _ c: Shared.Plan, _ choice: TransitionChoice) -> FlowPlan? {
        var (a, b) = (a, b)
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
        #expect(abs(plan.outStart - e.outStart) <= 0.0011 && abs(plan.outEnd - e.outEnd) <= 0.0011 && abs(plan.inStart - e.inStart) <= 0.0011, "\(name): \(plan.outStart), \(plan.inStart)")
        #expect(abs(plan.rate - e.rate) < 1e-6, "\(name)")
    }

    @Test func asOnWindowsAndWrittenDownThere() throws {
        let root = try JSONDecoder().decode(Shared.self, from: fixture("transition-counted"))
        #expect(root.plan.count >= 60)
        for c in root.plan {
            let a = try #require(root.songs[c.a]), b = try #require(root.songs[c.b])
            let made = Self.plan(a, b, c, c.choice)
            Self.same(c.expect, made, c.name)
            guard let made else { continue }
            let placed = c.choice.withPlaces(of: made, a: a, b: b, measuredA: a, measuredB: b, edges: Self.edges, rateA: c.rateA, rateB: 1, taste: c.taste)
            #expect(placed == c.settled, "\(c.name)")
            // There it lies on every device, whichever beat that goes by.
            guard let placed else { continue }
            Self.same(c.expect, Self.plan(a, b, c, placed), c.name + ", settled")
            Self.same(c.expect, Self.plan(a.asBefore, b.asBefore, c, placed), c.name + ", settled, the beat before")
        }
    }

    private static func grid(_ first: Double, bar: Int = 0, _ confidence: Double = 0.9) -> BeatGrid {
        BeatGrid(bpm: 120, firstBeat: first, barPhase: bar, confidence: confidence, energy: [Float](repeating: 0.3, count: 60), bands: Data(count: 180))
    }

    /// How far the two songs' beats are apart where the next one comes in, in the quicker one's beats.
    private static func apart(_ plan: FlowPlan, _ a: BeatGrid, _ b: BeatGrid) -> Double {
        let periodB = b.period / plan.rate
        let x = ((a.firstBeat - plan.outStart) - (b.firstBeat - plan.inStart) / plan.rate) / min(a.period, periodB)
        return abs(x - x.rounded())
    }

    @Test func overExactlyWhenTheSongIs() throws {
        // Counted from the length the service said, over with the song: an end a rounding later isn't outside of it.
        var over = 0
        var tail = Self.grid(140.1)
        tail.energy = [Float](repeating: 0.3, count: 79)
        tail.bands = Data(count: 237)
        let before = Self.grid(0.2), now = Self.grid(0.45, bar: 1)
        let a = FlowInfo(intro: nil, tail: tail, lead: 0, length: 179, analyzer: 3)
        let b = FlowInfo(intro: now, tail: nil, lead: 0, length: 200, analyzer: 3, introBefore: before)
        for i in 0..<120 {
            let end = ((178.5 + Double(i) * 0.007) * 1000).rounded() / 1000
            let edges = FlowEdges(startA: 0, endA: end, startB: 0, endB: 200, repeats: false, movedFrom: 180)
            let plan = try #require(FlowPlanner.plan(a: a, b: b, aEnd: end, choice: TransitionChoice(style: .blend, beats: 16, outShift: 3, inShift: 7), rateA: 1, rateB: 1, edges: edges))
            if plan.outEnd == end { over += 1 }
            #expect(plan.outEnd <= end && Self.apart(plan, tail, now) < 1e-6, "\(end): \(plan.outStart), \(plan.inStart)")
        }
        #expect(over > 50)
    }

    @Test func theQuickerSongsBeatsCountForBoth() throws {
        // A tenth of a slow beat is a fifth of the other song's: heard, so it goes.
        let tail = Self.grid(140.1)
        var before = Self.grid(0.3)
        before.bpm = 60
        for by in [-0.1, 0.1] {
            var now = before
            now.firstBeat += by
            let a = FlowInfo(intro: nil, tail: tail, lead: 0, length: 180, analyzer: 3)
            let b = FlowInfo(intro: now, tail: nil, lead: 0, length: 200, analyzer: 3, introBefore: before)
            let plan = try #require(FlowPlanner.plan(a: a, b: b, aEnd: 180, choice: TransitionChoice(style: .blend, beats: 16, outShift: -16, inShift: 4), rateA: 1, rateB: 1))
            #expect(plan.rate == 1 && Self.apart(plan, tail, now) < 1e-6)
        }
    }

    @Test func aSongMeasuredAgainRemembersTheFirstBeat() throws {
        let old = FlowInfo(intro: Self.grid(0.2), tail: Self.grid(140.1), lead: 0, length: 180)
        func again(_ intro: BeatGrid, _ tail: BeatGrid) -> FlowInfo { FlowInfo(intro: intro, tail: tail, lead: 0, length: 180, analyzer: 3) }
        let once = again(Self.grid(0.2), Self.grid(140.35, bar: 2)).remembering(old)
        #expect(once.introBefore == nil && once.tailBefore == old.tail)
        // Again, for its loudness or as a file: still the first one, a hair of difference or not.
        let twice = again(Self.grid(0.204), Self.grid(140.36, bar: 2)).remembering(once)
        #expect(twice.introBefore == nil && twice.tailBefore == old.tail)
        // Found where it first was.
        #expect(again(Self.grid(0.2), Self.grid(140.1)).remembering(twice).tailBefore == nil)
        // Another piece of the song, another bar, no clear beat any more: remembered.
        for intro in [Self.grid(4.2), Self.grid(0.2, bar: 2), Self.grid(0.2, bar: 0, 0.1)] { #expect(again(intro, Self.grid(140.1)).remembering(old).introBefore == old.intro) }
        // What this version's analyzer says itself stands where nothing better is known: nothing measured before, or only roughly.
        var own = again(Self.grid(0.45, bar: 1), Self.grid(140.1)), rough = old
        own.introBefore = old.intro
        rough.intro?.bands = nil
        rough.intro?.firstBeat = 0.3
        #expect(own.remembering(nil) == own && own.remembering(rough) == own)
        // Measured better on another device: counted from the beat known here all the same.
        #expect(old.or(again(Self.grid(4.2), Self.grid(140.1))).introBefore == old.intro)
        #expect(old.or(nil) == old && once.or(old) == once && rough.or(old) == old)
        // Kept in the file.
        let json = try JSONEncoder().encode(once)
        #expect(try JSONDecoder().decode(FlowInfo.self, from: json) == once && !String(decoding: json, as: UTF8.self).contains("introBefore"))
    }
}
