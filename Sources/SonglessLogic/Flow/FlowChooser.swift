import Foundation

// What Automatic does. Port: windows/src/OpenMusic.Core/Playback/Flow/FlowChooser.cs; both run
// windows/tests/OpenMusic.Core.Tests/Fixtures/flow-chooser.json. All points are whole numbers so that both apps pick the same.

/// The ways Automatic brings one song into the next, as a DJ would have them at hand.
public enum FlowRecipe: String, Codable, CaseIterable, Sendable, Hashable {
    /// On one beat for a phrase or two, the bass changes hands in the middle.
    case blend
    /// The next song builds up under this one, and its drop takes over.
    case drop
    /// On one beat and short: two songs at full strength.
    case quick
    /// On one beat, highs, middle and bass handed over one after another: two calm songs that sound well together.
    case handover
    /// On one beat, this song sinks under the next one: voices or keys that don't go together.
    case wash
    /// This song thins out to its top, then the next one comes in at full strength on its first beat: tempos too far apart.
    case lift
    /// This song goes under (its top closes), then the next one comes in at full strength: as `lift`, the other way round.
    case dive
    /// This song stops on the next one's first beat, its last sound trails off behind it.
    case trail
    /// This song sinks away while the quiet start of the next one comes up: tempos too far apart.
    case sink
    /// Straight over, from the end of a phrase to the first beat.
    case cut
    /// This song plays out, the next one comes up under its quiet ending.
    case playOut

    /// The style it belongs to (what the player and the editor know).
    public var style: TransitionStyle {
        switch self {
        case .wash, .lift, .dive, .sink: .filter
        case .trail: .echo
        case .cut: .cut
        case .playOut: .fade
        case .blend, .drop, .quick, .handover: .blend
        }
    }

    /// Both songs on one beat: the next one is bent to this one's tempo.
    public var isMatched: Bool {
        switch self {
        case .blend, .drop, .quick, .handover, .wash: true
        case .lift, .dive, .trail, .sink, .cut, .playOut: false
        }
    }

    public var mix: TransitionMix {
        switch self {
        case .blend: .of(.blend)
        case .drop: TransitionMix(volume: .hardOut, eq: .swapEnd)
        case .quick: TransitionMix(volume: .quickIn, eq: .quickCut, filter: .closeLate)
        case .handover: TransitionMix(volume: .even, eq: .gradual)
        case .wash: TransitionMix(volume: .earlyLate, eq: .swapStart, filter: .lowPassOut)
        case .lift: TransitionMix(volume: .hardIn, filter: .highPassOut)
        case .dive: TransitionMix(volume: .hardIn, filter: .lowPassOut)
        case .trail: TransitionMix(volume: .overlap, effect: .trail)
        case .sink: TransitionMix(volume: .even, filter: .lowPassOut)
        case .cut, .playOut: TransitionMix(volume: .even)
        }
    }

    /// Its place in the list, for the points by turns.
    var index: Int { Self.allCases.firstIndex(of: self) ?? 0 }
}

/// Automatic: every way the two songs could go together (`FlowRecipe`, a length, a bar to begin on) gets points for what it
/// would do to them, and the best one is played. What counts: whether the tempos can be matched, two drum tracks that would
/// run side by side, a hole in the loudness (one song fading away before the other is there), keys that clash, two voices at
/// once, a line cut off, the ends of phrases, quiet endings and build-ups, how much of this song would be lost, and how sure
/// the measured beat is. Ways that are about as good take turns from pair to pair.
enum FlowChooser {
    struct Choice {
        var recipe: FlowRecipe
        /// Beat of A it begins on (B comes in).
        var start: Int
        /// How long (0: a cut).
        var beats: Int
        /// Beats before `start` on which A's filter begins.
        var lead: Int
        /// Beat of B it comes in on (0 without a beat in B).
        var entryB: Int
        var points: Int
    }

