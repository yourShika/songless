import Foundation

/// Is a grid half a beat off? A bass between the kicks, as in hard dance, or an open hat can have as strong an onset as the
/// kick, so strength alone doesn't tell. Seven comparisons between the grid and the places halfway are added up, each
/// limited so that none decides by itself: how strong the onsets are, how different every other beat sounds (kick and clap
/// take turns on the beat, not between), how far the thump and the top have faded before the next half beat, how hard the
/// low end hits, how much the sound changes there, and how much every other hit of the treble differs. Checked on 841
/// starts and ends of songs whose beats a neural tracker had found (2026-12-24), each judged by weights found without it: 79
/// were half a beat off with the rule before (twice the kick halfway), 28 are with this one, and no right one was moved
/// (before 2). In 201 pieces from the middle of songs 17 were, 9 are; in 381 more, chosen after the weights were
/// set, 33 were, 11 are.
/// Port: windows/src/OpenMusic.Core/Playback/Flow/OffBeat.cs; keep the numbers the same.
enum OffBeat {
    private static let bands = BeatAnalyzer.bands
    /// The first band of the top and of the treble, and how many parts a beat is looked at in.
    private static let top = 14, treble = 18, steps = 16

    /// The most each comparison counts, and its weight.
    private static let most = [0.7, 0.4, 1.2, 0.5, 2.2, 0.3, 1.2]
    private static let weight = [4.5, 4.7, 2, 3.7, 2.9, 6.7, 4.4]
    /// Moving a right grid is worse than leaving a wrong one, so only well below 0. With more than twice the kick halfway it
    /// is moved unless the rest speaks as clearly for the grid: at half the tempo of drum and bass the grid is on the snare,
    /// and little but the kick tells (in the songs checked, a right one had more than 4.5, a wrong one less than 0.2).
    private static let limit = -2.5, limitByKick = 2.5

    /// - Parameters:
    ///   - log: the loudness of each band and frame (ln(1 + 10·size)).
    ///   - phase: the grid's first beat, in frames.
    ///   - onsets: how strong the onsets on the grid are against the strongest ones around halfway.
    ///   - kick: whether the kick halfway is more than twice as strong.
    static func isOff(_ log: [Float], frames: Int, phase: Double, period: Double, onsets: Double, kick: Bool) -> Bool {
        sure(log, frames: frames, phase: phase, period: period, onsets: onsets) < (kick ? limitByKick : limit)
    }

    /// How sure the grid is right: above 0 it is, below it is rather half a beat off. 0: too short to tell (the kick
    /// alone decides, as it did before 3).
    static func sure(_ log: [Float], frames: Int, phase: Double, period: Double, onsets: Double) -> Double {
        var sure = 0.0
        for (i, term) in terms(log, frames: frames, phase: phase, period: period, onsets: onsets).enumerated() {
            sure += weight[i] * max(-most[i], min(most[i], term))
        }
        return sure
    }

