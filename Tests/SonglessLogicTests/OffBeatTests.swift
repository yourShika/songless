import Foundation
import Testing
@testable import SonglessLogic

/// The beat isn't taken half a beat off (`OffBeat`): the made-up pieces of Fixtures/off-beat.json, which
/// windows/tests/OpenMusic.Core.Tests/OffBeatTests.cs makes and measures alike.
struct OffBeatTests {
    struct Fixture: Decodable {
        struct Grid: Decodable { var bpm: Double; var firstBeat: Double; var barPhase: Int; var confidence: Double; var barSure: Double }
        struct Case: Decodable, CustomTestStringConvertible {
            var name: String
            var bpm: Double
            var beat: [String]
            var half: [String]?
            var late: [String]?
            var back: [String]?
            var turned: Bool?
            var grid: Grid
            var testDescription: String { name }
        }
        struct Sure: Decodable {
            var frames: Int
            var phase: Double
            var period: Double
            var onsets: Double
            var halfway: Double
            var sure: Double
            var off: Bool
            var offByKick: Bool
        }
        var seconds: Double
        var first: Double
        var cases: [Case]
        var sure: [Sure]
    }

    static let fixtures = Result { try JSONDecoder().decode(Fixture.self, from: fixture("off-beat")) }
    static let rate = 11025.0

    /// The same noise on both apps.
    static let noise: [Double] = {
        var s: Int64 = 1
        return (0..<4096).map { _ in
            s = (s * 1_103_515_245 + 12_345) % 2_147_483_648
            return Double(s) / 1_073_741_824 - 1
        }
    }()

    /// One hit of an instrument, `t` s after it began.
    static func sound(_ name: String, _ i: Int, _ t: Double, beat: Double) -> Double {
        func chord(_ gain: Double) -> Double {
            guard t < beat / 2 else { return 0 }
            var s = 0.0
            for hz in [220.0, 277.2, 329.6] { for h in 1...6 { s += sin(2 * .pi * hz * Double(h) * t) / Double(h) } }
            return s * gain * min(1, t / 0.004) * exp(-t / 0.25)
        }
        switch name {
        // Falls from 155 Hz to 45 and is over soon.
        case "kick": return t < 0.2 ? 0.8 * exp(-t / 0.12) * sin(2 * .pi * (45 * t + 3.3 * (1 - exp(-t / 0.03)))) : 0
        // Bright, and held until just before the next kick.
        case "bass":
            guard t < beat / 2 * 0.95 else { return 0 }
            var s = 0.0
            for h in 2..<60 { s += sin(2 * .pi * 55 * Double(h) * t + Double(h)) / Double(h).squareRoot() }
            return s * 0.06 * min(1, t / 0.002)
        case "hat": return t < 0.05 ? noise[i] * 0.3 * exp(-t / 0.015) : 0
        case "openHat": return t < 0.15 ? noise[i] * 0.6 * exp(-t / 0.06) : 0
        case "clap": return t < 0.12 ? noise[1000 + i] * 0.5 * exp(-t / 0.03) : 0
        case "chord": return chord(0.1)
        case "softChord": return chord(0.05)
        case "shortKick": return t < 0.08 ? 0.8 * exp(-t / 0.03) * sin(2 * .pi * (55 * t + 1.6 * (1 - exp(-t / 0.02)))) : 0
        // Low and even, from one kick to the next.
        case "heldBass":
            guard t < beat * 0.9 else { return 0 }
            return (sin(2 * .pi * 55 * t) + 0.6 * sin(2 * .pi * 110 * t) + 0.5 * sin(2 * .pi * 165 * t)) * 0.3 * min(1, t / 0.004)
        case "stab":
            guard t < 0.12 else { return 0 }
            var s = 0.0
            for hz in [165.0, 196, 247, 330] { for h in 1..<12 { s += sin(2 * .pi * hz * Double(h) * t + Double(h)) / Double(h) } }
            return s * 0.19 * exp(-t / 0.08) * min(1, t / 0.002)
        default:
            Issue.record("no sound \(name)")
            return 0
        }
    }

