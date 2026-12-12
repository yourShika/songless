import Foundation

/// Turns sound up without letting it clip: Sound Check plays a quiet song up to 6 dB louder, and its loudest moments
/// would go past full scale. Where they would, the gain drops at once to what still fits and comes back over a fifth of
/// a second. One per song, for all its channels together, so the stereo picture stays where it is. Runs on the audio
/// thread: no allocation, no locks.
public struct PeakLimiter: Sendable {
    /// Nothing comes out louder than this.
    public static let ceiling = 0.97
    static let releaseTime = 0.2

    /// The gain asked for, moving in a straight line across a block towards the next one.
    private var gain: Double
    private var target: Double
    private var step = 0.0
    /// What the peaks leave of it, 1 when nothing has to give.
    private var reduction = 1.0
    private let release: Double

    public init(sampleRate: Double = 44100, gain: Double = 1) {
        self.gain = gain
        target = gain
        release = 1 - exp(-1 / (Self.releaseTime * (sampleRate > 0 ? sampleRate : 44100)))
    }

    /// Before a block of `frames`. False when there is nothing to do: the sound stays untouched, bit for bit.
    public mutating func begin(gain new: Double, frames: Int) -> Bool {
        gain = target
        target = new
        step = frames > 0 ? (target - gain) / Double(frames) : 0
        if gain <= 1.0001, target <= 1.0001 {
            reduction = 1
            return false
        }
        return true
    }

    /// What to multiply the next frame with; `peak` is its loudest channel.
    @inline(__always)
    public mutating func next(peak: Double) -> Double {
        gain += step
        let loud = peak * gain
        let room = loud > Self.ceiling ? Self.ceiling / loud : 1
        reduction = min(room, reduction + (1 - reduction) * release)
        return gain * reduction
    }
}