    /// What speaks for the grid (above 0) and for half a beat over (below). Empty: too short to tell.
    private static func terms(_ log: [Float], frames: Int, phase: Double, period: Double, onsets: Double) -> [Double] {
        let between = phase + period / 2 * (phase < period / 2 ? 1 : -1)
        let beats = Int((Double(frames - 1) - max(phase, between)) / period)
        guard beats >= 16 else { return [] }

        // The sound of two beats, all of them laid over each other: the band of the thump (around 160 Hz) and the top's.
        let around = 2 * steps, columns = 1 + bands - top
        var laid = [Double](repeating: 0, count: around * columns)
        var count = [Int](repeating: 0, count: around)
        for f in Int(phase.rounded(.up))..<frames {
            let step = Int(((Double(f) - phase) / period * Double(steps) + 0.5).rounded(.down)) % around
            count[step] += 1
            laid[step * columns] += Double(log[f * bands + 1])
            for b in top..<bands { laid[step * columns + 1 + b - top] += Double(log[f * bands + b]) }
        }
        var thump = [Double](repeating: 0, count: around), high = thump
        for step in 0..<around {
            for c in 0..<columns { laid[step * columns + c] /= Double(max(1, count[step])) }
            thump[step] = laid[step * columns]
            for c in 1..<columns { high[step] += laid[step * columns + c] / Double(columns - 1) }
        }
        // How far a sound falls from its hit to the steps from `rest` to the next half beat.
        func fades(_ x: [Double], _ from: Int, rest: Int) -> Double {
            func at(_ i: Int) -> Double { (x[from + i] + x[(from + i + steps) % around]) / 2 }
            var low = 0.0
            for i in rest..<(steps / 2) { low += at(i) }
            return max(max(at(0), at(1)), at(2)) - low / Double(steps / 2 - rest)
        }
        // How different the top of every other beat is.
        func differs(_ from: Int) -> Double {
            var s = 0.0
            for c in 1..<columns {
                var d = 0.0
                for i in from..<(from + 5) { d += laid[i * columns + c] - laid[(i + steps) % around * columns + c] }
                s += abs(d / 5)
            }
            return s / Double(columns - 1)
        }

        // Every beat by itself: how far the power of the low end and of the treble rises there, and the sound until the next.
        var low = [Double](repeating: 0, count: frames), bright = low
        func power(_ i: Int) -> Double {
            let size = expm1(Double(log[i])) / 10
            return size * size
        }
        for f in 0..<frames {
            low[f] = (power(f * bands) + power(f * bands + 1)) / 2
            for b in treble..<bands { bright[f] += power(f * bands + b) / Double(bands - treble) }
        }
        func frame(_ start: Double, _ beat: Int) -> Int { Int((start + Double(beat) * period + 0.5).rounded(.down)) }
        func hits(_ x: [Double], _ start: Double) -> [Double] {
            (0..<beats).map { k in
                let at = frame(start, k), from = max(1, at - 2), to = min(frames - 2, at + 3)
                var most = 0.0
                for f in from..<max(from, to + 1) { most = max(most, x[f + 1] - x[f - 1]) }
                return most
            }
        }
        func mean(_ x: some Collection<Double>) -> Double { x.reduce(0, +) / Double(x.count) }
        // How far every other hit differs, over eight beats at a time.
        func turns(_ hits: [Double]) -> Double {
            var all = 0.0, s = 0.0
            for k in hits.indices {
                s += k % 2 == 0 ? hits[k] : -hits[k]
                if k >= 8 { s -= k % 2 == 0 ? hits[k - 8] : -hits[k - 8] }
                if k >= 7 { all += abs(s) }
            }
            return all / Double(hits.count - 7) / 8
        }
        // How much the whole sound changes there, for the tenth of the beats where it changes most.
        func changes(_ start: Double) -> Double {
            var sound = [Double](repeating: 0, count: beats * bands)
            for k in 0..<beats {
                let from = frame(start, k), to = min(frames, frame(start, k + 1))
                for f in from..<to { for b in 0..<bands { sound[k * bands + b] += Double(log[f * bands + b]) } }
                for b in 0..<bands { sound[k * bands + b] /= Double(to - from) }
            }
            var change = [Double](repeating: 0, count: beats - 1)
            for k in 1..<beats { for b in 0..<bands { change[k - 1] += abs(sound[k * bands + b] - sound[(k - 1) * bands + b]) / Double(bands) } }
            change.sort()
            return mean(change.suffix(max(1, change.count / 10)))
        }
        func ratio(_ a: Double, _ b: Double) -> Double {
            let some = (a + b) / 40 + 1e-12
            return Foundation.log((a + some) / (b + some))
        }
        let here = hits(bright, phase), there = hits(bright, between)
        return [
            Foundation.log(max(onsets, 1e-3)),
            differs(0) - differs(steps / 2),
            fades(thump, 0, rest: 4) - fades(thump, steps / 2, rest: 4),
            fades(high, 0, rest: 5) - fades(high, steps / 2, rest: 5),
            ratio(mean(hits(low, phase)), mean(hits(low, between))),
            ratio(changes(phase), changes(between)),
            (turns(here) - turns(there)) / ((mean(here) + mean(there)) / 2 + 1e-12),
        ]
    }
}
