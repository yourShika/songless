import Foundation
import Testing
@testable import SonglessLogic

/// Flow Experimental: its choices (`FlowComposer`), the cases shared with the Windows port in
/// windows/tests/OpenMusic.Core.Tests/Fixtures/flow-composer.json (written and checked by FlowExperimentalTests.cs), and what
/// its scores do moment by moment.
struct FlowExperimentalTests {
    struct Case: Decodable {
        struct Expected: Decodable {
            var blend: FlowBlend
            var style: TransitionStyle
            var beats: Int
            var outStart: Double, outEnd: Double, inStart: Double, rate: Double
            var reasons: [FlowReason]
            var sounds: [[Double]]
        }
        var a: FlowInfo
        var b: FlowInfo
        var sungA: [[Double]], sungB: [[Double]]
        var choice: TransitionChoice
        var taste: FlowTaste
        var effects: Bool
        var earliest: Double?
        var rateA: Double
        var recent: [FlowBlend]?
        var expect: Expected?
    }

    private struct Fixture: Decodable { var cases: [Case] }

    private static let taste = FlowTaste()

    static func cases() throws -> [Case] {
        let root = URL(fileURLWithPath: #filePath).deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent()
        let file = root.appendingPathComponent("windows/tests/OpenMusic.Core.Tests/Fixtures/flow-composer.json")
        func lines(_ sung: [[Double]]) -> [SungLine]? { sung.isEmpty ? nil : sung.map { SungLine(start: $0[0], end: $0[1]) } }
        return try JSONDecoder().decode(Fixture.self, from: Data(contentsOf: file)).cases.map {
            var c = $0
            c.a.sung = lines(c.sungA)
            c.b.sung = lines(c.sungB)
            return c
        }
    }

    static func plan(_ c: Case, _ taste: FlowTaste = FlowExperimentalTests.taste, choice: TransitionChoice = TransitionChoice(), effects: Bool = true,
                     recent: [FlowBlend]? = nil) -> FlowPlan? {
        FlowPlanner.plan(a: c.a, b: c.b, aEnd: 180, choice: choice, effects: effects, taste: taste, recentBlends: recent)
    }

    // MARK: Choosing

    @Test func theSharedCases() throws {
        let cases = try Self.cases()
        #expect(cases.count >= 40)
        for (i, c) in cases.enumerated() {
            let plan = FlowPlanner.plan(a: c.a, b: c.b, aEnd: 180, choice: c.choice, effects: c.effects, earliest: c.earliest, rateA: c.rateA, rateB: 1,
                                        taste: c.taste, recentBlends: c.recent)
            guard let expected = c.expect else {
                #expect(plan == nil, "case \(i)")
                continue
            }
            guard let plan, let score = plan.score else {
                Issue.record("case \(i): no plan")
                continue
            }
            #expect(score.blend == expected.blend, "case \(i): \(plan.why ?? "")")
            #expect(plan.why?.hasPrefix(expected.blend.rawValue + " ") == true, "case \(i)")
            #expect(plan.style == expected.style && plan.beats == expected.beats, "case \(i)")
            // As the file has them: six digits, the tempo nine.
            #expect(abs(plan.outStart - expected.outStart) < 6e-7 && abs(plan.outEnd - expected.outEnd) < 6e-7, "case \(i)")
            #expect(abs(plan.inStart - expected.inStart) < 6e-7 && abs(plan.rate - expected.rate) < 6e-10, "case \(i)")
            #expect(plan.reasons == expected.reasons, "case \(i)")
            for sound in expected.sounds {
                let (a, b) = plan.fx(at: sound[0] * plan.length)
                let mine = [a.gain, a.tone.bass, a.tone.lowMid, a.tone.mid, a.tone.presence, a.tone.air, a.width, a.room, a.body,
                            b.gain, b.tone.bass, b.tone.lowMid, b.tone.mid, b.tone.presence, b.tone.air]
                #expect(mine.count == sound.count - 1)
                for (x, y) in zip(mine, sound.dropFirst()) { #expect(abs(Double(x) - y) <= 0.000501, "case \(i) at \(sound[0]): \(x), not \(y)") }
            }
        }
        #expect(Set(cases.compactMap { $0.expect?.blend }).count == FlowBlend.allCases.count)
    }

    @Test func classicDoesNotNoticeIt() throws {
        for c in try Self.cases() {
            guard let classic = FlowPlanner.plan(a: c.a, b: c.b, aEnd: 180, choice: TransitionChoice()) else { continue }
            #expect(classic.score == nil && classic.reasons.isEmpty)
            // A way kept for Flow Experimental means nothing to it.
            #expect(classic == FlowPlanner.plan(a: c.a, b: c.b, aEnd: 180, choice: TransitionChoice(blend: .harmonic)))
            for t in stride(from: 0, to: classic.length, by: classic.beat / 2) {
                #expect(classic.fx(at: t).a.isFlat && classic.fx(at: t).b.isFlat)
            }
        }
    }

    @Test func aPickedStylePlaysAsItAlwaysDid() throws {
        for c in try Self.cases().prefix(20) {
            for choice in [TransitionChoice(style: .filter, beats: 8), TransitionChoice(mix: TransitionMix(volume: .overlap))] {
                #expect(Self.plan(c, choice: choice) == FlowPlanner.plan(a: c.a, b: c.b, aEnd: 180, choice: choice))
            }
        }
    }

    @Test func everyPlanCanBePlayed() throws {
        var ways: Set<FlowBlend> = []
        for taste in [Self.taste, FlowTaste(character: .creative, intensity: 100), FlowTaste(intensity: 0), FlowTaste(length: .short), FlowTaste(length: .long)] {
            for c in try Self.cases() {
                let plan = try #require(Self.plan(c, taste))
                let blend = try #require(plan.score).blend
                ways.insert(blend)
                #expect(plan.outEnd <= 180.001 && plan.outStart > 60 && plan.length > 0.8 && plan.length < 21, "\(blend) \(plan.outStart)...\(plan.outEnd)")
                #expect(plan.inStart >= 0 && abs(plan.rate - 1) <= FlowPlanner.maxBend)
                if plan.style != .blend { #expect(plan.rate == 1) }
            }
        }
        #expect(ways.count >= 9)
    }

    @Test func calmIsWhatIsCalmWhereTheSongsMeet() throws {
        // How much of it has drums or a bass line.
        func drums(_ grid: BeatGrid, _ other: BeatGrid?, _ from: Double, _ to: Double) -> Double {
            let side = FlowChooser.Side(grid, sung: nil, other: other)
            let first = Int(((from - grid.firstBeat) / grid.period).rounded()), last = Int(((to - grid.firstBeat) / grid.period).rounded())
            return Double((first..<max(first + 1, last)).filter { side.hasDrums($0) }.count) / Double(max(1, last - first))
        }
        var calm = 0
        for c in try Self.cases() {
            guard let tail = c.a.tail, let intro = c.b.intro else { continue }
            for taste in [Self.taste, FlowTaste(length: .long)] {
                for plan in FlowComposer.ranked(a: c.a, b: c.b, aEnd: 180, choice: TransitionChoice(), effects: true, earliest: nil, taste: taste).plans
                    where plan.score?.blend == .ambient || plan.reasons.contains(.calm) {
                    calm += 1
                    // A loud song with a quiet tail: what plays under its loud part isn't calm music.
                    let out = drums(tail, c.a.intro, plan.outStart, plan.outEnd), into = drums(intro, c.b.tail, plan.inStart, plan.inStart + plan.length * plan.rate)
                    #expect(out <= 0.25 && into <= 0.25, "\(plan.why ?? ""): drums in \(out) and \(into) of it")
                }
            }
        }
        #expect(calm > 10, "\(calm)")
    }

    @Test func noWayIsPickedForAHandoverThatIsOff() throws {
        // The bass moves with the rest: no Smooth Bass Transfer; no band has its own time: no Layered Blend either.
        var picked = Set<FlowBlend>()
        for c in try Self.cases() {
            func ways(_ taste: FlowTaste) -> Set<FlowBlend> {
                Set(FlowComposer.ranked(a: c.a, b: c.b, aEnd: 180, choice: TransitionChoice(), effects: true, earliest: nil, taste: taste).plans.compactMap { $0.score?.blend })
            }
            picked.formUnion(ways(Self.taste))
            #expect(!ways(FlowTaste(bassHandover: false)).contains(.bass))
            #expect(ways(FlowTaste(intensity: 0)).isDisjoint(with: [.bass, .layered]))
            // Kept by the listener it plays all the same, and doesn't say what isn't so.
            let kept = try #require(Self.plan(c, FlowTaste(bassHandover: false), choice: TransitionChoice(blend: .bass)))
            if kept.reasons.contains(.kept) { #expect(kept.score?.blend == .bass) }
            #expect(!kept.reasons.contains(.bothBass))
        }
        #expect(picked.contains(.bass) && picked.contains(.layered))
    }

    @Test func aKeptWayIsAsLongWithItsHandoverOff() throws {
        var kept = 0
        for c in try Self.cases() {
            for (way, handover, intensity) in [(FlowBlend.bass, false, Self.taste.intensity), (.bass, true, 0), (.layered, true, 0)] {
                for (length, range) in [(FlowLength.medium, 3.999999...10.000001), (.long, 8.999999...24.000001)] {
                    func fits(_ taste: FlowTaste) throws -> Bool {
                        let plan = try #require(Self.plan(c, taste, choice: TransitionChoice(blend: way)))
                        // (off one beat Flow wouldn't have thought of it: any length)
                        return plan.score?.blend == way && range.contains(plan.length) && (way != .layered || plan.style == .blend)
                    }
                    guard try fits(FlowTaste(length: length)) else { continue }
                    kept += 1
                    #expect(try fits(FlowTaste(length: length, intensity: intensity, bassHandover: handover)), "\(way) \(length)")
                }
            }
        }
        #expect(kept > 30, "\(kept)")
    }

    @Test func theReasonsAreTrue() throws {
        var bass = 0, alike = 0, not = 0
        for taste in [Self.taste, FlowTaste(bassHandover: false), FlowTaste(intensity: 19), FlowTaste(intensity: 20)] {
            for c in try Self.cases() {
                for plan in FlowComposer.ranked(a: c.a, b: c.b, aEnd: 180, choice: TransitionChoice(), effects: true, earliest: nil, taste: taste).plans {
                    let blend = try #require(plan.score?.blend)
                    if plan.reasons.contains(.bothBass) {
                        bass += 1
                        #expect(taste.bassHandover && taste.intensity >= 20)
                        #expect([.bass, .harmonic, .layered, .vocal, .rhythm].contains(blend))
                    }
                    guard blend == .silk || blend == .invisible else { continue }
                    guard plan.reasons.contains(.alike) else {
                        not += 1
                        continue
                    }
                    alike += 1
                    #expect(!plan.reasons.contains(.temposApart) && !plan.reasons.contains(.keysClash))
                }
            }
        }
        #expect(bass > 5 && alike > 5 && not > 5, "\(bass) \(alike) \(not)")
    }

    // MARK: Where the songs have their bass

    /// 120 beats a minute from `first` on, with bass where `bass` says so.
    private static func withBass(_ first: Double, _ beats: Int, loud: Double = 0.3, _ bass: (Int) -> Bool) -> BeatGrid {
        func level(_ rms: Double) -> UInt8 { UInt8((rms.squareRoot() * 255).rounded()) }
        return BeatGrid(bpm: 120, firstBeat: first, barPhase: 0, confidence: 0.95, energy: (0..<beats).map { bass($0) ? 0.4 : 0.27 },
                        bands: Data((0..<beats).flatMap { [level(bass($0) ? loud : 0.004), level(0.25), level(0.1)] }), barSure: 0.9)
    }

    private static func info(tail: BeatGrid? = nil, intro: BeatGrid? = nil, length: Double) -> FlowInfo {
        var info = FlowPlanner.unmeasured
        info.tail = tail
        info.intro = intro
        info.lead = 0
        info.length = length
        return info
    }

    /// In how many beats of the transition a song has bass and less than a quarter of it is heard.
    private static func withoutBass(_ plan: FlowPlan, _ score: FlowScore, _ bassA: (Int) -> Bool, _ bassB: (Int) -> Bool) -> Int {
        let start = Int(((plan.outStart - 120) * 2).rounded()), into = Int((plan.inStart * 2).rounded())
        return (0..<plan.beats).filter { i in
            let p = (Double(i) + 0.5) / Double(plan.beats), a = score.levelA(0, p), b = score.levelB(0, p)
            let heard = (bassA(start + i) ? a * a : 0) + (bassB(into + i) ? b * b : 0)
            return (bassA(start + i) || bassB(into + i)) && heard < 0.25
        }.count
    }

    @Test func theBassIsHandedOverWhereTheSongsHaveIt() throws {
        var ways = Set<FlowBlend>()
        // This song loses its bass so many beats before its end, the next one has none for so many.
        for early in [0, 4, 8, 16, 32] {
            for late in [0, 4, 8, 16, 32] {
                let bassA = { (i: Int) in i < 120 - early }, bassB = { (i: Int) in i >= late }
                let a = Self.info(tail: Self.withBass(120, 120, bassA), length: 180), b = Self.info(intro: Self.withBass(0, 90, bassB), length: 200)
                for plan in FlowComposer.ranked(a: a, b: b, aEnd: 180, choice: TransitionChoice(), effects: true, earliest: nil, taste: Self.taste).plans {
                    let score = try #require(plan.score)
                    // (one that leaves before the next one comes breathes, and a bridge turns the louder one down)
                    if score.blend == .separation || score.blend == .bridge { continue }
                    ways.insert(score.blend)
                    // (a song with a room is gone a little before the end)
                    #expect(Self.withoutBass(plan, score, bassA, bassB) <= (score.room > 0 ? 3 : 1), "\(early) \(late): \(plan.why ?? "") \(score.bass)")
                    // Never both: as quickly as the way does it, or quicker.
                    let own = FlowComposer.make(score.blend, beats: plan.beats, seconds: plan.length, pivot: 0.5, apart: 0, taste: Self.taste, effects: true).bass
                    #expect(score.bass.width <= own.width + 1e-9, "\(score.blend)")
                    // Both have it all the time: the way's own place.
                    if early == 0, late == 0, score.blend != .vocal { #expect(score.bass == own) }
                }
            }
        }
        #expect(ways.count >= 6, "\(ways)")
    }

    @Test func aQuieterBassIsABassToo() throws {
        // Both have theirs all the time, one of them so many dB louder: the way's own place, as with two alike.
        for apart in [-12.0, -6, -3, 0, 3, 6, 12] {
            let a = Self.info(tail: Self.withBass(120, 120, loud: 0.3 * pow(10, min(0, -apart) / 20)) { _ in true }, length: 180)
            let b = Self.info(intro: Self.withBass(0, 90, loud: 0.3 * pow(10, min(0, apart) / 20)) { _ in true }, length: 200)
            for beats in [8, 16, 32] {
                for blend in [FlowBlend.bass, .silk, .floating] {
                    let plan = try #require(FlowPlanner.plan(a: a, b: b, aEnd: 180, choice: TransitionChoice(beats: beats, blend: blend), effects: true, taste: Self.taste))
                    let own = FlowComposer.make(blend, beats: beats, seconds: Double(beats) / 2, pivot: 0.5, apart: 0, taste: Self.taste, effects: true).bass
                    #expect(plan.score?.bass == own, "\(apart) \(beats) \(blend)")
                }
            }
        }
    }

    @Test func aBassThatRestsAgainIsNotCarriedYet() throws {
        // The next song's bass is loud for six beats, then rests for four; this one's goes on, quieter.
        let bassB = { (i: Int) in i < 6 || i >= 10 }
        let a = Self.info(tail: Self.withBass(120, 120, loud: 0.12) { _ in true }, length: 180), b = Self.info(intro: Self.withBass(0, 90, loud: 0.4, bassB), length: 200)
        for blend in [FlowBlend.bass, .silk] {
            let plan = try #require(FlowPlanner.plan(a: a, b: b, aEnd: 180, choice: TransitionChoice(beats: 16, blend: blend), effects: true, taste: Self.taste))
            let score = try #require(plan.score)
            let own = FlowComposer.make(blend, beats: 16, seconds: 8, pivot: 0.5, apart: 0, taste: Self.taste, effects: true).bass
            #expect(score.bass.at >= own.at, "\(blend) \(score.bass)")
            #expect(Self.withoutBass(plan, score, { _ in true }, bassB) <= 1, "\(blend) \(score.bass)")
        }
    }

    @Test func whereSomeonePutTheSongsTheBassStays() throws {
        let a = Self.info(tail: Self.withBass(120, 120) { _ in true }, length: 180), b = Self.info(intro: Self.withBass(0, 90) { $0 >= 12 }, length: 200)
        func bass(_ choice: TransitionChoice, _ taste: FlowTaste = Self.taste) throws -> FlowScore {
            try #require(FlowPlanner.plan(a: a, b: b, aEnd: 180, choice: choice, effects: true, taste: taste)?.score)
        }
        var choice = TransitionChoice(beats: 16, blend: .bass)
        let own = FlowComposer.make(.bass, beats: 16, seconds: 8, pivot: 0.5, apart: 0, taste: Self.taste, effects: true).bass
        #expect(try bass(choice).bass.at > own.at)
        // Nor where the listener wants the bass with the rest.
        let off = try bass(choice, FlowTaste(bassHandover: false))
        #expect(abs(off.mid.at - off.bass.at) < 1e-9)
        choice.outShift = -4
        #expect(try bass(choice).bass == own)
        (choice.outShift, choice.inShift) = (0, 4)
        #expect(try bass(choice).bass == own)
    }

    @Test func itTakesAsLongAsTheSettingSays() throws {
        for c in try Self.cases() {
            func length(_ length: FlowLength) throws -> Double { try #require(Self.plan(c, FlowTaste(length: length))).length }
            #expect(try length(.short) <= 4.0000001)
            #expect((3.9999999...10.0000001).contains(try length(.medium)))
            #expect(try length(.long) >= 8.9999999)
        }
    }

    @Test func aNearlyAsGoodWayTakesItsTurnButNeverAWorseOne() throws {
        for c in try Self.cases() {
            let (plans, points) = FlowComposer.ranked(a: c.a, b: c.b, aEnd: 180, choice: TransitionChoice(), effects: true, earliest: nil, taste: Self.taste)
            let first = try #require(plans.first?.score?.blend)
            let played = try #require(Self.plan(c, recent: [first])?.score?.blend)
            let at = try #require(plans.firstIndex { $0.score?.blend == played })
            #expect(points[at] >= points[0] - 2)
            if points.count > 1, points[1] >= points[0] - 2 { #expect(at != 0) }
        }
    }

    @Test func aKeptWayIsPlayed() throws {
        var kept = 0
        for c in try Self.cases().prefix(20) {
            for blend in FlowBlend.allCases {
                let plan = try #require(Self.plan(c, choice: TransitionChoice(blend: blend)))
                // One that isn't possible with these songs: Flow picks, and doesn't say it was kept.
                if plan.reasons.contains(.kept) {
                    #expect(plan.score?.blend == blend)
                    kept += 1
                } else {
                    #expect(plan.score?.blend == Self.plan(c)?.score?.blend)
                }
            }
        }
        #expect(kept > 150, "\(kept)")
    }

    @Test func aVariantPlaysTheSameOnceItIsKept() throws {
        for c in try Self.cases().prefix(30) {
            func plan(_ choice: TransitionChoice) -> FlowPlan? {
                FlowPlanner.plan(a: c.a, b: c.b, aEnd: 180, choice: choice, rateA: 1.05, rateB: 1,
                                 taste: FlowTaste.used(for: choice, version: choice.version ?? .experimental, taste: Self.taste))
            }
            let variants = FlowPlanner.variants(a: c.a, b: c.b, aEnd: 180, choice: TransitionChoice(), rateA: 1.05, rateB: 1, taste: Self.taste)
            #expect(Set(variants.compactMap { $0.score?.blend }).count == variants.count)
            #expect(plan(TransitionChoice())?.outStart == variants.first?.outStart)
            for variant in variants {
                let kept = variant.kept(TransitionChoice())
                #expect(kept.version == .experimental)
                let again = try #require(plan(kept))
                #expect(again.score == variant.score && again.outStart == variant.outStart && again.outEnd == variant.outEnd
                    && again.inStart == variant.inStart && again.rate == variant.rate)
            }
            let classic = FlowPlanner.plan(a: c.a, b: c.b, aEnd: 180, choice: TransitionChoice())
            if let classic { #expect(classic.kept(TransitionChoice(blend: .silk)) == TransitionChoice(version: .classic)) }
        }
        #expect(FlowPlanner.variants(a: FlowPlanner.unmeasured, b: FlowPlanner.unmeasured, aEnd: 180, choice: TransitionChoice(style: .echo),
                                     rateA: 1, rateB: 1, taste: Self.taste).isEmpty)
    }

    @Test func withoutEffectsOnlyTheVolumeMoves() throws {
        for c in try Self.cases() {
            let plan = try #require(Self.plan(c, effects: false))
            for t in stride(from: 0, through: plan.length, by: 0.1) {
                let (a, b) = plan.fx(at: t)
                #expect(a.isFlat && b.isFlat && a.room == 0 && a.width == 1 && a.body == 1)
            }
        }
    }

    @Test func unmeasuredSongsGetAPlainPlan() throws {
        let plan = try #require(FlowPlanner.plan(a: FlowPlanner.unmeasured, b: FlowPlanner.unmeasured, aEnd: 180, choice: TransitionChoice(), taste: Self.taste))
        #expect(plan.length >= 1 && plan.length <= 7 && plan.rate == 1)
        #expect(plan.reasons.contains(.notMeasured))
    }

    // MARK: Repeat One

    @Test func aRepeatedSongKeepsItsTransition() throws {
        let c = try #require(try Self.cases().first)
        var info = c.a
        info.intro = c.b.intro
        let basis = RepeatPlan.Basis(song: "s", choice: TransitionChoice(), taste: Self.taste, effects: true, rate: 1, start: nil, end: nil)
        var repeats = RepeatPlan()
        var made = 0
        func round(_ of: RepeatPlan.Basis, end: Double = 180, first: Bool = true) -> String? {
            repeats.plan(of, info: info, aEnd: end, isFirstTry: first) {
                made += 1
                var plan = FlowPlanner.plan(a: info, b: info, aEnd: 180, choice: TransitionChoice(), taste: Self.taste)
                plan?.why = "\(made)"
                return plan
            }?.why
        }
        #expect(round(basis) == "1" && round(basis) == "1" && round(basis, end: 179.99) == "1")
        // A missed start is for that round only.
        #expect(round(basis, first: false) == "2" && round(basis) == "1")
        // What it rests on changed.
        var classic = basis
        classic.taste = nil
        #expect(round(classic) == "3" && round(basis) == "4")
        repeats.clear()
        #expect(round(basis) == "5")
        // Gone into itself, by Repeat One or twice in the queue: kept. Another song: planned anew.
        repeats.wentOn(from: "s", to: "s")
        #expect(round(basis) == "5")
        repeats.wentOn(from: "s", to: "t")
        #expect(round(basis) == "6")
        repeats.wentOn(from: nil, to: "s")
        #expect(round(basis) == "7")
        // Measured by a newer analyzer since: planned once more, and kept.
        info.analyzer = BeatAnalyzer.version
        #expect(round(basis) == "8" && round(basis) == "8")
        // Not measured: nothing to keep.
        var empty = RepeatPlan(), tries = 0
        for _ in 0..<2 {
            _ = empty.plan(basis, info: FlowPlanner.unmeasured, aEnd: 180, isFirstTry: true) {
                tries += 1
                return FlowPlanner.plan(a: info, b: info, aEnd: 180, choice: TransitionChoice(), taste: Self.taste)
            }
        }
        #expect(tries == 2)
    }

    @Test func aRepeatIsNotVaried() throws {
        let variety = FlowVariety()
        variety.played(FlowBlend.silk)
        variety.played(FlowRecipe.dive)
        #expect(variety.blends(for: TransitionChoice()) == [.silk] && variety.recent(for: TransitionChoice()) == [.dive])
        #expect(variety.blends(for: TransitionChoice(), repeating: true) == nil && variety.recent(for: TransitionChoice(), repeating: true) == nil)
        #expect(variety.blends(for: TransitionChoice(blend: .bass)) == nil && variety.recent(for: TransitionChoice(version: .classic)) == nil)
        // A plan counts for the Flow that made it.
        let songs = try #require(try Self.cases().first)
        let plan = try #require(Self.plan(songs)), score = try #require(plan.score)
        variety.played(plan, from: "a", into: "b")
        #expect(variety.recentBlends == [.silk, score.blend] && variety.recent == [.dive])
        // A song into itself counts for nothing.
        variety.played(plan, from: "a", into: "a")
        #expect(variety.recentBlends == [.silk, score.blend])
        variety.clear()
        #expect(variety.recentBlends.isEmpty)
    }

    // MARK: What is saved

    @Test func eachVersionKeepsItsSettings() throws {
        let picked = TransitionChoice(style: .filter), taste = FlowTaste(intensity: 7, bassHandover: false)
        #expect(FlowTaste.used(for: picked, version: .classic, taste: taste) == nil)
        // Kept with the other Flow in the editor: these songs play as they were heard there.
        #expect(FlowTaste.used(for: TransitionChoice(version: .experimental), version: .classic, taste: taste) == taste)
        #expect(FlowTaste.used(for: TransitionChoice(version: .classic), version: .experimental, taste: taste) == nil)
        #expect(FlowTaste.used(for: TransitionChoice(), version: .experimental, taste: taste) == taste)
        #expect(FlowTaste.defaultChoice(version: .classic, classic: picked) == picked)
        #expect(FlowTaste.defaultChoice(version: .experimental, classic: picked) == TransitionChoice())
        // A newer version's words, and a number out of range.
        let read = try JSONDecoder().decode(FlowTaste.self, from: Data(#"{"character":"wild","intensity":400,"harmony":false}"#.utf8))
        #expect(read == FlowTaste(intensity: 100, harmony: false))
        #expect(try JSONDecoder().decode(FlowTaste.self, from: JSONEncoder().encode(taste)) == taste)
    }

    @Test func aKeptWayIsSavedAndReadLeniently() throws {
        func read(_ json: String) throws -> TransitionChoice { try JSONDecoder().decode(TransitionChoice.self, from: Data(json.utf8)) }
        func written(_ choice: TransitionChoice) throws -> String {
            let encoder = JSONEncoder()
            encoder.outputFormatting = .sortedKeys
            return String(decoding: try encoder.encode(choice), as: UTF8.self)
        }
        #expect(try written(TransitionChoice()) == #"{"beats":0,"style":"auto"}"#)
        #expect(try written(TransitionChoice(blend: .silk, version: .experimental)) == #"{"beats":0,"blend":"silk","flow":"experimental","style":"auto"}"#)
        #expect(try read(#"{"style":"auto","beats":0,"blend":"silk","flow":"experimental"}"#) == TransitionChoice(blend: .silk, version: .experimental))
        #expect(try read(#"{"style":"auto","beats":0,"blend":"newer","flow":"later"}"#) == TransitionChoice())
        #expect(try read(#"{"style":"auto","beats":0,"blend":3,"flow":null}"#) == TransitionChoice())
        // 16 beats picked with a way isn't the old default.
        #expect(try read(#"{"style":"auto","beats":16,"blend":"silk"}"#).beats == 16)
        #expect(try read(#"{"style":"auto","beats":16}"#).beats == 0)
    }

    // MARK: The score, moment by moment

    private static func scores() -> [FlowScore] {
        FlowBlend.allCases.flatMap { blend in
            [0, 40, 100].flatMap { strength in
                [4, 16].map { FlowComposer.make(blend, beats: $0, seconds: Double($0) * 0.5, pivot: 0.5, apart: 6, taste: FlowTaste(intensity: strength), effects: true) }
            }
        }
    }

    @Test func aScoreBeginsAndEndsWithTheSongsAsTheyAre() {
        func least(_ fx: FlowFX) -> Double { (0..<5).map { Double(fx.tone[$0]) }.min()! * Double(fx.gain * fx.body) }
        for score in Self.scores() {
            #expect(score.fx(0).a == .neutral && score.fx(0).b.gain == 0 && score.fx(1).a.gain == 0 && score.fx(1).b == .neutral)
            // And comes there without a step.
            let (a0, b0) = score.fx(0.0005), (a1, b1) = score.fx(0.9995)
            #expect((a0.gain * a0.body > 0.985 && a0.tone.isFlat) || least(a0) > 0.98, "\(score.blend) A begins at \(a0)")
            #expect(b0.gain < 0.06 && a1.gain < 0.06, "\(score.blend)")
            #expect(b1.gain > 0.985 && least(b1) > 0.98, "\(score.blend) B ends at \(b1)")
        }
    }

    @Test func nothingJumpsAndNoBandIsLouderThanItsSongs() {
        let steps = 400
        for score in Self.scores() {
            for band in 0..<5 {
                var was = (a: score.levelA(band, 0), b: score.levelB(band, 0))
                for i in 1...steps {
                    let p = Double(i) / Double(steps), a = score.levelA(band, p), b = score.levelB(band, p)
                    // Together they are as loud as one; where A leaves later than B comes, a little louder.
                    #expect(a * a + b * b <= (score.gap > 0.1 ? 1.8 : 1.3))
                    // The quickest there is: a bass within a beat.
                    #expect(abs(a - was.a) < 0.12 && abs(b - was.b) < 0.12, "\(score.blend) band \(band) at \(p)")
                    was = (a, b)
                }
            }
        }
    }

    @Test func onlyOneBassAtATime() {
        for blend in [FlowBlend.bass, .harmonic, .rhythm, .layered] {
            let score = FlowComposer.make(blend, beats: 16, seconds: 8, pivot: 0.5, apart: 0, taste: Self.taste, effects: true)
            #expect((0..<100).filter { min(score.levelA(0, Double($0) / 100), score.levelB(0, Double($0) / 100)) > 0.3 }.count <= 20, "\(blend)")
            // On a bar.
            #expect(abs((score.bass.at * 16).remainder(dividingBy: 4)) < 1e-6, "\(blend)")
        }
    }

    /// The editor's strip for the middle, and what it says of the width and the room.
    @Test func theMiddleTheWidthAndTheRoomAreShown() throws {
        var fx = FlowFX()
        #expect(fx.middle == 1)
        fx.tone.mid = 0.25
        fx.tone.bass = 0
        #expect(fx.middle == 0.25)
        // Flow Classic's filters: one that only takes the bass leaves the middle, one closing over the middle takes it.
        fx = FlowFX()
        fx.highPass = 220
        fx.lowPass = 6000
        #expect(fx.middle == 1)
        fx.lowPass = 1000
        #expect(abs(fx.middle - 0.5) < 1e-6)
        fx.lowPass = 300
        #expect(fx.middle == 0)

        func score(_ blend: FlowBlend, _ intensity: Int, effects: Bool = true) -> FlowScore {
            FlowComposer.make(blend, beats: 16, seconds: 8, pivot: 0.5, apart: 0, taste: FlowTaste(intensity: intensity), effects: effects)
        }
        let floating = score(.floating, 60), harmonic = score(.harmonic, 60), silk = score(.silk, 60)
        #expect(floating.narrows && floating.leavesIntoRoom && harmonic.narrows && !harmonic.leavesIntoRoom && !silk.narrows && !silk.leavesIntoRoom)
        // Nothing is said of what isn't done: at 0 %, and where only the volumes can move.
        for plain in [score(.floating, 0), score(.floating, 60, effects: false)] { #expect(!plain.narrows && !plain.leavesIntoRoom) }
        // Only what is said is heard.
        for blend in FlowBlend.allCases {
            let score = score(blend, 60), heard = (1..<100).map { score.fx(Double($0) / 100).a }
            #expect(score.narrows == heard.contains { $0.width < 0.999 } && score.leavesIntoRoom == heard.contains { $0.room > 0.001 }, "\(blend)")
        }
    }

    @Test func whatIsDrawnIsWhatPlays() throws {
        for c in try Self.cases().prefix(20) {
            let plan = try #require(Self.plan(c))
            for part in [0.0, 0.2, 0.5, 0.8, 1] {
                let (a, b) = plan.fx(at: part * plan.length), l = plan.layers(at: part * plan.length)
                #expect(l.volumeA == a.gain * a.body && l.volumeB == b.gain * b.body)
                #expect((l.eqB.highPass > 0) == (b.tone.bass < 0.995) && (l.filterA.lowPass > 0) == (a.tone.air < 0.995))
            }
        }
    }

    /// An ended transition's settings go back to the song as it is without a step.
    @Test func aCutShortTransitionGlidesBack() {
        var fx = FlowFX()
        fx.gain = 0.4
        fx.highPass = 220
        fx.lowPass = 900
        fx.tone = FlowTone(bass: 0.1, lowMid: 0.5, mid: 1, presence: 0.8, air: 0.2)
        fx.width = 0.5
        fx.room = 0.3
        fx.body = 0.6
        #expect(fx.glide(toNeutral: 0) == fx && fx.glide(toNeutral: 1) == .neutral && fx.glide(toNeutral: 3) == .neutral)
        var was = fx
        for i in 1...100 {
            let now = fx.glide(toNeutral: Double(i) / 100)
            for band in 0..<5 { #expect(now.tone[band] >= was.tone[band] - 1e-6 && now.tone[band] - was.tone[band] < 0.02) }
            #expect(now.gain >= was.gain && now.body >= was.body - 1e-6 && now.room <= was.room && now.width >= was.width - 1e-6)
            #expect(abs(now.room - was.room) < 0.01 && abs(now.width - was.width) < 0.01)
            was = now
        }
        // Flow Classic's has nothing of the new parts in it on the way.
        var classic = FlowFX()
        classic.highPass = 220
        #expect(classic.glide(toNeutral: 0.5).isFlat)
    }
}
