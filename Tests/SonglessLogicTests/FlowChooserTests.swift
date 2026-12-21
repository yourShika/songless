import Foundation
import Testing
@testable import SonglessLogic

/// What Automatic does with two songs (`FlowChooser`): the cases shared with the Windows port in
/// windows/tests/OpenMusic.Core.Tests/Fixtures/flow-chooser.json (written and checked by FlowChooserTests.cs), so both apps
/// pick the same way, the same bar and the same sounds.
struct FlowChooserTests {
    private struct Case: Decodable {
        struct Expected: Decodable {
            var recipe: FlowRecipe?
            var style: TransitionStyle
            var beats: Int
            var lead: Int
            var outStart: Double
            var outEnd: Double
            var inStart: Double
            var rate: Double
            var sounds: [[Double]]
        }
        var a: FlowInfo
        var b: FlowInfo
        var sungA: [[Double]]
        var sungB: [[Double]]
        var choice: TransitionChoice
        var effects: Bool
        var earliest: Double?
        var rateA: Double
        /// The ways Automatic played before (`FlowVariety`).
        var recent: [FlowRecipe]?
        var expect: Expected?
    }

    private struct Fixture: Decodable { var cases: [Case] }

    private static let root = URL(fileURLWithPath: #filePath).deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent()

    @Test func theSharedCases() throws {
        let file = Self.root.appendingPathComponent("windows/tests/OpenMusic.Core.Tests/Fixtures/flow-chooser.json")
        let cases = try JSONDecoder().decode(Fixture.self, from: Data(contentsOf: file)).cases
        #expect(cases.count >= 40)
        func lines(_ sung: [[Double]]) -> [SungLine]? { sung.isEmpty ? nil : sung.map { SungLine(start: $0[0], end: $0[1]) } }
        for (i, c) in cases.enumerated() {
            var (a, b) = (c.a, c.b)
            a.sung = lines(c.sungA)
            b.sung = lines(c.sungB)
            let plan = FlowPlanner.plan(a: a, b: b, aEnd: 180, choice: c.choice, effects: c.effects, earliest: c.earliest, rateA: c.rateA, rateB: 1,
                                          recent: c.recent)
            guard let expected = c.expect else {
                #expect(plan == nil, "case \(i)")
                continue
            }
            guard let plan else {
                Issue.record("case \(i): no plan")
                continue
            }
            #expect(plan.recipe == expected.recipe, "case \(i)")
            // What its points were made of, for the log.
            if let recipe = expected.recipe { #expect(plan.why?.hasPrefix(recipe.rawValue + " ") == true, "case \(i)") }
            #expect(plan.style == expected.style, "case \(i)")
            #expect(plan.beats == expected.beats && plan.leadBeats == expected.lead, "case \(i)")
            #expect(abs(plan.outStart - expected.outStart) < 1e-5 && abs(plan.outEnd - expected.outEnd) < 1e-5, "case \(i)")
            #expect(abs(plan.inStart - expected.inStart) < 1e-5 && abs(plan.rate - expected.rate) < 1e-6, "case \(i)")
            for sound in expected.sounds {
                let t = sound[0] * plan.beat
                let (fa, fb) = t < 0 ? (plan.before(t), FlowFX()) : plan.fx(at: t)
                let mine = [fa.gain, fa.dry, fa.highPass, fa.lowPass, fa.echoSend, fa.echoFeedback, fa.echoDelay, fb.gain, fb.highPass, fb.lowPass]
                for (x, y) in zip(mine, sound.dropFirst()) { #expect(abs(Double(x) - y) <= max(0.002, abs(y) * 1e-4), "case \(i) at beat \(sound[0])") }
            }
        }
    }

    /// UX-03: a way heard lately costs points, three times in a row only where nothing else goes.
    @Test func waysHeardLatelyCost() {
        #expect(FlowChooser.variety(.dive, [.dive, .dive]) == -1000)
        #expect(FlowChooser.variety(.dive, nil) == 0)
        #expect(FlowChooser.variety(.dive, [.lift]) == 0)
        #expect(FlowChooser.variety(.dive, [.lift, .dive]) == -6)
        #expect(FlowChooser.variety(.lift, Array(repeating: .lift, count: 6) + [.cut]) < FlowChooser.variety(.lift, [.lift, .cut]))
        let variety = FlowVariety()
        for _ in 0..<25 { variety.played(.dive) }
        #expect(variety.recent.count == FlowVariety.remembered)
        // The players vary only Automatic as it is: one moved, given a length or picked plays as the editor showed it.
        #expect(variety.recent(for: TransitionChoice()) == variety.recent)
        #expect(variety.recent(for: TransitionChoice(outShift: 2)) == nil)
        #expect(variety.recent(for: TransitionChoice(inShift: -1)) == nil)
        #expect(variety.recent(for: TransitionChoice(beats: 16)) == nil)
        #expect(variety.recent(for: TransitionChoice(style: .filter)) == nil)
        variety.clear()
        #expect(variety.recent.isEmpty)
    }

    @Test func keysNearOnTheCircleOfFifthsGoTogether() {
        let c = Data([255, 20, 160, 20, 220, 150, 20, 240, 20, 160, 20, 120])
        let g = Data((0..<12).map { c[($0 - 7 + 12) % 12] })
        #expect(FlowChooser.key(c).map { [$0.root, $0.minor ? 1 : 0] } == [0, 0])
        #expect(FlowChooser.key(g).map { [$0.root, $0.minor ? 1 : 0] } == [7, 0])
        #expect(FlowChooser.key(nil) == nil)
        #expect(FlowChooser.key(Data(count: 12)) == nil)
        #expect(FlowChooser.camelot((0, false), (9, true)) == 0)
        #expect(FlowChooser.camelot((0, false), (7, false)) == 1)
        #expect(FlowChooser.camelot((0, false), (4, true)) == 1)
        #expect(FlowChooser.camelot((0, false), (6, false)) == 6)
        let minor = Data([200, 20, 120, 20, 150, 120, 20, 160, 20, 255, 20, 140])
        #expect(FlowChooser.key(minor).map { [$0.root, $0.minor ? 1 : 0] } == [9, 1])
        #expect(FlowChooser.harmony(c, minor) == 1)
        #expect(FlowChooser.harmony(c, g) == 1)
    }

    @Test func theFilterBeginsBeforeTheNextSong() {
        var plan = FlowPlan(style: .filter, outStart: 100, outEnd: 102, inStart: 0, rate: 1, beat: 0.5, beats: 4, mix: FlowRecipe.lift.mix)
        plan.leadBeats = 8
        #expect(plan.leadStart == 96)
        #expect(plan.before(-4.5) == .neutral)
        #expect(plan.before(-2).gain == 1)
        #expect(plan.before(-0.01).highPass > plan.before(-2).highPass)
        // Without a step where the next song comes in.
        #expect(abs(plan.before(-0.001).highPass - plan.fx(at: 0).a.highPass) < 1)
        #expect(plan.fx(at: 0).b.gain == 0)
    }

    /// A click on every beat (the louder one on the bar) and a chord that changes with it.
    @Test func theAnalyzerFindsTheBeat() throws {
        let rate = 11025.0, bpm = 127.3, first = 0.37
        var x = [Float](repeating: 0, count: Int(rate * 30))
        var seed: UInt32 = 7
        func noise() -> Float {
            seed = seed &* 1_664_525 &+ 1_013_904_223
            return Float(seed >> 8) / Float(1 << 24) * 2 - 1
        }
        let notes: [[Double]] = [[220, 277.2, 329.6], [196, 246.9, 293.7]]
        for i in x.indices {
            let t = Double(i) / rate
            let beat = (t - first) / (60 / bpm)
            if beat >= 0 {
                let since = (beat - beat.rounded(.down)) * 60 / bpm, bar = Int(beat) % 4 == 0
                x[i] += Float(exp(-since * 28) * sin(2 * .pi * 62 * since)) * (bar ? 0.8 : 0.5)
                x[i] += noise() * Float(exp(-since * 90)) * 0.15
                for hz in notes[Int(beat) / 4 % 2] { x[i] += Float(sin(2 * .pi * hz * t)) * 0.04 }
            }
        }
        let grid = try #require(BeatAnalyzer.analyze(x, sampleRate: rate, startTime: 10))
        #expect(abs(grid.bpm - bpm) < 0.15)
        #expect(grid.isTrusted)
        let off = (grid.firstBeat - 10 - first) / grid.period
        #expect(abs(off - off.rounded()) * grid.period < 0.02)
        #expect((Int(off.rounded()) + grid.barPhase) % 4 == 0)
        #expect(grid.bands?.count == grid.energy.count * 3)
        #expect(grid.chroma?.count == 12)
        // A (220 Hz) and its fifth sound most of the time; nobody plays a C.
        let chroma = [UInt8](try #require(grid.chroma))
        #expect(chroma[9] > chroma[0])
        // Noise has no beat.
        #expect(BeatAnalyzer.analyze((0..<Int(rate * 20)).map { _ in noise() * 0.2 }, sampleRate: rate)?.isTrusted != true)
    }

    /// By hand, with real songs: SONGLESS_PCM holds `<name>.s16` files (11 025 Hz, mono) and `expected.json`, what the Windows
    /// analyzer finds in them (a `BeatGrid` by name).
    @Test func theAnalyzerFindsWhatWindowsFinds() throws {
        guard let folder = ProcessInfo.processInfo.environment["SONGLESS_PCM"].map({ URL(fileURLWithPath: $0) }) else { return }
        let expected = try JSONDecoder().decode([String: BeatGrid].self, from: Data(contentsOf: folder.appendingPathComponent("expected.json")))
        for (name, theirs) in expected.sorted(by: { $0.key < $1.key }) {
            let bytes = [UInt8](try Data(contentsOf: folder.appendingPathComponent("\(name).s16")))
            let samples = stride(from: 0, to: bytes.count - 1, by: 2).map { Float(Int16(bitPattern: UInt16(bytes[$0]) | UInt16(bytes[$0 + 1]) << 8)) / 32768 }
            let clock = Date()
            let mine = try #require(BeatAnalyzer.analyze(samples, sampleRate: 11025))
            print("\(name): \(mine.bpm) BPM, \(Int(Date().timeIntervalSince(clock) * 1000)) ms")
            #expect(abs(mine.bpm - theirs.bpm) < 0.001 && abs(mine.firstBeat - theirs.firstBeat) < 0.0005, "\(name)")
            #expect(mine.barPhase == theirs.barPhase && abs(mine.confidence - theirs.confidence) < 0.001, "\(name)")
            #expect(abs((mine.barSure ?? 0) - (theirs.barSure ?? 0)) < 0.01, "\(name)")
            #expect(zip(mine.energy, theirs.energy).allSatisfy { abs($0 - $1) < 0.0005 } && mine.energy.count == theirs.energy.count, "\(name)")
            func near(_ a: Data?, _ b: Data?) -> Bool {
                guard let a, let b, a.count == b.count else { return a == nil && b == nil }
                return zip(a, b).allSatisfy { abs(Int($0) - Int($1)) <= 1 }
            }
            #expect(near(mine.bands, theirs.bands) && near(mine.chroma, theirs.chroma), "\(name)")
        }
    }
}
