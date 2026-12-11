import Foundation

// Flow: transitions that blend one song into the next like a mix — beats matched, bass swapped, filters swept.
// This file is plain Swift (no AVFoundation) so the analysis and the planning can be tested anywhere.

/// Where a piece of music's beats fall: a steady tempo and the time of one beat, plus how loud each beat is.
public struct BeatGrid: Codable, Sendable, Hashable {
    /// Beats per minute.
    public var bpm: Double
    /// Time (s, in the song) of a beat, the first one in the analyzed piece.
    public var firstBeat: TimeInterval
    /// Index of a beat that starts a bar (0...3), counted from `firstBeat`.
    public var barPhase: Int
    /// How clearly the beat stands out, 0...1. Below `BeatAnalyzer.minConfidence` the grid isn't trusted.
    public var confidence: Double
    /// Loudness of each beat from `firstBeat` on (RMS, 0...1), for finding intros and outros.
    public var energy: [Float]

    public var period: TimeInterval { 60 / bpm }

    public func time(ofBeat index: Int) -> TimeInterval { firstBeat + Double(index) * period }

    /// The beat at or after `t`.
    public func beat(atOrAfter t: TimeInterval) -> Int { Int(((t - firstBeat) / period - 0.001).rounded(.up)) }

    /// The beat at or before `t`.
    public func beat(atOrBefore t: TimeInterval) -> Int { Int(((t - firstBeat) / period + 0.001).rounded(.down)) }

    /// The first beat of a bar at or after `index`.
    public func barStart(atOrAfter index: Int) -> Int {
        let r = ((index - barPhase) % 4 + 4) % 4
        return r == 0 ? index : index + 4 - r
    }

    /// The first beat of a bar at or before `index`.
    public func barStart(atOrBefore index: Int) -> Int {
        index - ((index - barPhase) % 4 + 4) % 4
    }

    public var isTrusted: Bool { confidence >= BeatAnalyzer.minConfidence }
}

/// Finds the beat in mono PCM: an onset curve from three bands (the kick counts most), the tempo from its
/// autocorrelation, then tempo and phase fine-tuned together so a comb of beats lands on the onsets across the
/// whole piece (a 0.05 % tempo error would drift 20 ms over a minute, which a beat-matched mix would let you hear).
public enum BeatAnalyzer {
    public static let minConfidence = 0.3
    /// Onset curve resolution: 128 samples at 11 025 Hz, 11.6 ms.
    static let hop = 128
    static let minBPM = 70.0
    static let maxBPM = 180.0

