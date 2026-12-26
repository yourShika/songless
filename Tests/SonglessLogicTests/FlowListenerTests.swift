import Foundation
import Testing
@testable import SonglessLogic

/// Listening to a transition while it is mixed (`FlowListener`): the next song is turned up where the two together would
/// leave a hole, slowly, never more than 6 dB, and back to its own level afterwards. As FlowListenerTests.cs.
struct FlowListenerTests {
    private static let rate = 44100.0

    /// Noise from a seed of its own (the same on every run).
    private static func noise(_ frames: Int, _ level: Double, _ seed: Int) -> [Float] {
        var x = UInt64(truncatingIfNeeded: seed) &* 6_364_136_223_846_793_005 &+ 1_442_695_040_888_963_407
        return (0..<frames * 2).map { _ in
            x = x &* 6_364_136_223_846_793_005 &+ 1_442_695_040_888_963_407
            return Float((Double(x >> 11) / Double(1 << 53) * 2 - 1) * level)
        }
    }

    /// A sinks from 100 s to 108 s, B comes in at its start at `levelB`.
    private static func run(_ levelB: Double, sinkTo: Double = 0) -> [(at: Double, lift: Float)] {
        var plan = FlowPlan(style: .filter, outStart: 100, outEnd: 108, inStart: 0, rate: 1, beat: 0.5, beats: 16, mix: FlowRecipe.sink.mix)
        plan.recipe = .sink
        let listener = FlowListener(plan: plan)
        let block = 1024
        // A as its player has it, ahead of B: from 90 s on, at full level, then down by the plan's volume.
        for f in stride(from: 0, to: Int(rate) * 22, by: block) {
            let at = 90 + Double(f) / rate
            let gain = Float(at < 100 ? 1 : at > 108 ? 0 : sinkTo + (1 - sinkTo) * (108 - at) / 8)
            listener.heardA(at, samples: noise(block, 0.2, f).map { $0 * gain }, channels: 2, sampleRate: rate)
        }
        var lifts: [(Double, Float)] = []
        for f in stride(from: 0, to: Int(rate) * 14, by: block) {
            let at = Double(f) / rate
            listener.heardB(at, samples: noise(block, levelB, f + 7), channels: 2, sampleRate: rate)
            lifts.append((at, listener.liftB(at)))
        }
        return lifts
    }

    @Test func aQuietNextSongIsTurnedUpSlowlyAndBackAfterwards() {
        let lifts = Self.run(0.03)
        #expect(lifts.map(\.lift).max()! > 1.5)
        #expect(lifts.allSatisfy { $0.lift >= 1 && $0.lift <= FlowListener.mostLift })
        // No more than 0.5 dB a piece (50 ms): no pumping.
        for i in 1..<lifts.count {
            let step = abs(20 * log10(Double(lifts[i].lift / lifts[i - 1].lift)))
            #expect(step <= 0.5 * (1024 / Self.rate / FlowListener.bin + 1) + 1e-6, "\(lifts[i].at)")
        }
        // Slowly at first, and back to its own level a few seconds after the transition.
        #expect(lifts[0].lift < 1.1)
        #expect(lifts[lifts.count - 1].lift == 1)
    }

    /// A transition of Flow Experimental from 100 s to 108 s, B's player at `balance` of A's volume: how much B is turned up,
    /// and how loud the two are together at the ear (dB over A before), each half second. (Volumes only: a score's bands are
    /// all alike here, as noise has them.)
    private static func heard(_ levelA: Double, _ balance: Double, _ levelB: (Double) -> Double) -> [(at: Double, lift: Float, loud: Double)] {
        let plan = experimental
        let listener = FlowListener(plan: plan, balance: balance)
        let block = 1024
        var all: [(Double, Float, Double)] = []
        var sum = 0.0, before = 0.0, count = 0, next = 0
        for f in stride(from: 0, to: Int(rate) * 26, by: block) {
            let at = 90 + Double(f) / rate
            let gainA = plan.atA(at).gain, gainB = plan.atB(at - 90).gain
            let x = noise(block, levelA, f).map { $0 * gainA }
            var y = noise(block, levelB(at - 90), f + 7).map { $0 * gainB }
            listener.heardA(at, samples: x, channels: 2, sampleRate: rate)
            var lift: Float = 1
            if at >= 100 {
                listener.heardB(at - 90, samples: y, channels: 2, sampleRate: rate)
                lift = listener.liftB(at - 90)
                y = y.map { $0 * lift }
            }
            for i in x.indices { sum += pow(Double(x[i]) + Double(y[i]) * balance, 2) }
            count += x.count
            if Int(at * 2) == next { continue }
            next = Int(at * 2)
            if at < 99 { before = sum / Double(count) }
            all.append((at, lift, 10 * log10(sum / Double(count) / before)))
            (sum, count) = (0, 0)
        }
        return all
    }

