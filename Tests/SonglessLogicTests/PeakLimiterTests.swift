import Foundation
import Testing
@testable import SonglessLogic

@Suite struct PeakLimiterTests {
    /// A sine at `level`, through the limiter in blocks of 512.
    private func play(_ level: Double, gain: Double, seconds: Double = 1) -> [Double] {
        var limiter = PeakLimiter(sampleRate: 48000, gain: gain)
        var out: [Double] = []
        for block in 0..<Int(seconds * 48000) / 512 {
            let active = limiter.begin(gain: gain, frames: 512)
            for i in 0..<512 {
                let x = level * sin(2 * .pi * 440 * Double(block * 512 + i) / 48000)
                out.append(active ? x * limiter.next(peak: abs(x)) : x)
            }
        }
        return out
    }

    @Test func turnsAQuietSongUp() {
        let peak = play(0.2, gain: 1.995).map(abs).max()!
        #expect(abs(peak - 0.2 * 1.995) < 0.001)
    }

    @Test func neverClips() {
        let peak = play(1, gain: 1.995).map(abs).max()!
        #expect(peak <= PeakLimiter.ceiling + 1e-9)
        #expect(peak > 0.9)
    }

    @Test func leavesTheSoundAloneWithoutAGain() {
        var limiter = PeakLimiter(gain: 1)
        // Back from a boost: the block it fades out in still counts, the next one is left alone.
        let touched = [1.0, 2, 1, 1].map { limiter.begin(gain: $0, frames: 512) }
        #expect(touched == [false, true, true, false])
    }

    @Test func aNewGainComesInWithoutAJump() {
        var limiter = PeakLimiter(sampleRate: 48000, gain: 1)
        _ = limiter.begin(gain: 2, frames: 100)
        let gains = (0..<100).map { _ in limiter.next(peak: 0.1) }
        #expect(gains.first! < 1.02)
        #expect(abs(gains.last! - 2) < 1e-9)
        #expect(zip(gains, gains.dropFirst()).allSatisfy { $1 >= $0 && $1 - $0 < 0.011 })
    }
}