    static func piece(_ one: Fixture.Case, _ all: Fixture) -> [Float] {
        let beat = 60 / one.bpm
        var x = [Double](repeating: 0, count: Int(all.seconds * rate))
        func put(_ names: [String]?, after: Double, every: Int) {
            guard let names else { return }
            var k = every - 1
            while all.first + (Double(k) + after) * beat < all.seconds {
                let from = Int(((all.first + (Double(k) + after) * beat) * rate + 0.5).rounded(.down))
                for name in names { for i in 0..<min(Int(0.4 * rate), max(0, x.count - from)) { x[from + i] += sound(name, i, Double(i) / rate, beat: beat) } }
                k += every
            }
        }
        put(one.beat, after: 0, every: 1)
        put(one.half, after: 0.5, every: 1)
        put(one.late, after: 2 / 3.0, every: 1)
        put(one.back, after: 0, every: 2)
        return x.map { Float($0) }
    }

    @Test func theBeatIsOnTheKick() throws {
        let all = try Self.fixtures.get()
        for one in all.cases {
            let grid = try #require(BeatAnalyzer.analyze(Self.piece(one, all), sampleRate: Self.rate))
            #expect(abs(grid.bpm - one.bpm) < 0.1 && grid.isTrusted, "\(one.name)")
            let off = (grid.firstBeat - all.first) / grid.period
            #expect(abs(off - off.rounded()) * grid.period < 0.03, "\(one.name)")
            // Tempo and confidence are the piece's, whichever half the beat is on: the strongest onsets are as steady.
            if one.turned == true { #expect(grid.confidence > 0.9, "\(one.name)") }
            // To the last digits as on Windows.
            #expect(abs(grid.bpm - one.grid.bpm) < 0.0005 && abs(grid.firstBeat - one.grid.firstBeat) < 0.0002, "\(one.name): \(grid.bpm), \(grid.firstBeat)")
            #expect(abs(grid.confidence - one.grid.confidence) < 0.0005, "\(one.name)")
            #expect(grid.barPhase == one.grid.barPhase && abs((grid.barSure ?? 0) - one.grid.barSure) < 0.002, "\(one.name): \(grid.barPhase), \(grid.barSure ?? 0)")
        }
    }

    /// A made-up loudness of 24 bands: a hit that fades every `period` frames, one halfway with its own strength, and noise.
    static func loudness(_ one: Fixture.Sure) -> [Float] {
        var log = [Float](repeating: 0, count: one.frames * 24)
        for f in 0..<one.frames {
            let at = (Double(f) - one.phase) / one.period + 8
            let since = (at - at.rounded(.down)) * one.period, other = (at + 0.5 - (at + 0.5).rounded(.down)) * one.period
            for b in 0..<24 {
                let hit = 2 * exp(-since / Double(3 + b % 5)), between = one.halfway * exp(-other / Double(4 + b % 7))
                log[f * 24 + b] = Float(1 + 0.2 * noise[(f * 24 + b) % 4096] + hit + between)
            }
        }
        return log
    }

    @Test func itCountsAsOnWindows() throws {
        for one in try Self.fixtures.get().sure {
            let log = Self.loudness(one)
            let sure = OffBeat.sure(log, frames: one.frames, phase: one.phase, period: one.period, onsets: one.onsets)
            #expect(abs(sure - one.sure) < 0.00005, "\(sure) instead of \(one.sure)")
            #expect(OffBeat.isOff(log, frames: one.frames, phase: one.phase, period: one.period, onsets: one.onsets, kick: false) == one.off)
            #expect(OffBeat.isOff(log, frames: one.frames, phase: one.phase, period: one.period, onsets: one.onsets, kick: true) == one.offByKick)
        }
    }

    /// One an older analyzer measured still counts, and is worth measuring again; one without a clear beat isn't.
    @Test func anOlderAnalyzersBeatStillCounts() throws {
        func grid(_ confidence: Double) -> BeatGrid { BeatGrid(bpm: 120, firstBeat: 0.5, barPhase: 0, confidence: confidence, energy: [1], bands: Data(count: 3)) }
        var info = FlowInfo(intro: grid(0.9), tail: nil, lead: 0, length: 200)
        #expect(info.isDetailed && !info.isCurrent && info.grade == 1)
        info.analyzer = BeatAnalyzer.version
        #expect(info.isCurrent && info.grade == 2)
        #expect(try JSONDecoder().decode(FlowInfo.self, from: JSONEncoder().encode(info)).isCurrent)
        #expect(FlowInfo(intro: grid(0.1), tail: nil, lead: 0, length: 200).isCurrent)
        info.intro?.bands = nil
        #expect(!info.isCurrent && info.grade == 0)
    }
}
