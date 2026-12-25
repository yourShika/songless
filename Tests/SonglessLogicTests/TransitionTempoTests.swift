import Foundation
import Testing
@testable import SonglessLogic

/// The next song's tempo in a transition (`TransitionChoice.tempoMatch`, `tempoRate`) and the editor's row for it (`TempoRow`).
/// The shared cases are in Fixtures/transition-tempo.json, which Windows runs too (and writes: TransitionTempoTests.cs): times
/// within half a millisecond, rates within a millionth, all else equal.
struct TransitionTempoTests {
    private static let whole = FlowEdges(startA: 0, endA: 180, startB: 0, endB: 200, repeats: false)
    private static let match = TransitionChoice(tempoMatch: true)
    private static func rate(_ rate: Double) -> TransitionChoice { TransitionChoice(tempoRate: rate) }
    private static func placed(_ choice: TransitionChoice) -> TransitionChoice {
        var choice = choice
        (choice.outAt, choice.inAt) = (90_100, 60_397)
        return choice
    }

    // MARK: The shared cases

    private struct Read: Decodable, Equatable {
        var style: String, beats: Int, outAt: Int?, inAt: Int?, recipe: String?, tempoMatch: Bool, tempoRate: Double?

        init(_ c: TransitionChoice) {
            (style, beats, outAt, inAt, recipe) = (c.style.rawValue, c.beats, c.outAt, c.inAt, c.recipe?.rawValue)
            (tempoMatch, tempoRate) = (c.tempoMatch, c.tempoRate)
        }
    }

    private struct Shared: Decodable {
        struct Kept: Decodable {
            var name: String, choice: TransitionChoice, fitted: TransitionChoice, withoutPlaces: TransitionChoice, asDefault: TransitionChoice, unpinned: TransitionChoice
        }
        struct Left: Decodable { var choice: TransitionChoice, copy: TransitionChoice, left: Bool }
        struct Side: Decodable { var intro: String?, tail: String?, place: String?, lead: Double, length: Double? }
        struct Expected: Decodable {
            var style: TransitionStyle, recipe: FlowRecipe?, blend: FlowBlend?, beats: Int, lead: Int
            var outStart: Double, outEnd: Double, inStart: Double, rate: Double, free: Bool, reasons: [String]?
        }
        struct Shown: Decodable { var rate: Double, value: Double, percent: Bool, from: Double?, mode: String, canMatch: Bool, canChange: Bool }
        struct Plan: Decodable {
            var name: String, a: Side, b: Side, edges: TransitionPlacesTests.Edges, choice: TransitionChoice, effects: Bool
            var rateA: Double, rateB: Double, taste: FlowTaste?, expect: Expected, row: Shown
        }
        struct Fallback: Decodable {
            var name: String, a: String?, b: String?, choice: TransitionChoice, aEnd: Double, earliest: Double, rateA: Double, rateB: Double
            var planned: Bool, expect: Expected, row: Shown
        }
        struct Pick: Decodable, Equatable { var match: Bool, rate: Double? }
        struct Row: Decodable {
            var a: Double?, b: Double?, match: Bool, rate: Double?, now: Double, cut: Bool
            var `do`: String, typed: Double?, pick: Pick, then: Double
        }
        var kept: [Kept], left: [Left], grids: [String: BeatGrid], plan: [Plan], fallback: [Fallback], row: [Row]

        func made(_ c: Plan, instead: TransitionChoice? = nil) -> (plan: FlowPlan?, row: TempoRow) {
            func info(_ side: Side) -> FlowInfo {
                func grid(_ name: String?) -> BeatGrid? { name.flatMap { grids[$0] } }
                var info = FlowInfo(intro: grid(side.intro), tail: grid(side.tail), lead: side.lead, length: side.length)
                info.place = grid(side.place)
                return info
            }
            let choice = instead ?? c.choice, a = info(c.a), b = info(c.b)
            let plan = FlowPlanner.plan(a: a, b: b, aEnd: c.edges.endA, choice: choice, effects: c.effects, rateA: c.rateA, rateB: c.rateB,
                                        taste: c.taste, edges: c.edges.value)
            return (plan, TempoRow(choice, shown: plan, a: a, b: b, rateA: c.rateA, rateB: c.rateB))
        }
    }