    private static let ways: [(recipe: FlowRecipe, lengths: [Int])] = [
        (.blend, [16, 32]), (.drop, [8, 16, 32]), (.quick, [4, 8]), (.handover, [16, 32]), (.wash, [8, 16]), (.lift, [4]), (.dive, [4]), (.trail, [4]),
        (.sink, [8]), (.cut, [0]), (.playOut, [8, 16]),
    ]

    /// Bars A may be left earlier than its last one.
    private static let earlierBars = 16

    /// - Parameters:
    ///   - rate: how far B is bent to A's tempo; nil: too far apart (or no beat in B).
    ///   - beatsOfB: beats of B that go by on one of A's when matched (half and double time).
    ///   - beats: a length someone picked; 0: any.
    ///   - effects: filters can be played (otherwise only ways that need none).
    ///   - earliest: A's beat before which nothing may begin.
    /// - Returns: nil when nothing fits (too little of A is left, or was measured).
    static func choose(a: FlowInfo, b: FlowInfo, gridA: BeatGrid, gridB: BeatGrid?, aEnd: TimeInterval, rate: Double?, beatsOfB: Double, beats: Int,
                       effects: Bool, earliest: Int?) -> Choice? {
        let last = gridA.beat(atOrBefore: aEnd - 0.05)
        let firstB = gridB.map { $0.barStart(atOrAfter: max(0, $0.beat(atOrAfter: b.lead - 0.02))) } ?? 0
        let songA = Side(gridA, sung: a.sung)
        let songB = gridB.map { Side($0, sung: b.sung) }
        let drop = gridB.flatMap { FlowPlanner.dropStart($0, from: firstB) }
        // Where B gets going after a quiet start nobody sings in: it may come in there.
        let wake = songB?.wake(firstB)
        let harmony = Self.harmony(gridA.chroma, gridB?.chroma)
        // The same for these two songs every time, different for the next pair.
        let turn = Self.turn(gridA, gridB, aEnd: aEnd)
        let bent = rate.map { Int((abs($0 - 1) * 1000).rounded()) } ?? 0

        func points(_ recipe: FlowRecipe, _ start: Int, _ n: Int, _ entry: Int, _ gains: [(a: Double, b: Double)]) -> Int {
            let end = start + n
            let matched = recipe.isMatched
            // B's beat while A is at beat i of the transition (side by side when they aren't matched).
            let step: Double = matched ? beatsOfB : gridB.map { gridA.period / $0.period } ?? 1
            func inB(_ i: Int) -> Int { entry + Int(Double(i) * step) }
            var points = 0

            // The two together.
            var drums = 0, voices = 0
            if let songB {
                for i in 0..<n {
                    let j = inB(i)
                    if songA.hasDrums(start + i), songB.hasDrums(j) { drums += 1 }
                    if songA.isSung(start + i), songB.isSung(j) { voices += 1 }
                }
            }
            let quietA = songA.level(start, end) < 50
            let quietB = songB.map { $0.level(entry, entry + 8) < 60 } ?? false
            let strongB = songB.map { $0.level(entry, entry + 4) >= 65 } ?? true
            let full = songA.level(end - 8, end) >= 80 && (songB.map { $0.level(entry, entry + 8) >= 80 } ?? false)
            let canMatch = rate == nil ? 0 : -5

            switch recipe {
            case .blend:
                points += 5 + (n == 32 ? -1 : 0) + harmony * (n == 32 ? 2 : 1)
                if full { points -= n == 32 ? 4 : 2 }
                if quietA || quietB { points += 2 }
                if n == 32, let songB, songA.isSteady(start, end), songB.isSteady(entry, inB(n)) { points += 3 }
                if bent > 50 { points -= n == 32 ? 4 : 1 } else if bent > 20, n == 32 { points -= 2 }
            case .drop:
                points += 9 + (n == 8 ? -2 : 0) + harmony
                if bent > 50, n == 32 { points -= 3 }
            case .quick:
                points += 4 + (full ? 4 : 0) + (n == 8 ? 2 : 0) + min(0, harmony)
            case .handover:
                points += 3 + harmony * 2 + (n == 32 ? -1 : 0)
                if drums * 2 < n { points += 3 }
                if full { points -= 3 }
                if bent > 50, n == 32 { points -= 3 }
            case .wash:
                points += 4 + (harmony < 0 ? 4 : 0) + (voices > 2 ? 2 : 0) + (n == 16 ? -1 : 0)
                voices /= 2
            case .lift:
                points += 5 + (strongB ? 4 : -4) + canMatch
                if quietA { points -= 3 }
                if songA.hasDrums(start - 2) { points += 1 }
                // Its filter has nearly taken the drums out.
                drums = 0
            case .dive:
                points += 5 + (strongB ? 4 : -4) + canMatch
                if quietA { points -= 3 }
                // Out of the deep into a bass.
                if let songB, songB.hasDrums(entry + 1) { points += 1 }
                drums = 0
            case .trail:
                points += 5 + (strongB ? 4 : -4) + canMatch
                // The last word, or the last hit, is what trails off.
                if songA.isSung(start - 1) || songA.isPhrase(start) { points += 1 }
                drums = 0
            case .sink:
                points += 5 + (quietB ? 3 : strongB ? -2 : 0) + canMatch
            case .cut:
                // Only where it is meant: both at full strength, and bars Flow is sure of.
                points += full && (gridA.barSure ?? 0) >= 0.7 && (gridB?.barSure ?? 0) >= 0.7 ? 7 : -6
                if rate != nil, harmony < 0 { points += 2 }
                if songA.section(end) >= 30 { points += 2 }
            case .playOut:
                points += 2 + (quietA ? 5 : -2) + (n == 16 && !quietB ? -1 : 0)
            }
            // Two drum tracks that aren't on one beat: a train wreck.
            if !matched { points -= min(10, drums) }
            points -= min(6, voices / 2)

            // The loudness from two bars before to two bars after, against what both songs usually have: no hole.
            var lowest = 100.0, power = 0.0
            var around = [Double](repeating: 0, count: n + 16)
            for i in -8..<(n + 8) {
                let gain: (a: Double, b: Double) = i < 0 ? (1, 0) : i < n ? gains[i] : (0, 1)
                let la = Double(min(100, songA.at(start + i))) * gain.a
                let heard = i < 0 ? 0 : songB.map { min(100, $0.at(inB(i))) } ?? 100
                let lb = Double(heard) * gain.b
                around[i + 8] = la * la + lb * lb
                power += around[i + 8]
                if i >= -4 { power -= around[i + 4] }
                if i >= -5 { lowest = min(lowest, (max(0, power) / 4).squareRoot()) }
            }
            points -= max(0, 65 - Int(lowest)) / 6

            // Seconds: long ones tire, hurried ones stumble.
            let seconds = Double(n) * gridA.period
            if seconds > 20 { points -= 6 } else if seconds > 16 { points -= 1 }
            if n >= 8, seconds < 3 { points -= 2 }

            // Where A is left: at the end of a phrase, where its ending begins, not in the middle of a line, and not with much
            // of it still to come.
            if songA.isPhrase(recipe == .lift || recipe == .dive || recipe == .trail ? start : end) { points += 2 }
            if songA.level(start - 8, start) - songA.level(start, start + 8) >= 25 { points += 2 }
            if songA.isSung(end - 1), songA.isSung(end + 1) { points -= recipe == .cut || recipe == .lift || recipe == .dive ? 3 : 2 }
            points -= Int(Double(songA.loud(end, last)) * gridA.period / 5)
            // A line of B that would be skipped.
            if let songB, songB.isSungBefore(entry) { points -= 6 }
            // Its quiet start skipped.
            if recipe != .drop { points -= (entry - firstB + 8) / 16 }

            return points * 2 + ((turn >> (recipe.index * 2)) & 3)
        }

        var best: Choice?
        for (recipe, lengths) in ways {
            if recipe.isMatched, rate == nil || songB == nil { continue }
            if recipe == .drop, drop == nil { continue }
            let needsEffects: Set<FlowRecipe> = [.wash, .lift, .dive, .trail, .sink]
            if !effects, needsEffects.contains(recipe) { continue }
            let short: Set<FlowRecipe> = [.cut, .lift, .dive, .trail, .quick]
            for n in beats > 0 && recipe != .cut ? [beats] : lengths {
                if beats > 0, beats != 4, short.contains(recipe) { continue }
                let lead: Int
                switch recipe {
                case .lift, .dive: lead = gridA.period < 0.5 && (turn >> 24) & 1 == 1 ? 16 : 8
                case .sink: lead = 8
                case .trail: lead = 1
                default: lead = 0
                }
                let before = recipe == .drop ? (drop ?? 0) - Int(Double(n) * beatsOfB) : firstB
                if before < firstB { continue }
                let gains = Self.gains(recipe, n)
                var entries = [before]
                if recipe != .drop, let wake { entries.append(wake) }
                for entry in entries {
                    let latest = gridA.barStart(atOrBefore: last - max(n, 1))
                    for bar in 0...earlierBars {
                        let start = latest - bar * 4
                        if start - lead < 4 { break }
                        if let earliest, start - lead < earliest { break }
                        let points = points(recipe, start, n, entry, gains)
                        // The later one when two are as good: more of the song.
                        if best.map({ points > $0.points }) ?? true {
                            best = Choice(recipe: recipe, start: start, beats: n, lead: lead, entryB: entry, points: points)
                        }
                    }
                }
            }
        }
        return best
    }

