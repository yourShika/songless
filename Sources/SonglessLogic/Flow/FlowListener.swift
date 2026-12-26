import Foundation

/// Listens to a transition while it is mixed: both songs' sound as it comes out of their effects, by the place in the song
/// (A's time), loudness weighted as the ear hears it (K weighting). Where the two together fall more than 3 dB under how
/// loud A was before, the next song is turned up a little (6 dB at most), slowly enough not to pump, and back to its own
/// level over two seconds after the transition. The players work on their sound ahead of time, each by itself: by the
/// place, A's sound is there when B's is (or A's latest is taken). Port: windows/src/OpenMusic.Core/Playback/Flow/FlowListener.cs.
///
/// In Flow Experimental the next song is turned up only by what its transition still holds it down; over its own level it
/// goes only where the two fall more than 6 dB under. Once it plays alone it only goes back down: a song that begins quietly
/// is quiet, that is no hole.
///
/// The taps call it once per piece of sound (a few ms), never per sample.
public final class FlowListener: @unchecked Sendable {
    /// Seconds per measured piece.
    public static let bin = 0.05
    /// The most the next song is turned up (×, 6 dB).
    public static let mostLift: Float = 2
    /// How far under A's loudness the two may fall (power, −3 dB).
    private static let allowed = 0.5
    /// Flow Experimental: how far they may fall before the next song goes over its own level (−6 dB).
    private static let deep = 0.25
    // Up 0.5 dB, down 0.25 dB per piece at most; back to its own level 0.15 dB per piece after the end.
    private static let up = Float(pow(10, 0.5 / 20)), down = Float(pow(10, -0.25 / 20)), release = Float(pow(10, -0.15 / 20))

    private let plan: FlowPlan
    private let rateA: Double, balance: Double
    private let from: TimeInterval, begin: TimeInterval, end: TimeInterval
    private var a: [Double], b: [Double]
    private var aCount: [Int], bCount: [Int]
    private var lift: [Float]
    private let lock = NSLock()
    private var reference = Double.nan
    private var lastA = -1, lastLift = -1
    private var weightA: Weighting?, weightB: Weighting?

    /// `rateA`: A's own tempo (`FlowPlan.atB`): the plan is in the songs' own time.
    /// `balance`: how much louder B's player is than A's (× the one volume over the other: Sound Check). The two are heard
    /// here before their players' volumes: a loud song Sound Check turns down is no louder than a quiet one it leaves.
    public init(plan: FlowPlan, rateA: Double = 1, balance: Double = 1) {
        self.plan = plan
        self.rateA = rateA
        self.balance = balance > 0 && balance.isFinite ? balance * balance : 1
        // A's loudness before is taken from the 6 s before anything happens to it.
        begin = plan.leadStart
        from = begin - 6
        end = plan.outEnd + 2
        let bins = Int(((end - from) / Self.bin).rounded(.up)) + 1
        a = [Double](repeating: 0, count: bins)
        b = a
        aCount = [Int](repeating: 0, count: bins)
        bCount = aCount
        lift = [Float](repeating: 0, count: bins)
    }

    /// Where B's `seconds` are in A's time.
    public func ofB(_ seconds: TimeInterval) -> TimeInterval { plan.outStart + (seconds - plan.inStart) / plan.rate * rateA }

    private func binOf(_ aTime: TimeInterval) -> Int { Int(((aTime - from) / Self.bin).rounded(.down)) }

    /// The last song's sound at `seconds` of it, after its effects: one channel (or the channels' mean).
    public func heardA(_ seconds: TimeInterval, mono: UnsafeBufferPointer<Float>, sampleRate: Double) {
        heard(seconds, mono, sampleRate, isA: true)
    }

    /// The next song's sound at `seconds` of it, after its effects, before it is turned up.
    public func heardB(_ seconds: TimeInterval, mono: UnsafeBufferPointer<Float>, sampleRate: Double) {
        heard(ofB(seconds), mono, sampleRate, isA: false)
    }

    /// The same from interleaved samples.
    public func heardA(_ seconds: TimeInterval, samples: [Float], channels: Int, sampleRate: Double) {
        Self.mono(samples, channels) { heardA(seconds, mono: $0, sampleRate: sampleRate) }
    }

    public func heardB(_ seconds: TimeInterval, samples: [Float], channels: Int, sampleRate: Double) {
        Self.mono(samples, channels) { heardB(seconds, mono: $0, sampleRate: sampleRate) }
    }

    private static func mono(_ samples: [Float], _ channels: Int, _ body: (UnsafeBufferPointer<Float>) -> Void) {
        let channels = max(1, channels)
        var mono = [Float](repeating: 0, count: samples.count / channels)
        for f in 0..<mono.count {
            var sum: Float = 0
            for c in 0..<channels { sum += samples[f * channels + c] }
            mono[f] = sum / Float(channels)
        }
        mono.withUnsafeBufferPointer(body)
    }

    private func heard(_ aTime: TimeInterval, _ samples: UnsafeBufferPointer<Float>, _ sampleRate: Double, isA: Bool) {
        guard !samples.isEmpty else { return }
        let k = binOf(aTime)
        guard k >= 0, k < a.count else { return }
        lock.lock()
        defer { lock.unlock() }
        var weight = (isA ? weightA : weightB) ?? Weighting(sampleRate: sampleRate)
        var power = 0.0
        for x in samples {
            let y = weight.run(Double(x))
            power += y * y
        }
        if isA {
            weightA = weight
            a[k] += power
            aCount[k] += samples.count
            lastA = max(lastA, k)
        } else {
            weightB = weight
            b[k] += power
            bCount[k] += samples.count
        }
    }

