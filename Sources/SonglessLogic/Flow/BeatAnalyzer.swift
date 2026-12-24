import Foundation

/// Finds the beat in mono PCM. Onsets in 24 bands, the tempo whose half beats, beats, bars and groups of bars all repeat,
/// then tempo and phase fine-tuned together so a comb of beats lands on the onsets across the whole piece (a 0.05 % tempo
/// error would drift 20 ms over a minute, which a beat-matched mix would let you hear), and the beat of four on which the
/// kick, the harmony and the arrangement change. Worked out on 573 songs whose beats were set by hand (2026-12-14): the
/// tempo is right (or half or double) in 99 of 100 (before in 89); the first beat of the bar in 79, before in 68, and in 90
/// of 100 where `BeatGrid.barSure` is 0.7 or more.
/// Port: windows/src/OpenMusic.Core/Playback/Flow/BeatAnalyzer.cs; keep the numbers the same.
public enum BeatAnalyzer {
    public static let minConfidence = BeatGrid.minConfidence
    /// Raise it when the same song's beat comes out elsewhere, on both apps together. What an older one measured still counts
    /// (`FlowInfo.isCurrent`). 3 (2026-12-24): a beat isn't taken half a beat off any more (`OffBeat`).
    public static let version = 3
    /// Onset curve resolution: 128 samples at 11 025 Hz, 11.6 ms.
    static let hop = 128
    static let minBPM = 70.0
    static let maxBPM = 180.0
    static let window = 512, bands = 24, noteWindow = 4096, noteHop = 512

    /// How much each repeat counts for a tempo: the lag in beats and its weight.
    private static let repeats: [(beats: Double, weight: Double)] = [(0.5, 1.4), (1, 1), (2, 0.2), (3, 0.3), (4, 0.6), (6, 0.1), (16, 0.2)]

    public static func analyze(_ samples: [Float], sampleRate: Double, startTime: TimeInterval = 0) -> BeatGrid? {
        measure(samples, sampleRate: sampleRate, startTime: startTime).grid
    }