    /// How loud both songs are on each beat of it.
    private static func gains(_ recipe: FlowRecipe, _ n: Int) -> [(a: Double, b: Double)] {
        let mix = recipe.mix
        return (0..<n).map { i in
            let layers = mix.layers(beatsIn: Double(i) + 0.5, of: Double(n), beat: 0.5)
            return (Double(layers.volumeA), Double(layers.volumeB))
        }
    }

    /// How well the notes of two songs go together: 1 well, -1 not, 0 in between or not known.
    static func harmony(_ a: Data?, _ b: Data?) -> Int {
        guard let a, let b, a.count == 12, b.count == 12 else { return 0 }
        var sa = 0, sb = 0, aa = 0, bb = 0, ab = 0
        for (x, y) in zip(a.map(Int.init), b.map(Int.init)) {
            sa += x
            sb += y
            aa += x * x
            bb += y * y
            ab += x * y
        }
        let spread = (Double(12 * aa - sa * sa) * Double(12 * bb - sb * sb)).squareRoot()
        guard spread > 0 else { return 0 }
        let alike = Double(12 * ab - sa * sb) / spread
        return alike >= 0.45 ? 1 : alike <= -0.1 ? -1 : 0
    }

    /// A number from the two songs' measurements, for ways that are about as good to take turns.
    private static func turn(_ a: BeatGrid, _ b: BeatGrid?, aEnd: TimeInterval) -> Int {
        var x: UInt32 = 2_166_136_261
        for value in [a.bpm, aEnd, b?.bpm ?? 0, b?.firstBeat ?? 0] {
            x ^= UInt32(truncatingIfNeeded: Int64((value * 100 + 0.5).rounded(.down)))
            x = x &* 16_777_619
        }
        x ^= x >> 15
        x = x &* 2_246_822_519
        x ^= x >> 13
        x = x &* 3_266_489_917
        x ^= x >> 16
        return Int(x & 0x7FFF_FFFF)
    }