    public static func analyze(_ samples: [Float], sampleRate rate: Double, startTime: TimeInterval = 0) -> BeatGrid? {
        let fps = rate / Double(hop)
        let (onset, kick, energy) = onsetCurve(samples, sampleRate: rate)
        guard onset.count > Int(fps * 8) else { return nil }

        // 1. Coarse tempo: autocorrelation of the onset curve, a mild preference for 90...150 BPM.
        let minLag = Int(fps * 60 / maxBPM), maxLag = Int(fps * 60 / minBPM) + 1
        let mean = onset.reduce(0, +) / Float(onset.count)
        let centered = onset.map { $0 - mean }
        var acf = [Double](repeating: 0, count: maxLag * 4 + 2)
        for lag in minLag..<min(acf.count, centered.count / 2) {
            var s: Float = 0
            centered.withUnsafeBufferPointer { p in
                for i in 0..<(p.count - lag) { s += p[i] * p[i + lag] }
            }
            acf[lag] = Double(s) / Double(centered.count - lag)
        }
        var bestLag = minLag, bestScore = -Double.infinity
        for lag in minLag...min(maxLag, acf.count / 4 - 1) {
            // The lag and its multiples (a bar's worth of beats agree with each other).
            let score = acf[lag] + 0.5 * acf[lag * 2] + 0.25 * acf[lag * 4]
            let bpm = 60 * fps / Double(lag)
            let prior = exp(-pow(log2(bpm / 120), 2) / (2 * 0.6 * 0.6))
            if score * prior > bestScore { bestScore = score * prior; bestLag = lag }
        }
        guard bestScore > 0 else { return nil }

        // 2. Fine tempo and phase: the comb of beats that collects the most onset, ±3 % around the coarse tempo.
        let coarse = Double(bestLag)
        var best: (period: Double, phase: Double, score: Double) = (coarse, 0, -Double.infinity)
        var scores: [Double] = []
        func comb(_ period: Double, _ phase: Double) -> Double {
            var s = 0.0, n = 0
            var x = phase
            onset.withUnsafeBufferPointer { p in
                while x < Double(p.count - 1) {
                    let i = Int(x), f = Float(x - Double(i))
                    s += Double(p[i] * (1 - f) + p[i + 1] * f)
                    n += 1
                    x += period
                }
            }
            return n > 0 ? s / Double(n) : 0
        }
        var period = coarse * 0.97
        while period <= coarse * 1.03 {
            var phase = 0.0
            while phase < period {
                let s = comb(period, phase)
                scores.append(s)
                if s > best.score { best = (period, phase, s) }
                phase += 0.5
            }
            period += coarse * 0.002
        }
        // Finer around the best.
        for dp in stride(from: -coarse * 0.002, through: coarse * 0.002, by: coarse * 0.0001) {
            for dph in stride(from: -0.5, through: 0.5, by: 0.1) {
                let p = best.period + dp, ph = best.phase + dph
                guard ph >= 0 else { continue }
                let s = comb(p, ph)
                if s > best.score { best = (p, ph, s) }
            }
        }
        // A comb at ⅔ of the period (3/2 the tempo) that scores about as well is the real beat: the slower comb
        // only caught every other beat plus off-beats.
        func refine(_ period: Double) -> (period: Double, phase: Double, score: Double) {
            var out = (period: period, phase: 0.0, score: -Double.infinity)
            for dp in stride(from: -period * 0.004, through: period * 0.004, by: period * 0.0002) {
                var phase = 0.0
                while phase < period + dp {
                    let s = comb(period + dp, phase)
                    if s > out.score { out = (period + dp, phase, s) }
                    phase += 0.25
                }
            }
            return out
        }
        let faster = refine(best.period * 2 / 3)
        if 60 * fps / faster.period <= maxBPM * 1.05, faster.score > best.score * 0.92 { best = faster }
        let average = scores.reduce(0, +) / Double(max(1, scores.count))
        let spread = (scores.reduce(0) { $0 + ($1 - average) * ($1 - average) } / Double(max(1, scores.count))).squareRoot()
        // How far the best comb stands above the others: noise and beatless music stay near 0.
        let z = (best.score - average) / max(1e-9, spread)
        // …and how much of the onset the comb collects compared to a random one: a slow swell scores high on the
        // first but barely above 1 on this.
        let ratio = best.score / max(1e-9, average)
        let confidence = max(0, min(1, (z - 2.5) / 5)) * max(0, min(1, (ratio - 2) / 2))

        // 3. Bars: the beat (of four) where the kick hits hardest starts a bar.
        let beats = Int((Double(onset.count) - best.phase) / best.period)
        var kickAt = [Double](repeating: 0, count: 4)
        for b in 0..<beats {
            let i = Int(best.phase + Double(b) * best.period)
            guard i < kick.count else { break }
            kickAt[b % 4] += Double(kick[max(0, i - 1)...min(kick.count - 1, i + 2)].max() ?? 0)
        }
        let barPhase = kickAt.indices.max { kickAt[$0] < kickAt[$1] } ?? 0

        // Loudness per beat.
        var perBeat: [Float] = []
        for b in 0..<beats {
            let lo = Int(best.phase + Double(b) * best.period), hi = min(energy.count, Int(best.phase + Double(b + 1) * best.period))
            guard lo < hi else { break }
            perBeat.append((energy[lo..<hi].reduce(0, +) / Float(hi - lo)).squareRoot())
        }
        let bpm = 60 * fps / best.period
        // Onset frames are centered on their hop; the attack lands at the hop's start.
        let first = startTime + best.phase / fps
        return BeatGrid(bpm: bpm, firstBeat: first, barPhase: barPhase, confidence: confidence, energy: perBeat)
    }