    /// The beat, and what analyzer 2 found where that is something else (`FlowInfo.introBefore`).
    public static func measure(_ samples: [Float], sampleRate: Double, startTime: TimeInterval = 0) -> (grid: BeatGrid?, before: BeatGrid?) {
        let fps = sampleRate / Double(hop)
        let frames = samples.count / hop
        guard frames > Int(fps * 8) else { return (nil, nil) }
        let spectrum = Spectrum(samples, frames: frames, rate: sampleRate)
        var onset = [Double](repeating: 0, count: frames)
        var sum = 0.0
        for f in 0..<frames {
            var s = 0.0
            for b in 0..<bands { s += Double(spectrum.flux[f * bands + b]) }
            onset[f] = s
            sum += s
        }
        let mean = sum / Double(frames)
        guard mean > 1e-6 else { return (nil, nil) }

        // 1. The tempo.
        let alike = repeating(spectrum.flux, frames: frames, lags: Int(fps * 14))
        func peak(_ lag: Double) -> Double {
            let at = Int(lag.rounded()), width = max(1, Int(lag * 0.012))
            let from = max(1, at - width), to = min(alike.count - 2, at + width)
            guard from <= to else { return 0 }
            return alike[from...to].max() ?? 0
        }
        var coarse = 0.0, coarseScore = -Double.infinity
        var k = 0
        while true {
            let bpm = minBPM * exp(Double(k) * 0.004)
            if bpm >= maxBPM { break }
            let lag = 60 * fps / bpm
            var score = 0.0
            for (beats, weight) in repeats where lag * beats < Double(alike.count - 3) { score += weight * peak(lag * beats) }
            let octaves = log2(bpm / 120)
            score *= exp(-octaves * octaves / (2 * 0.8 * 0.8))
            if score > coarseScore { (coarseScore, coarse) = (score, lag) }
            k += 1
        }
        guard coarseScore > 0 else { return (nil, nil) }

        // 2. Fine tempo and phase.
        func comb(_ period: Double, _ phase: Double) -> Double {
            onset.withUnsafeBufferPointer { p in
                var s = 0.0, n = 0, x = phase
                while x < Double(frames - 1) {
                    let i = Int(x), f = x - Double(i)
                    s += p[i] * (1 - f) + p[i + 1] * f
                    n += 1
                    x += period
                }
                return n > 0 ? s / Double(n) : 0
            }
        }
        var best = (period: coarse, phase: 0.0, score: -Double.infinity)
        for k in -30...30 {
            let period = coarse * (1 + Double(k) * 0.0005)
            var phase = 0.0
            while phase < period {
                let s = comb(period, phase)
                if s > best.score { best = (period, phase, s) }
                phase += 0.5
            }
        }
        let around = best
        for k in -8...8 {
            for j in -15...15 {
                let period = around.period * (1 + Double(k) * 0.0001), phase = around.phase + Double(j) * 0.1
                if phase < 0 { continue }
                let s = comb(period, phase)
                if s > best.score { best = (period, phase, s) }
            }
        }
        // A loud hat or a bass between the beats can take the place of the kick: then the beat is halfway.
        func kick(_ phase: Double) -> Double {
            var s = 0.0, n = 0, x = phase
            while x < Double(frames) {
                for b in 0..<4 { s += Double(spectrum.flux[Int(x) * bands + b]) }
                x += best.period
                n += 1
            }
            return s / Double(max(1, n))
        }
        let between = best.phase + best.period / 2 * (best.phase < best.period / 2 ? 1 : -1)
        var halfway = (phase: between, score: -Double.infinity)
        for j in -30...30 {
            let phase = between + Double(j) * 0.1
            guard phase >= 0 else { continue }
            let s = comb(best.period, phase)
            if s > halfway.score { halfway = (phase, s) }
        }
        let isKick = kick(between) > 2 * kick(best.phase)
        let isOff = OffBeat.isOff(spectrum.log, frames: frames, phase: best.phase, period: best.period, onsets: best.score / max(halfway.score, mean * 0.1), kick: isKick)
        // How far the beats stand out from what lies between them, and how well a bar repeats: noise and beatless music stay
        // near 0 on both. Of the strongest onsets, also where the beat was found halfway between them: they are as steady.
        func clamp(_ x: Double) -> Double { max(0, min(1, x)) }
        func confidence(_ score: Double) -> Double { clamp((score / mean - 1.5) / 1.5) * clamp((peak(best.period * 4) - 0.04) / 0.12) }

        // 3. Loudness per beat, 4. bars, and the notes.
        let notes = Notes(samples, rate: sampleRate)
        func grid(at beat: Double, _ score: Double) -> BeatGrid? {
            Self.grid(samples, sampleRate: sampleRate, startTime: startTime, spectrum, notes, frames: frames, beat: beat, period: best.period, confidence: confidence(score))
        }
        let found = grid(at: isOff ? halfway.phase : best.phase, best.score)
        guard isOff || isKick else { return (found, nil) }
        // The kick alone decided then, and how clear the beat is was read off where it was found.
        let before = isKick ? grid(at: halfway.phase, halfway.score) : grid(at: best.phase, best.score)
        return (found, before == found ? nil : before)
    }