    /// One song's measured piece, as percentages of how loud it usually is.
    private struct Side {
        private let levels: [Int], bass: [Int]
        private var sung: [Bool]
        private var firstSung = Int.max
        private var phrase: Int?

        init(_ grid: BeatGrid, sung lines: [SungLine]?) {
            let count = grid.energy.count
            levels = Self.percent(grid.energy)
            // Without bands (an older measurement) the loudness has to do.
            if let bands = grid.bands.map({ [UInt8]($0) }), bands.count >= count * 3 {
                bass = Self.percent((0..<count).map { Float(bands[$0 * 3]) / 255 * (Float(bands[$0 * 3]) / 255) })
            } else {
                bass = levels
            }
            sung = [Bool](repeating: false, count: count)
            for line in lines ?? [] {
                let from = max(0, grid.beat(atOrBefore: line.start)), to = min(count - 1, grid.beat(atOrBefore: line.end))
                if to >= 0, from < count { firstSung = min(firstSung, from) }
                if from <= to { for i in from...to { sung[i] = true } }
            }
            // The beat a phrase of four bars starts on (0...15), where most of the changes fall; nil when they fall anywhere.
            var sums = [0, 0, 0, 0]
            for i in stride(from: grid.barPhase, to: count, by: 4) { sums[(i - grid.barPhase) / 4 % 4] += section(i) }
            var best = 0
            for i in 1..<4 where sums[i] > sums[best] { best = i }
            let all = sums.reduce(0, +)
            phrase = sums[best] * 10 >= all * 4 && all > 0 ? grid.barPhase + best * 4 : nil
        }