    /// The onset strength per hop (rectified rise of log band energy: low ×2, mid, high), the low band's own onset
    /// (for bars) and the mean square per hop (for loudness).
    static func onsetCurve(_ x: [Float], sampleRate rate: Double) -> (onset: [Float], kick: [Float], energy: [Float]) {
        var low1 = Biquad(.lowPass, frequency: 150, sampleRate: rate), low2 = low1
        var midHP = Biquad(.highPass, frequency: 150, sampleRate: rate), midLP = Biquad(.lowPass, frequency: 2000, sampleRate: rate)
        var high = Biquad(.highPass, frequency: 2000, sampleRate: rate)
        let frames = x.count / hop
        var onset = [Float](repeating: 0, count: frames)
        var kick = [Float](repeating: 0, count: frames)
        var energy = [Float](repeating: 0, count: frames)
        var prev = (0.0, 0.0, 0.0)
        x.withUnsafeBufferPointer { p in
            for f in 0..<frames {
                var e = (0.0, 0.0, 0.0), all = 0.0
                for i in (f * hop)..<((f + 1) * hop) {
                    let s = Double(p[i])
                    let l = low2.run(low1.run(s)), m = midLP.run(midHP.run(s)), h = high.run(s)
                    e.0 += l * l; e.1 += m * m; e.2 += h * h
                    all += s * s
                }
                let le = (log1p(e.0 * 100), log1p(e.1 * 100), log1p(e.2 * 100))
                let rise = (max(0, le.0 - prev.0), max(0, le.1 - prev.1), max(0, le.2 - prev.2))
                prev = le
                onset[f] = Float(2 * rise.0 + rise.1 + rise.2)
                kick[f] = Float(rise.0)
                energy[f] = Float(all / Double(hop))
                if f % 256 == 0 { low1.flush(); low2.flush(); midHP.flush(); midLP.flush(); high.flush() }
            }
        }
        // Local mean removed (a sustained swell isn't a beat).
        let w = 16
        var smoothed = onset
        var run: Float = 0
        for i in 0..<onset.count {
            run += onset[i]
            if i >= w { run -= onset[i - w] }
            smoothed[i] = max(0, onset[i] - run / Float(min(i + 1, w)))
        }
        return (smoothed, kick, energy)
    }
}

/// A biquad filter (RBJ cookbook), one channel.
struct Biquad {
    var b0 = 1.0, b1 = 0.0, b2 = 0.0, a1 = 0.0, a2 = 0.0
    var z1 = 0.0, z2 = 0.0

    enum Kind { case lowPass, highPass, allPass }

    init() {}

    init(_ kind: Kind, frequency: Double, sampleRate: Double, q: Double = 1 / 2.0.squareRoot()) {
        let w0 = 2 * Double.pi * min(frequency, sampleRate * 0.45) / sampleRate
        let cw = cos(w0), alpha = sin(w0) / (2 * q)
        let a0 = 1 + alpha
        switch kind {
        case .lowPass: (b0, b1, b2) = ((1 - cw) / 2, 1 - cw, (1 - cw) / 2)
        case .highPass: (b0, b1, b2) = ((1 + cw) / 2, -(1 + cw), (1 + cw) / 2)
        case .allPass: (b0, b1, b2) = (1 - alpha, -2 * cw, 1 + alpha)
        }
        b0 /= a0; b1 /= a0; b2 /= a0
        a1 = -2 * cw / a0
        a2 = (1 - alpha) / a0
    }

    /// New coefficients, the state kept (a sweep without clicks).
    mutating func retune(_ kind: Kind, frequency: Double, sampleRate: Double) {
        let (z1, z2) = (self.z1, self.z2)
        self = Biquad(kind, frequency: frequency, sampleRate: sampleRate)
        self.z1 = z1
        self.z2 = z2
    }

    @inline(__always)
    mutating func run(_ x: Double) -> Double {
        let y = b0 * x + z1
        z1 = b1 * x - a1 * y + z2
        z2 = b2 * x - a2 * y
        return y
    }

    mutating func flush() {
        if abs(z1) < 1e-20 { z1 = 0 }
        if abs(z2) < 1e-20 { z2 = 0 }
    }
}