    /// The grid with a beat at `beat` (in frames): its loudness and its bars.
    private static func grid(_ samples: [Float], sampleRate: Double, startTime: TimeInterval, _ spectrum: Spectrum, _ notes: Notes, frames: Int,
                             beat: Double, period: Double, confidence: Double) -> BeatGrid? {
        let fps = sampleRate / Double(hop)
        let count = Int((Double(frames) - beat) / period)
        guard count >= 8 else { return nil }
        func frame(of index: Int) -> Int { min(frames, Int((beat + Double(index) * period).rounded())) }

        // All of it, and bass, middle and top.
        var energy = [Float](repeating: 0, count: count)
        var levels = [UInt8](repeating: 0, count: count * 3)
        for b in 0..<count {
            let lo = frame(of: b), hi = max(lo + 1, frame(of: b + 1))
            var all = 0.0
            for i in (lo * hop)..<max(lo * hop, min(samples.count, hi * hop)) { all += Double(samples[i]) * Double(samples[i]) }
            energy[b] = Float((all / Double((hi - lo) * hop)).squareRoot())
            for part in 0..<3 {
                var power = 0.0
                for f in lo..<max(lo, min(frames, hi)) { power += Double(spectrum.power[f * 3 + part]) }
                levels[b * 3 + part] = level((power / Double(hi - lo)).squareRoot())
            }
        }

        let (barPhase, barSure) = bars(spectrum, notes, frames: frames, count: count, frame: frame(of:))
        return BeatGrid(bpm: 60 * fps / period, firstBeat: startTime + beat / fps, barPhase: barPhase, confidence: confidence,
                        energy: energy, bands: Data(levels), chroma: notes.chroma(), barSure: barSure)
    }

    /// A loudness (RMS, 0...1) as a byte that keeps the detail of quiet ones.
    static func level(_ rms: Double) -> UInt8 { UInt8((max(0, min(1, rms)).squareRoot() * 255).rounded()) }

    /// Which beat of four starts a bar, and how sure that is (0.25...1): there the kick hits hardest, the harmony changes,
    /// parts come and go, and the bass is full.
    private static func bars(_ spectrum: Spectrum, _ notes: Notes, frames: Int, count: Int, frame: (Int) -> Int) -> (phase: Int, sure: Double) {
        // The sound of each beat by band, and its notes.
        var sound = [[Double]](repeating: [], count: count)
        var chords = sound
        var kick = [Double](repeating: 0, count: count)
        for b in 0..<count {
            let lo = min(frames - 1, frame(b)), hi = max(lo + 1, frame(b + 1))
            var mean = [Double](repeating: 0, count: bands)
            for f in lo..<hi { for k in 0..<bands { mean[k] += Double(spectrum.log[f * bands + k]) } }
            for k in 0..<bands { mean[k] /= Double(hi - lo) }
            sound[b] = mean
            chords[b] = notes.between(lo * hop, hi * hop)
            for f in max(0, lo - 1)..<min(frames, lo + 3) {
                let i = f * bands
                kick[b] = max(kick[b], Double(spectrum.flux[i] + spectrum.flux[i + 1] + spectrum.flux[i + 2] + spectrum.flux[i + 3]))
            }
        }
        func change(_ x: [[Double]], _ width: Int, notes: Bool) -> [Double] {
            var change = [Double](repeating: 0, count: count)
            guard width <= count - width else { return change }
            let size = x[0].count
            for b in width...(count - width) {
                var s = 0.0, uu = 0.0, vv = 0.0, uv = 0.0
                for k in 0..<size {
                    var u = 0.0, v = 0.0
                    for i in 0..<width {
                        u += x[b - 1 - i][k]
                        v += x[b + i][k]
                    }
                    u /= Double(width)
                    v /= Double(width)
                    uu += u * u
                    vv += v * v
                    uv += u * v
                    s += max(0, v - u)
                }
                change[b] = notes ? 1 - uv / (uu.squareRoot() * vv.squareRoot() + 1e-9) : s / Double(size)
            }
            return change
        }
        var score = [0.0, 0.0, 0.0, 0.0]
        // x: something about each beat. It counts for the bar that starts on it, or `after` beats before it.
        func add(_ x: [Double], _ weight: Double, after: Int = 0) {
            let mean = x.reduce(0, +) / Double(count)
            let spread = (x.reduce(0) { $0 + ($1 - mean) * ($1 - mean) } / Double(count)).squareRoot() + 1e-9
            for phase in 0..<4 {
                var s = 0.0, n = 0
                for b in stride(from: phase, to: count, by: 4) {
                    s += x[b]
                    n += 1
                }
                score[(phase - after + 4) % 4] += weight * (s / Double(n) - mean) / spread
            }
        }
        add(kick, 1.57)
        // Not on the beats after the first: a kick there is one that is on every beat, or the third.
        add(kick, -0.39, after: 1)
        add(kick, -0.84, after: 2)
        for width in [1, 2, 4] {
            let chord = change(chords, width, notes: true)
            add(chord, 1.16)
            add(chord, -0.93, after: 1)
        }
        add(change(sound, 2, notes: false), 1.2)
        add(change(sound, 4, notes: false), 2.4)
        add(change(sound, 8, notes: false), 1.2)
        let bass = sound.map { ($0[0] + $0[1] + $0[2] + $0[3]) / 4 }
        let top = sound.map { $0[8...].reduce(0, +) / Double(bands - 8) }
        add(bass, 1.28)
        add(bass, -1.13, after: 1)
        add(top, -1.28)
        var best = 0
        for i in 1..<4 where score[i] > score[best] { best = i }
        let all = score.reduce(0) { $0 + exp($1 - score[best]) }
        return (best, (1 / all * 1000).rounded() / 1000)
    }