        /// Each beat against the loud part of the song (the beat louder than three quarters of them).
        private static func percent(_ values: [Float]) -> [Int] {
            guard !values.isEmpty else { return [] }
            let loud = values.sorted()[values.count * 3 / 4]
            return values.map { loud > 0 ? Int(min(200, $0 / loud * 100)) : 0 }
        }

        private static func mean(_ x: [Int], _ from: Int, _ to: Int) -> Int {
            let from = max(0, from), to = min(x.count, to)
            guard to > from else { return 0 }
            var sum = 0
            for i in from..<to { sum += x[i] }
            return sum / (to - from)
        }

        func level(_ from: Int, _ to: Int) -> Int { Self.mean(levels, from, to) }

        /// Drums (or a bass line): the bass of this bar is at least half as loud as usual.
        func hasDrums(_ beat: Int) -> Bool { Self.mean(bass, beat - 1, beat + 3) >= 45 && Self.mean(levels, beat - 1, beat + 3) >= 35 }

        func at(_ beat: Int) -> Int { levels.indices.contains(beat) ? levels[beat] : 0 }

        /// The first bar at full strength after a start that is quieter by half, at most 16 bars in; nil when it starts
        /// strong, or someone sings before.
        func wake(_ first: Int) -> Int? {
            var beat = first + 4
            while beat <= first + 64, beat + 8 <= levels.count {
                if level(beat, beat + 4) >= 75, level(beat, beat + 8) >= 75 {
                    return level(first, beat) < 55 && !isSungBefore(beat) ? beat : nil
                }
                beat += 4
            }
            return nil
        }

        func isSung(_ beat: Int) -> Bool { sung.indices.contains(beat) && sung[beat] }

        func isSungBefore(_ beat: Int) -> Bool { firstSung < beat }

        /// Beats from one to another that are still the song at its usual loudness, not its ending.
        func loud(_ from: Int, _ to: Int) -> Int {
            let from = max(0, from), to = min(levels.count, to)
            guard from < to else { return 0 }
            var count = 0
            for i in from..<to where levels[i] >= 40 { count += 1 }
            return count
        }

        func isSteady(_ from: Int, _ to: Int) -> Bool {
            guard from >= 0, to <= levels.count else { return false }
            var low = Int.max, high = 0, i = from
            while i + 4 <= to {
                let bar = level(i, i + 4)
                low = min(low, bar)
                high = max(high, bar)
                i += 4
            }
            return high > 0 && low * 10 >= high * 7
        }

        /// How much the music changes at this beat, in percent: the two bars after against the two before.
        func section(_ beat: Int) -> Int {
            guard beat >= 8, beat + 8 <= levels.count else { return 0 }
            func change(_ x: [Int]) -> Int {
                let before = Self.mean(x, beat - 8, beat), after = Self.mean(x, beat, beat + 8), most = max(before, after)
                return most < 20 ? 0 : abs(after - before) * 100 / most
            }
            return max(change(levels), change(bass))
        }

        func isPhrase(_ beat: Int) -> Bool {
            guard let phrase else { return false }
            return ((beat - phrase) % 16 + 16) % 16 == 0
        }
    }
}