    private static let shared = Result { try JSONDecoder().decode(Shared.self, from: fixture("transition-tempo")) }

    private static func object(_ choice: TransitionChoice) throws -> NSDictionary {
        try #require(try JSONSerialization.jsonObject(with: JSONEncoder().encode(choice)) as? NSDictionary)
    }

    private static func again(_ choice: TransitionChoice) throws -> TransitionChoice {
        try JSONDecoder().decode(TransitionChoice.self, from: JSONEncoder().encode(choice))
    }

    @Test func whatIsReadAndWritten() throws {
        let root = try #require(try JSONSerialization.jsonObject(with: fixture("transition-tempo")) as? [String: Any])
        let cases = try #require(root["json"] as? [[String: Any]])
        #expect(cases.count >= 35)
        for c in cases {
            let text = try #require(c["text"] as? String)
            let choice = try JSONDecoder().decode(TransitionChoice.self, from: Data(text.utf8))
            let read = try JSONDecoder().decode(Read.self, from: JSONSerialization.data(withJSONObject: try #require(c["read"])))
            #expect(read == Read(choice), "\(text)")
            #expect(try Self.object(choice) == (try #require(c["written"] as? NSDictionary)), "\(text)")
            #expect(try Self.again(choice) == choice, "\(text)")
        }
        for bad in [Double.nan, .infinity, -.infinity, 0, -1, 0.69999, 1.43001] {
            #expect(Self.rate(bad).tempoRate == nil)
            var choice = Self.rate(1.2)
            choice.tempoRate = bad
            #expect(choice.tempoRate == nil)
        }
    }

    /// Where it counts, and what an older app leaves of it.
    @Test func whatIsKeptOfIt() throws {
        let root = try Self.shared.get()
        #expect(root.kept.count >= 5 && root.left.count >= 9)
        for c in root.kept {
            #expect(c.choice.fitted(Self.whole) == c.fitted, "\(c.name)")
            #expect(c.choice.withoutPlaces() == c.withoutPlaces, "\(c.name)")
            #expect(c.choice.asDefault() == c.asDefault, "\(c.name)")
            #expect(c.choice.unpinned() == c.unpinned, "\(c.name)")
        }
        for c in root.left { #expect(c.choice.isLeft(by: c.copy) == c.left, "\(c.choice) \(c.copy)") }
    }

    @Test func thePlansAtATempo() throws {
        let root = try Self.shared.get()
        #expect(root.plan.count >= 70)
        for c in root.plan {
            let (made, row) = root.made(c)
            guard let plan = made else {
                Issue.record("\(c.name): no plan")
                continue
            }
            Self.same(plan, row, c.expect, c.row, c.name)
        }
    }

    private static func same(_ plan: FlowPlan, _ row: TempoRow, _ e: Shared.Expected, _ r: Shared.Shown, _ name: String) {
        #expect(plan.style == e.style && plan.recipe == e.recipe && plan.score?.blend == e.blend, "\(name): \(plan.way)")
        #expect(plan.beats == e.beats && plan.leadBeats == e.lead, "\(name): \(plan.beats)")
        #expect(abs(plan.outStart - e.outStart) < 0.0005 && abs(plan.outEnd - e.outEnd) < 0.0005 && abs(plan.inStart - e.inStart) < 0.0005, "\(name)")
        #expect(abs(plan.rate - e.rate) < 1e-6 && plan.runsFree == e.free, "\(name): \(plan.rate)")
        #expect(plan.reasons.map { "\($0)" } == e.reasons ?? [], "\(name)")
        #expect(abs(row.rate - r.rate) < 1e-6 && row.value == r.value && row.isPercent == r.percent && row.from == r.from, "\(name): \(row)")
        #expect(row.mode.rawValue == r.mode && (row.match != nil) == r.canMatch && row.canChange == r.canChange, "\(name): \(row)")
    }

    /// The plain fade that is left where nothing can be planned, or its moment was missed, runs at the tempo picked too.
    @Test func thePlainFadeTakesTheTempo() throws {
        let root = try Self.shared.get()
        #expect(root.fallback.count >= 16)
        for c in root.fallback {
            let grid = { (name: String?) in name.flatMap { root.grids[$0] } }
            let a = FlowInfo(intro: nil, tail: grid(c.a), lead: 0, length: c.aEnd)
            var b = FlowInfo(intro: c.choice.inAt == nil ? grid(c.b) : nil, tail: nil, lead: 0.2, length: 200)
            b.place = c.choice.inAt == nil ? nil : grid(c.b)
            let inStart = c.choice.inAt.map { Double($0) / 1000 } ?? 0.2
            let planned = FlowPlanner.plan(a: a, b: b, aEnd: c.aEnd, choice: c.choice, rateA: c.rateA, rateB: c.rateB, edges: Self.whole)
            #expect((planned != nil) == c.planned, "\(c.name)")
            var fade = try #require(FlowPlanner.fallbackFade(aEnd: c.aEnd, earliest: c.earliest, inStart: inStart, rateA: c.rateA, rateB: c.rateB,
                                                             choice: c.choice, a: a, b: b))
            let row = TempoRow(c.choice, shown: fade, a: a, b: b, rateA: c.rateA, rateB: c.rateB)
            Self.same(fade, row, c.expect, c.row, c.name)
            // The row shows what plays, and all but the tempo is as without one.
            #expect(abs(fade.rate / c.rateB - row.rate) < 1e-9, "\(c.name)")
            let plain = try #require(FlowPlanner.fallbackFade(aEnd: c.aEnd, earliest: c.earliest, inStart: inStart, rateA: c.rateA, rateB: c.rateB))
            if row.mode == .automatic { #expect(fade == plain, "\(c.name)") }
            (fade.rate, fade.runsFree) = (plain.rate, false)
            #expect(fade == plain, "\(c.name)")
        }
        // Too late for one: none, whatever is picked.
        let none = FlowInfo(intro: nil, tail: nil, lead: 0, length: nil)
        #expect(FlowPlanner.fallbackFade(aEnd: 180, earliest: 179.2, inStart: 0, rateA: 1, rateB: 1, choice: Self.rate(1.2), a: none, b: none) == nil)
    }

    /// What was ordered of them, whatever the fixture was written with.
    @Test func thePlansAreWhatWasAskedFor() throws {
        let root = try Self.shared.get()
        var free = 0, matched = 0
        for c in root.plan {
            let (made, row) = root.made(c)
            var untouched = c.choice
            (untouched.tempoMatch, untouched.tempoRate) = (false, nil)
            let plan = try #require(made), automatic = try #require(root.made(c, instead: untouched).plan)
            let bent = plan.rate / c.rateB
            if plan.style == .cut {
                // Flow doesn't pick one by itself for two songs that are to be on one beat.
                #expect(row.mode != .match || c.choice.style == .cut || c.choice.recipe == .cut, "\(c.name)")
                #expect(!plan.runsFree && !row.canChange && abs(bent - 1) <= FlowPlanner.maxBend, "\(c.name)")
                continue
            }
            // The row shows what plays.
            #expect(abs(bent - row.rate) < 0.0006, "\(c.name): \(plan.rate) \(row.rate)")
            if let near = row.match, row.mode == .match || row.mode == .own && abs(1 / near - 1) <= 0.001 {
                #expect(!plan.runsFree && abs(bent - near) < 0.0006, "\(c.name)")
                matched += 1
            } else if row.mode != .automatic {
                // Style, way, length and places as automatic (a place leaves only so much room).
                #expect(plan.style == automatic.style && plan.recipe == automatic.recipe && plan.score?.blend == automatic.score?.blend, "\(c.name)")
                #expect(plan.outStart == automatic.outStart && plan.inStart == automatic.inStart, "\(c.name)")
                #expect(plan.runsFree && !plan.reasons.contains(.sameBeat), "\(c.name)")
                #expect(c.b.place == "bEnd" || plan.beats == automatic.beats, "\(c.name)")
                free += 1
            } else {
                #expect(plan.rate == automatic.rate, "\(c.name)")
            }
            // The next song is still there after it.
            if plan.beats > 1 { #expect(plan.inStart + plan.length / c.rateA * plan.rate <= c.edges.endB! - 0.99, "\(c.name)") }
        }
        #expect(free >= 25 && matched >= 25, "\(free) \(matched)")
    }

    private static func beat(_ bpm: Double?) -> BeatGrid? { bpm.map { BeatGrid(bpm: $0, firstBeat: 0, barPhase: 0, confidence: 0.95, energy: []) } }

    private static func row(_ a: Double?, _ b: Double?, _ choice: TransitionChoice, now: Double = 1, cut: Bool = false) -> TempoRow {
        let shown = FlowPlan(style: cut ? .cut : .fade, outStart: 0, outEnd: 8, inStart: 0, rate: now, beat: 0.5, beats: 16)
        return TempoRow(choice, shown: shown, a: beat(a), b: beat(b), rateA: 1, rateB: 1)
    }

    @Test func theRowOfTheEditor() throws {
        let cases = try Self.shared.get().row
        #expect(cases.count >= 45)
        for c in cases {
            let row = Self.row(c.a, c.b, TransitionChoice(tempoMatch: c.match, tempoRate: c.rate), now: c.now, cut: c.cut)
            let pick: TempoPick? = switch c.do {
            case "up": row.step(up: true)
            case "down": row.step(up: false)
            case "upFine": row.step(up: true, fine: true)
            case "downFine": row.step(up: false, fine: true)
            default: c.typed.flatMap(row.typed)
            }
            guard let pick else {
                Issue.record("\(c): nothing picked")
                continue
            }
            #expect(pick == TempoPick(match: c.pick.match, rate: c.pick.rate), "\(c)")
            let then = Self.row(c.a, c.b, TransitionChoice(tempoMatch: pick.match, tempoRate: pick.rate), now: c.now, cut: c.cut)
            #expect(then.value == c.then, "\(c): \(then.value)")
        }
    }

    // MARK: What the row shows

    @Test func theValueAndWhatIsBesideTheTitle() {
        var row = Self.row(126, 90, Self.match)
        #expect(row.value == 126 && row.from == 90 && row.mode == .match)
        row = Self.row(126, 90, TransitionChoice())
        #expect(row.value == 90 && row.from == nil && row.mode == .automatic)
        // So near its own that both would read the same: nothing beside it.
        #expect(Self.row(126, 90, Self.rate(1.0004)).from == nil)
        #expect(Self.row(126, 90, Self.rate(1)).mode == .own && Self.row(126, 90, Self.rate(1.1)).mode == .set)
        row = Self.row(126, nil, Self.rate(1.03))
        #expect(row.value == 3 && row.isPercent && row.from == nil && row.match == nil)
        // A match that can't be made counts as nothing picked.
        #expect(Self.row(126, nil, Self.match).mode == .automatic)
        #expect(Self.row(126, 90, TransitionChoice()).typed(.nan) == nil)
        row = TempoRow(TransitionChoice(), shown: nil, a: FlowInfo(intro: nil, tail: nil, lead: 0, length: nil), b: FlowInfo(intro: nil, tail: nil, lead: 0, length: nil))
        #expect(row.rate == 1 && row.own == nil && row.match == nil && row.mode == .automatic && row.canChange)
        // -0 would read "-0 %".
        #expect(Self.row(nil, nil, Self.rate(0.9999)).value.sign == .plus)
    }

    /// Held down from one end to the other, and tenth by tenth: it never sticks, and stops at both.
    @Test func heldDownItGetsEverywhere() {
        for a in stride(from: 70, to: 180, by: 7.3) {
            for b in stride(from: 61, to: 190, by: 5.9) {
                for (fine, up) in [(false, true), (false, false), (true, true), (true, false)] {
                    var row = Self.row(a, b, Self.rate(up ? TransitionChoice.tempoRates.lowerBound : TransitionChoice.tempoRates.upperBound))
                    var own = false, match = false, sticks = false
                    for _ in 0..<2000 where up ? row.canRaise : row.canLower {
                        let pick = row.step(up: up, fine: fine)
                        let next = Self.row(a, b, TransitionChoice(tempoMatch: pick.match, tempoRate: pick.rate))
                        if up ? next.rate <= row.rate : next.rate >= row.rate { sticks = true }
                        row = next
                        (own, match) = (own || row.rate == 1, match || row.mode == .match)
                    }
                    let what = "\(a) \(b) \(fine) \(up): \(row)"
                    #expect(!sticks && !(up ? row.canRaise : row.canLower), "\(what)")
                    #expect(match == (row.match != nil) && (own || row.match.map { abs($0 - 1) <= 0.001 + 1e-9 } == true), "\(what)")
                }
            }
        }
    }

    // MARK: In the app

    /// Touched is touched, and a tempo is a pair's.
    @Test func itCountsAsPicked() {
        for choice in [Self.match, Self.rate(1)] {
            #expect(FlowVariety().recent(for: choice) == nil && FlowVariety().blends(for: choice) == nil)
            #expect(FlowTaste.used(for: choice, version: .experimental, taste: FlowTaste()) == nil)
            var gentle = choice
            gentle.version = .experimental
            #expect(FlowTaste.used(for: gentle, version: .classic, taste: FlowTaste()) != nil)
            #expect(choice.withoutPlaces() == TransitionChoice() && choice.asDefault() == TransitionChoice())
        }
    }

    private static func songs() throws -> (a: FlowInfo, b: FlowInfo) {
        let grids = try shared.get().grids
        var a = FlowInfo(intro: nil, tail: grids["tail126"], lead: 0, length: 180), b = FlowInfo(intro: grids["intro90"], tail: nil, lead: 0.2, length: 200)
        (a.place, b.place) = (grids["a126"], grids["b90"])
        return (a, b)
    }

    /// The editor's moves: a tempo stays through all of them but Reset Positions, and goes with the songs to the other Flow.
    @Test func itStaysThroughTheEditorsMoves() throws {
        let (a, b) = try Self.songs()
        func plan(_ draft: TransitionDraft) -> FlowPlan? {
            FlowPlanner.plan(a: a, b: b, aEnd: 180, choice: draft.current.fitted(Self.whole), rateA: 1, rateB: 1,
                             taste: draft.version == .experimental ? FlowTaste() : nil, edges: Self.whole)
        }
        for version in FlowVersion.allCases {
            var draft = TransitionDraft(version: version, classic: TransitionChoice(), gentle: TransitionChoice())
            draft.tempo(.onBeat, shown: plan(draft))
            #expect(draft.current.tempoMatch && draft.current.tempoRate == nil && draft.isMoved)
            draft.tempo(TempoPick(match: false, rate: 1.2), shown: plan(draft))
            #expect(!draft.current.tempoMatch && draft.current.tempoRate == 1.2)
            #expect(plan(draft)?.rate == 1.2)
            // Without a place too.
            draft.turn(to: version == .classic ? .experimental : .classic, shown: plan(draft))
            #expect(draft.current.tempoRate == 1.2 && !draft.current.hasPlace)
            draft.place(try #require(plan(draft)), Self.whole, leaving: true, at: 90_100, sure: true)
            draft.beats(12, shown: plan(draft))
            draft.turn(to: version, shown: plan(draft))
            #expect(draft.current.tempoRate == 1.2 && draft.current.outAt == 90_100 && draft.current.beats == 12)
            #expect(draft.kept(plan(draft), sure: true).tempoRate == 1.2)
            // Taken back here, it is there too.
            draft.tempo(.automatic, shown: plan(draft))
            #expect(!draft.current.hasTempo)
            draft.turn(to: version == .classic ? .experimental : .classic, shown: plan(draft))
            #expect(!draft.current.hasTempo && draft.current.outAt == 90_100)
            draft.tempo(.own, shown: plan(draft))
            draft.reset()
            #expect(!draft.isMoved && draft.current.beats == 12)
        }
    }

    /// What is saved plays elsewhere as the editor showed it, and the other ways it offers run at the tempo too.
    @Test func whatIsKeptPlaysTheSame() throws {
        let (a, b) = try Self.songs()
        for tempo in [Self.match, Self.rate(1.2), Self.rate(1)] {
            for taste in [nil, FlowTaste()] {
                func plan(_ choice: TransitionChoice) throws -> FlowPlan {
                    try #require(FlowPlanner.plan(a: a, b: b, aEnd: 180, choice: choice, rateA: 1, rateB: 1, taste: taste, edges: Self.whole))
                }
                let choice = Self.placed(tempo), shown = try plan(choice), saved = try plan(try Self.again(shown.kept(choice)))
                #expect(saved.way == shown.way && saved.beats == shown.beats && saved.rate == shown.rate && saved.runsFree == shown.runsFree)
                #expect(saved.outStart == shown.outStart && saved.outEnd == shown.outEnd && saved.inStart == shown.inStart)
                guard let taste else { continue }
                let all = FlowPlanner.variants(a: a, b: b, aEnd: 180, choice: choice, rateA: 1, rateB: 1, taste: taste, edges: Self.whole)
                #expect(all.count > 1 && all.allSatisfy { abs($0.rate - shown.rate) < 1e-9 })
            }
        }
    }

    /// Measured anew, a transition moved by beats goes with its beat where the two run together, and stays where they don't
    /// (`onBeats`); its rate is the one that was set.
    @Test func measuredAnewOnlyAMatchGoesAlong() throws {
        let grids = try Self.shared.get().grids, tail = try #require(grids["tail126"])
        var intro = try #require(grids["b122"])
        intro.firstBeat = 0.2
        var before = FlowInfo(intro: nil, tail: tail, lead: 0, length: 180), b = FlowInfo(intro: intro, tail: nil, lead: 0.2, length: 200)
        (before.analyzer, b.analyzer) = (BeatAnalyzer.version, BeatAnalyzer.version)
        b.introBefore = intro
        var after = before
        after.tail?.firstBeat += 0.1
        after.tailBefore = tail
        func plan(_ tempo: TransitionChoice, _ a: FlowInfo, _ style: TransitionStyle, _ beats: Int) throws -> FlowPlan {
            var choice = tempo
            (choice.style, choice.beats, choice.outShift) = (style, beats, -8)
            return try #require(FlowPlanner.plan(a: a, b: b, aEnd: 180, choice: choice, rateA: 1, rateB: 1, edges: Self.whole))
        }
        func moved(_ tempo: TransitionChoice) throws -> Double { try plan(tempo, after, .filter, 16).outStart - plan(tempo, before, .filter, 16).outStart }
        #expect(abs(try moved(Self.match)) > 0.05)
        for rate in [1, 1.2, 126 / 122 + 0.004] {
            let tempo = Self.rate(rate)
            #expect(abs(try moved(tempo)) < 1e-9, "\(rate)")
            #expect(try plan(tempo, after, .filter, 16).rate == tempo.tempoRate)
            // An echo goes from beat to beat whatever the tempos: its place may move, the tempo doesn't.
            #expect(try plan(tempo, after, .echo, 4).rate == tempo.tempoRate)
        }
    }

    // MARK: The hub

    @Test func anOlderAppsCopyDoesntCostTheTempo() {
        let id = "pair:youtubeMusic:a>youtubeMusic:b", key = "youtubeMusic:a>youtubeMusic:b"
        var whole = Self.placed(Self.match), copy = whole
        whole.version = .classic
        (copy.version, copy.tempoMatch) = (.classic, false)
        var ledger = TransitionLedger(), pairs: [String: TransitionChoice] = [:]
        _ = ledger.observe(songs: [:], pairs: pairs, now: 5000)
        func receive(_ choice: TransitionChoice, at: Int64) {
            if let taken = ledger.receive(id: id, updatedAt: at, deleted: false, choice: choice) { pairs[taken.key] = taken.choice }
            _ = ledger.observe(songs: [:], pairs: pairs, now: 5000)
        }
        receive(whole, at: 1000)
        receive(copy, at: 1000)
        #expect(pairs[key] == whole)
        #expect(ledger.pending(known: [id: 1000], songs: [:], pairs: pairs).map(\.updatedAt) == [1001])
        // A change made there is one.
        receive(copy, at: 1002)
        #expect(pairs[key]?.hasTempo == false)
    }
}