    /// How much the next song is turned up at `seconds` of it (1: not at all).
    public func liftB(_ seconds: TimeInterval) -> Float {
        let aTime = ofB(seconds)
        lock.lock()
        defer { lock.unlock() }
        let k = binOf(aTime)
        if k < 0 || aTime < plan.outStart { return 1 }
        let endBin = min(lift.count - 1, binOf(end))
        if k > endBin {
            // After the transition: back to its own level.
            let last = lastLift >= 0 ? lift[lastLift] : 1
            return max(1, last * pow(Self.release, Float(k - endBin)))
        }
        if k <= lastLift { return lift[k] }
        // Pieces not asked for (a jump): from the last one.
        var value: Float = lastLift >= 0 ? lift[lastLift] : 1
        let alone = plan.score == nil ? Int.max : binOf(plan.outEnd)
        for i in (lastLift + 1)...k {
            var want = wanted(i, Self.allowed)
            if let score = plan.score {
                // As much as the transition holds it down there; more only out of a hole.
                let gain = score.fx((from + Double(i + 1) * Self.bin - plan.outStart) / max(0.01, plan.length)).b.gain
                want = max(min(want, 1 / max(1 / Self.mostLift, min(1, gain))), wanted(i, Self.deep))
                // The last song is gone: from where it is only down, faster where the song is loud enough by itself.
                if i >= alone { want = max(1, min(want, value * Self.release)) }
            }
            value = want > value ? min(want, value * Self.up) : max(want, value * Self.down)
            lift[i] = value
        }
        lastLift = k
        return value
    }

    /// Flow Experimental: B is past its transition at `seconds` of it and still listened to, so that it goes back faster
    /// where it is loud enough by itself.
    public func carries(_ seconds: TimeInterval) -> Bool {
        let at = ofB(seconds)
        return plan.score != nil && at >= plan.outEnd && at < end
    }

    /// What B would have to be turned up by at piece `k` (its last 0.4 s and A's), for the two to be at `allowed` of A's
    /// loudness before.
    private func wanted(_ k: Int, _ allowed: Double) -> Float {
        if reference.isNaN { reference = measuredReference() }
        guard reference > 0 else { return 1 }
        var sumA = 0.0, sumB = 0.0, na = 0, nb = 0
        for i in max(0, k - 7)...k {
            // A's sound not there yet at that place: its latest.
            let ai = aCount[i] > 0 ? i : min(i, lastA)
            if ai >= 0, aCount[ai] > 0 { sumA += a[ai] / Double(aCount[ai]); na += 1 }
            if bCount[i] > 0 { sumB += b[i] / Double(bCount[i]); nb += 1 }
        }
        guard nb > 0 else { return 1 }
        let heardA = na > 0 ? sumA / Double(na) : 0, heardB = sumB / Double(nb) * balance
        let target = reference * allowed
        // Nothing to turn up (B silent there), or loud enough together.
        if heardB < reference * 1e-4 || heardA + heardB >= target { return 1 }
        return Float(min(Double(Self.mostLift), max(1, ((target - heardA) / heardB).squareRoot())))
    }

    /// How loud A was before (power): the middle of its pieces in the 6 s before.
    private func measuredReference() -> Double {
        var values: [Double] = []
        var i = 0
        while i < a.count, from + Double(i) * Self.bin < begin - 0.5 {
            if aCount[i] > 0 { values.append(a[i] / Double(aCount[i])) }
            i += 1
        }
        guard values.count >= 20 else { return 0 }
        values.sort()
        return values[values.count / 2]
    }

    /// K weighting, near enough: a high-pass at 38 Hz and a shelf of +4 dB from 1.5 kHz (as C#'s `Biquad.Pass` and
    /// `Biquad.Make(.highShelf)`).
    private struct Weighting {
        private var high: Stage, shelf: Stage

        init(sampleRate: Double) {
            high = Stage.highPass(38, sampleRate)
            shelf = Stage.highShelf(1500, 4, sampleRate)
        }

        mutating func run(_ x: Double) -> Double { shelf.run(high.run(x)) }

        struct Stage {
            var b0 = 1.0, b1 = 0.0, b2 = 0.0, a1 = 0.0, a2 = 0.0, z1 = 0.0, z2 = 0.0

            static func highPass(_ frequency: Double, _ rate: Double) -> Stage {
                let w0 = 2 * Double.pi * min(frequency, rate * 0.45) / rate
                let cw = cos(w0), alpha = sin(w0) / (2 * 0.7071067811865476), a0 = 1 + alpha
                return Stage(b0: (1 + cw) / 2 / a0, b1: -(1 + cw) / a0, b2: (1 + cw) / 2 / a0, a1: -2 * cw / a0, a2: (1 - alpha) / a0)
            }

            static func highShelf(_ frequency: Double, _ gain: Double, _ rate: Double) -> Stage {
                let a = pow(10, gain / 40)
                let w0 = 2 * Double.pi * min(frequency, rate * 0.45) / rate
                let cw = cos(w0), sw = sin(w0)
                let beta = 2 * a.squareRoot() * (sw / 2 * 2.0.squareRoot())
                let b0 = a * ((a + 1) + (a - 1) * cw + beta), b1 = -2 * a * ((a - 1) + (a + 1) * cw), b2 = a * ((a + 1) + (a - 1) * cw - beta)
                let a0 = (a + 1) - (a - 1) * cw + beta, a1 = 2 * ((a - 1) - (a + 1) * cw), a2 = (a + 1) - (a - 1) * cw - beta
                return Stage(b0: b0 / a0, b1: b1 / a0, b2: b2 / a0, a1: a1 / a0, a2: a2 / a0)
            }

            mutating func run(_ x: Double) -> Double {
                let y = b0 * x + z1
                z1 = b1 * x - a1 * y + z2
                z2 = b2 * x - a2 * y
                return y
            }
        }
    }
}