    /// How alike the onsets are to themselves `lag` frames later, all bands together, 1 for lag 0.
    private static func repeating(_ flux: [Float], frames: Int, lags: Int) -> [Double] {
        let lags = min(lags, frames / 2)
        var size = 1
        while size < frames + lags { size <<= 1 }
        let fourier = Fourier(size)
        var power = [Double](repeating: 0, count: size)
        // Two bands at once: one as the real, one as the imaginary part.
        for band in stride(from: 0, to: bands, by: 2) {
            var re = [Double](repeating: 0, count: size), im = re
            var meanA = 0.0, meanB = 0.0
            for f in 0..<frames {
                meanA += Double(flux[f * bands + band])
                meanB += Double(flux[f * bands + band + 1])
            }
            meanA /= Double(frames)
            meanB /= Double(frames)
            for f in 0..<frames {
                re[f] = Double(flux[f * bands + band]) - meanA
                im[f] = Double(flux[f * bands + band + 1]) - meanB
            }
            fourier.run(&re, &im)
            for i in 0..<size {
                // |A|² + |B|² of the two real signals.
                let j = (size - i) & (size - 1)
                power[i] += (re[i] * re[i] + im[i] * im[i] + re[j] * re[j] + im[j] * im[j]) / 2
            }
        }
        var im = [Double](repeating: 0, count: size)
        fourier.run(&power, &im)
        let first = power[0] / Double(frames) + 1e-12
        return (0..<lags).map { power[$0] / Double(frames - $0) / first }
    }

    /// The sound every 128 samples: its loudness in 24 bands (log), how much each rose, and the power of bass, middle and top.
    private struct Spectrum {
        var log: [Float], flux: [Float], power: [Float]

        init(_ x: [Float], frames: Int, rate: Double) {
            let bands = BeatAnalyzer.bands, window = BeatAnalyzer.window, hop = BeatAnalyzer.hop
            log = [Float](repeating: 0, count: frames * bands)
            flux = log
            power = [Float](repeating: 0, count: frames * 3)
            let fourier = Fourier(window), shape = Fourier.hann(window)
            let bins = window / 2 + 1
            let weights = Self.melBands(rate: rate, bins: bins)
            let part = (0..<bins).map { i -> Int in
                let hz = Double(i) * rate / Double(window)
                return hz < 150 ? 0 : hz < 2000 ? 1 : 2
            }
            var re = [Double](repeating: 0, count: window), im = re, size = [Double](repeating: 0, count: bins)
            // 2 for both halves of the spectrum, the window's own power (3/8 of its length) taken out.
            let scale = 2.0 / (Double(window) * (Double(window) * 0.375))
            for f in 0..<frames {
                let from = f * hop - window / 2
                for i in 0..<window {
                    let at = from + i
                    re[i] = at >= 0 && at < x.count ? Double(x[at]) * shape[i] : 0
                    im[i] = 0
                }
                fourier.run(&re, &im)
                for i in 0..<bins {
                    let p = re[i] * re[i] + im[i] * im[i]
                    size[i] = p.squareRoot()
                    power[f * 3 + part[i]] += Float(p * scale)
                }
                for b in 0..<bands {
                    var e = 0.0
                    for (bin, weight) in weights[b] { e += size[bin] * weight }
                    log[f * bands + b] = Float(log1p(e * 10))
                }
            }
            guard frames > 2 else { return }
            for f in 1..<(frames - 1) {
                for b in 0..<bands { flux[f * bands + b] = max(0, log[(f + 1) * bands + b] - log[(f - 1) * bands + b]) }
            }
        }