    private static var experimental: FlowPlan {
        var plan = FlowPlan(style: .fade, outStart: 100, outEnd: 108, inStart: 10, rate: 1, beat: 0.5, beats: 16, mix: TransitionMix(volume: .even))
        plan.score = FlowComposer.make(.invisible, beats: 16, seconds: 8, pivot: 0.5, apart: 0, taste: FlowTaste(), effects: true)
        return plan
    }

    @Test func aSongSoundCheckTurnsDownIsNotTooQuiet() {
        // The last song is mastered 6 dB louder, and its player turned down by as much: at the ear they are the same.
        for (level, balance) in [(0.2, 1.0), (0.1, 2.0), (0.4, 0.5)] {
            let all = Self.heard(0.2, balance) { _ in level }
            // Neither louder than the songs anywhere, nor falling back after the transition.
            #expect(all.allSatisfy { $0.loud > -2.5 && $0.loud < 0.8 }, "\(level)")
            #expect(all.allSatisfy { $0.at <= 107.8 || $0.lift == 1 }, "\(level)")
        }
        // Not told of the players' volumes, it turns the next song up for nothing.
        #expect(Self.heard(0.2, 1) { _ in 0.1 }.contains { $0.lift > 1 })
    }

    @Test func aQuieterSongIsNotLiftedOverItselfUnlessThereIsAHole() {
        // 5 dB quieter than the last one: it comes in as loud as it is.
        #expect(Self.heard(0.2, 1) { _ in 0.112 }.allSatisfy { $0.at <= 107.8 || $0.lift == 1 })
        // 14 dB quieter, breaking into its loud part right after the transition: lifted, but not into that.
        let all = Self.heard(0.2, 1) { $0 < 18.5 ? 0.04 : 0.2 }
        #expect(all.map(\.lift).max()! > 1.7)
        #expect(all.allSatisfy { $0.at <= 109.7 || abs($0.loud) < 1 })
        #expect(all[all.count - 1].lift == 1)
    }

    @Test func onceItPlaysAloneItOnlyGoesBackDown() {
        // 14 dB quieter and staying so: lifted out of the hole, and gone from there within two seconds.
        let after = Self.heard(0.2, 1) { _ in 0.04 }.filter { $0.at >= 108 }
        #expect(after[0].lift > 1.5)
        for i in 1..<after.count { #expect(after[i].lift <= after[i - 1].lift, "\(after[i].at)") }
        #expect(after.allSatisfy { $0.at <= 110 || $0.lift <= 1.01 })
        // As loud as the last one until the end, quiet from there: not turned up at all.
        #expect(Self.heard(0.2, 1) { $0 < 18 ? 0.2 : 0.04 }.allSatisfy { $0.at <= 108 || $0.lift == 1 })
    }

    @Test func itListensOnForTwoSecondsInFlowExperimentalOnly() {
        var plan = Self.experimental
        let listener = FlowListener(plan: plan)
        #expect(!listener.carries(17.9))
        #expect(listener.carries(18) && listener.carries(19.9))
        #expect(!listener.carries(20.1))
        plan.score = nil
        #expect(!FlowListener(plan: plan).carries(18.5))
    }

    @Test func loudEnoughTogetherNothingChanges() {
        #expect(Self.run(0.2, sinkTo: 0.5).allSatisfy { $0.lift == 1 })
    }
}
