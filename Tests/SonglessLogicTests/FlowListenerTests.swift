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

    @Test func loudEnoughTogetherNothingChanges() {
        #expect(Self.run(0.2, sinkTo: 0.5).allSatisfy { $0.lift == 1 })
    }
}