        private static func melBands(rate: Double, bins: Int) -> [[(bin: Int, weight: Double)]] {
            let bands = BeatAnalyzer.bands, window = Double(BeatAnalyzer.window)
            func mel(_ hz: Double) -> Double { 2595 * log10(1 + hz / 700) }
            func hz(_ mel: Double) -> Double { 700 * (pow(10, mel / 2595) - 1) }
            let low = mel(30), high = mel(5200)
            let edges = (0..<(bands + 2)).map { hz(low + (high - low) * Double($0) / Double(bands + 1)) }
            return (0..<bands).map { b in
                let a = edges[b], m = edges[b + 1], c = edges[b + 2]
                var band: [(bin: Int, weight: Double)] = [], sum = 0.0, nearest = 0
                for i in 0..<bins {
                    let at = Double(i) * rate / window
                    if abs(at - m) < abs(Double(nearest) * rate / window - m) { nearest = i }
                    let w = min((at - a) / (m - a), (c - at) / (c - m))
                    if w > 0 {
                        band.append((i, w))
                        sum += w
                    }
                }
                if band.isEmpty { (band, sum) = ([(nearest, 1)], 1) }
                return band.map { ($0.bin, $0.weight / sum) }
            }
        }
    }

    /// Which notes sound, every 512 samples.
    private struct Notes {
        private var chords: [[Double]]
        private var all = [Double](repeating: 0, count: 12)

        init(_ x: [Float], rate: Double) {
            let window = BeatAnalyzer.noteWindow, hop = BeatAnalyzer.noteHop
            let fourier = Fourier(window), shape = Fourier.hann(window)
            let bins = window / 2 + 1
            let step = rate / Double(window)
            let first = Int(110 / step) + 1, last = min(bins - 2, Int(1800 / step))
            let peakFirst = Int(100 / step), peakLast = min(bins - 2, Int(2000 / step))
            /// As MIDI counts them: 60 is the C in the middle.
            func note(_ hz: Double) -> Double { 69 + 12 * log2(hz / 440) }
            let parts = (first...last).map { i -> (low: Int, high: Int, part: Double) in
                let at = note(Double(i) * step), below = Int(at.rounded(.down))
                return (below % 12, (below + 1) % 12, at - Double(below))
            }
            var re = [Double](repeating: 0, count: window), im = re, size = [Double](repeating: 0, count: bins)
            var peaks: [(note: Double, weight: Double)] = []
            chords = []
            for f in 0...(x.count / hop) {
                let from = f * hop - window / 2
                for i in 0..<window {
                    let at = from + i
                    re[i] = at >= 0 && at < x.count ? Double(x[at]) * shape[i] : 0
                    im[i] = 0
                }
                fourier.run(&re, &im)
                var loudest = 0.0
                for i in 0..<bins {
                    size[i] = (re[i] * re[i] + im[i] * im[i]).squareRoot()
                    loudest = max(loudest, size[i])
                }
                var chord = [Double](repeating: 0, count: 12)
                for i in first...last {
                    let (low, high, part) = parts[i - first]
                    let level = log1p(size[i] * 3)
                    chord[low] += level * (1 - part)
                    chord[high] += level * part
                }
                chords.append(chord)
                guard f % 4 == 0, loudest > 1e-6 else { continue }
                for i in peakFirst..<peakLast where size[i] > loudest * 0.03 && size[i] > size[i - 1] && size[i] >= size[i + 1] {
                    let a = log(size[i - 1] + 1e-9), b = log(size[i] + 1e-9), c = log(size[i + 1] + 1e-9)
                    let bend = max(-0.5, min(0.5, 0.5 * (a - c) / (a - 2 * b + c - 1e-12)))
                    peaks.append((note((Double(i) + bend) * step), (size[i] / loudest).squareRoot()))
                }
            }
            // How far the song is tuned from 440 Hz (a song played faster or slower), then each peak to its note.
            var x1 = 0.0, y1 = 0.0
            for (note, weight) in peaks {
                x1 += weight * cos(2 * .pi * note)
                y1 += weight * sin(2 * .pi * note)
            }
            let tuned = atan2(y1, x1) / (2 * .pi)
            for (note, weight) in peaks { all[Int((note - tuned).rounded()) % 12] += weight }
        }

        func chroma() -> Data? {
            let most = all.max() ?? 0
            return most > 0 ? Data(all.map { UInt8(($0 / most * 255).rounded()) }) : nil
        }

        /// The notes between two samples, together as long as 1.
        func between(_ from: Int, _ to: Int) -> [Double] {
            var sum = [Double](repeating: 0, count: 12)
            let lo = min(chords.count - 1, from / BeatAnalyzer.noteHop), hi = min(chords.count, max(lo + 1, to / BeatAnalyzer.noteHop))
            for f in lo..<hi { for i in 0..<12 { sum[i] += chords[f][i] } }
            let length = sum.reduce(0) { $0 + $1 * $1 }.squareRoot() + 1e-9
            return sum.map { $0 / length }
        }
    }

    /// A Fourier transform of a power of two of samples, in place.
    private struct Fourier {
        private let size: Int
        private var cosines: [Double], sines: [Double]
        private var order: [Int]

        init(_ size: Int) {
            self.size = size
            cosines = (0..<(size / 2)).map { cos(-2 * .pi * Double($0) / Double(size)) }
            sines = (0..<(size / 2)).map { sin(-2 * .pi * Double($0) / Double(size)) }
            order = [Int](repeating: 0, count: size)
            var j = 0
            for i in 1..<size {
                var bit = size >> 1
                while j & bit != 0 {
                    j ^= bit
                    bit >>= 1
                }
                j ^= bit
                order[i] = j
            }
        }

        static func hann(_ size: Int) -> [Double] { (0..<size).map { 0.5 - 0.5 * cos(2 * .pi * Double($0) / Double(size)) } }

        func run(_ real: inout [Double], _ imaginary: inout [Double]) {
            real.withUnsafeMutableBufferPointer { re in
                imaginary.withUnsafeMutableBufferPointer { im in
                    cosines.withUnsafeBufferPointer { c in
                        sines.withUnsafeBufferPointer { s in
                            for i in 0..<size where i < order[i] {
                                re.swapAt(i, order[i])
                                im.swapAt(i, order[i])
                            }
                            var half = 1
                            while half < size {
                                let step = size / (half * 2)
                                var start = 0
                                while start < size {
                                    var t = 0
                                    for a in start..<(start + half) {
                                        let b = a + half
                                        let x = re[b] * c[t] - im[b] * s[t], y = re[b] * s[t] + im[b] * c[t]
                                        re[b] = re[a] - x
                                        im[b] = im[a] - y
                                        re[a] += x
                                        im[a] += y
                                        t += step
                                    }
                                    start += half * 2
                                }
                                half <<= 1
                            }
                        }
                    }
                }
            }
        }
    }
}
