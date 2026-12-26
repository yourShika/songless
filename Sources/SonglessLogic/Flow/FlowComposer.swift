import Foundation

// What Flow Experimental does. Port: windows/src/OpenMusic.Core/Playback/Flow/FlowComposer.cs; both run
// Fixtures/flow-composer.json. All points are whole numbers so that both apps pick the same.

/// What spoke for a way, for the editor to say in words.
public enum FlowReason: String, Codable, CaseIterable, Sendable, Hashable {
    /// Kept for these two songs.
    case kept
    case sameBeat, temposApart, noBeat, keysFit, keysClash, bothBass, voices, quietEnding, quietStart, levelsApart, calm, alike, notMeasured
}

/// Flow Experimental: every way the two songs could go together (`FlowBlend`, a length, a place to begin and one to come
/// in) is played through on what was measured, band by band, and gets points: does the way suit the songs, do two voices,
/// two basses or two drum tracks meet, does the loudness run on, is a line cut off, how much of the songs is lost, how sure
/// is what was measured. The best one is played; of those about as good (`margin`) the one not heard lately. Never a worse
/// one for the sake of variety.
enum FlowComposer {
    /// Steps a beat, and the beats followed before and after a transition.
    private static let steps = 2, before = 4, after = 8
    /// Bars this song may be left earlier than its last one.
    private static let earlierBars = 16
    /// Music with drums or a bass line in fewer of its beats than this (percent) is calm.
    private static let calmDrums = 25
    private static let lengths = [2, 4, 8, 12, 16, 24, 32, 40, 48]

    /// How long a way may take (s), the furthest a tempo is bent for it (‰, 0: never on one beat).
    private static func range(_ blend: FlowBlend) -> (least: Double, most: Double, bend: Int) {
        switch blend {
        case .silk: (3.5, 11, 50)
        case .harmonic: (8, 20, 60)
        case .bass: (4, 12, 60)
        case .floating: (3.5, 12, 0)
        case .layered: (7, 16, 50)
        case .vocal: (3, 11, 50)
        case .outro: (4, 16, 0)
        case .invisible: (1.4, 5, 30)
        case .bridge: (4.5, 12, 50)
        case .rhythm: (3, 9, 60)
        case .separation: (0.9, 3.4, 0)
        case .ambient: (9, 20, 0)
        }
    }

    /// What a character makes of a way.
    private static func liking(_ character: FlowCharacter, _ blend: FlowBlend) -> Int {
        switch (character, blend) {
        case (.natural, .silk), (.natural, .outro), (.natural, .invisible): 2
        case (.natural, .floating), (.natural, .vocal): 1
        case (.natural, .rhythm): -1
        case (.natural, .layered): -2
        case (.creative, .layered): 3
        case (.creative, .rhythm), (.creative, .harmonic): 2
        case (.creative, .bass): 1
        case (.creative, .silk): -1
        case (.creative, .invisible): -3
        default: 0
        }
    }

    /// How many points a way may be behind the best one and still take its turn.
    private static func margin(_ character: FlowCharacter) -> Int {
        switch character {
        case .natural: 2
        case .balanced: 3
        case .creative: 5
        }
    }

    /// Only one song has the bass at a time: the way gives it over within a few beats, and the listener lets it.
    private static func handsBassOver(_ blend: FlowBlend, _ taste: FlowTaste) -> Bool {
        guard taste.bassHandover, taste.intensity >= 20 else { return false }
        return switch blend {
        case .bass, .harmonic, .layered, .vocal, .rhythm: true
        default: false
        }
    }

    // MARK: The plan

    static func compose(a: FlowInfo, b: FlowInfo, aEnd: TimeInterval, choice: TransitionChoice, effects: Bool, earliest: TimeInterval?, taste: FlowTaste,
                        recent: [FlowBlend]?, pin: FlowPin? = nil) -> FlowPlan? {
        let ranked = ranked(a: a, b: b, aEnd: aEnd, choice: choice, effects: effects, earliest: earliest, taste: taste, pin: pin)
        guard !ranked.plans.isEmpty else { return nil }
        return ranked.plans[pick(ranked.points, ranked.plans, margin(taste.character), choice.blend == nil ? recent : nil)]
    }

    /// The best one, or of those within `margin` points of it the one heard longest ago.
    private static func pick(_ points: [Int], _ plans: [FlowPlan], _ margin: Int, _ recent: [FlowBlend]?) -> Int {
        guard let recent, !recent.isEmpty else { return 0 }
        var best = 0, longest = -1
        for i in plans.indices {
            guard points[i] >= points[0] - margin else { break }
            var ago = 0
            while ago < recent.count, recent[recent.count - 1 - ago] != plans[i].score?.blend { ago += 1 }
            // Four transitions later it is as good as new.
            if min(ago, 4) > longest { (best, longest) = (i, min(ago, 4)) }
        }
        return best
    }

    typealias Ranked = (plans: [FlowPlan], points: [Int])

    private struct Asked: Equatable {
        var tail: BeatGrid?, intro: BeatGrid?, introA: BeatGrid?, tailB: BeatGrid?
        var lead: TimeInterval, end: TimeInterval
        var choice: TransitionChoice
        var effects: Bool
        var earliest: Int?
        var taste: FlowTaste
        var sungA: [SungLine]?, sungB: [SungLine]?
        var pin: FlowPin?
        var placeA: BeatGrid?, placeB: BeatGrid?
    }

    /// The engine plans again on every tick until the start: the same question gets the same answer without the work.
    private final class Answers: @unchecked Sendable {
        private let lock = NSLock()
        private var known: [(asked: Asked, ranked: Ranked)] = []

        func find(_ asked: Asked) -> Ranked? { lock.withLock { known.first { $0.asked == asked }?.ranked } }

        func keep(_ asked: Asked, _ ranked: Ranked) {
            lock.withLock {
                if known.count >= 6 { known.removeFirst() }
                known.append((asked, ranked))
            }
        }
    }
    private static let answers = Answers()

    /// The best plan of each way that is possible, the best way first.
    static func ranked(a: FlowInfo, b: FlowInfo, aEnd: TimeInterval, choice: TransitionChoice, effects: Bool, earliest: TimeInterval?, taste: FlowTaste,
                       pin: FlowPin? = nil) -> Ranked {
        // (the time that is left runs on with each tick: its beat is what counts)
        let asked = Asked(tail: a.tail, intro: b.intro, introA: a.intro, tailB: b.tail, lead: b.lead, end: aEnd, choice: choice, effects: effects,
                          earliest: earliest.map { Work.count(a, aEnd, pin).beat(atOrAfter: $0) }, taste: taste, sungA: a.sung, sungB: b.sung,
                          pin: pin, placeA: a.place, placeB: b.place)
        if let known = answers.find(asked) { return known }
        var work = Work(a: a, b: b, aEnd: aEnd, choice: choice, effects: effects, earliest: earliest, taste: taste, pin: pin)
        let ranked = work.run()
        answers.keep(asked, ranked)
        return ranked
    }

    /// A way's score for a transition of `n` beats, `seconds` long.
    /// `pivot`: where the middle changes hands (0...1), for the way that asks for it. `apart`: how much louder this song is
    /// than the next (dB).
    static func make(_ blend: FlowBlend, beats n: Int, seconds: Double, pivot: Double, apart: Double, taste: FlowTaste, effects: Bool) -> FlowScore {
        func t(_ at: Double, _ width: Double) -> FlowTurn { FlowTurn(at, width) }
        var s: FlowScore
        switch blend {
        case .silk: s = FlowScore(blend, bass: t(0.55, 0.2), lowMid: t(0.5, 0.32), mid: t(0.5, 0.4), presence: t(0.47, 0.42), air: t(0.44, 0.44))
        case .harmonic: s = FlowScore(blend, bass: t(0.5, 0.12), lowMid: t(0.52, 0.34), mid: t(0.5, 0.45), presence: t(0.45, 0.42), air: t(0.4, 0.4), under: 0.25, narrow: 0.15)
        case .bass: s = FlowScore(blend, bass: t(0.55, 0.12), lowMid: t(0.46, 0.3), mid: t(0.42, 0.36), presence: t(0.36, 0.34), air: t(0.3, 0.3))
        case .floating:
            s = FlowScore(blend, bass: t(0.6, 0.2), lowMid: t(0.6, 0.28), mid: t(0.55, 0.36), presence: t(0.5, 0.4), air: t(0.45, 0.42),
                          gap: -0.06, under: 0.2, room: 0.5, narrow: 0.3)
        case .layered: s = FlowScore(blend, bass: t(0.76, 0.06), lowMid: t(0.62, 0.16), mid: t(0.5, 0.18), presence: t(0.34, 0.2), air: t(0.2, 0.2))
        case .vocal:
            s = FlowScore(blend, bass: t(pivot + 0.05, 0.1), lowMid: t(pivot, 0.2), mid: t(pivot, 0.14), presence: t(pivot, 0.16), air: t(pivot - 0.12, 0.3))
        case .outro: s = FlowScore(blend, bass: t(0.55, 0.3), lowMid: t(0.55, 0.32), mid: t(0.55, 0.34), presence: t(0.52, 0.34), air: t(0.5, 0.34), gap: 0.24)
        case .invisible: s = FlowScore(blend, bass: t(0.5, 0.5), lowMid: t(0.5, 0.5), mid: t(0.5, 0.5), presence: t(0.5, 0.5), air: t(0.5, 0.5))
        case .bridge: s = FlowScore(blend, bass: t(0.6, 0.16), lowMid: t(0.58, 0.28), mid: t(0.55, 0.34), presence: t(0.52, 0.36), air: t(0.5, 0.38))
        case .rhythm: s = FlowScore(blend, bass: t(0.5, 0.05), lowMid: t(0.5, 0.12), mid: t(0.48, 0.24), presence: t(0.34, 0.28), air: t(0.28, 0.28))
        case .separation:
            s = FlowScore(blend, bass: t(0.46, 0.24), lowMid: t(0.48, 0.28), mid: t(0.5, 0.3), presence: t(0.5, 0.3), air: t(0.5, 0.3), gap: -0.16, room: 0.6)
        case .ambient:
            s = FlowScore(blend, bass: t(0.52, 0.36), lowMid: t(0.5, 0.42), mid: t(0.5, 0.46), presence: t(0.46, 0.44), air: t(0.42, 0.42), room: 0.3, narrow: 0.2)
        }
        // The bass on a bar, and as quickly as the way wants it (beats each way).
        let beats = Double(max(1, n))
        let handover = switch blend {
        case .rhythm: 0.4
        case .layered: 0.75
        case .vocal: 1.5
        case .bass, .harmonic: 2.0
        default: 0.0
        }
        if n >= 8 { s.bass.at = (s.bass.at * Double(n) / 4).rounded() * 4 / beats }
        if handover > 0 { s.bass.width = handover / beats }

        // As far apart as the listener wants the bands.
        let strength = Double(max(0, min(100, taste.intensity))) / 100
        let apartness = min(1, strength * 1.6), bass = taste.bassHandover ? min(1, strength * 5) : 0
        let mid = s.mid
        s.bass = mid.toward(s.bass, bass)
        s.lowMid = mid.toward(s.lowMid, apartness)
        s.presence = mid.toward(s.presence, apartness)
        s.air = mid.toward(s.air, apartness)
        s.under *= apartness
        s.room *= strength
        s.narrow *= strength
        if blend == .bridge {
            let part = pow(10, -min(10, abs(apart)) * 0.6 / 20)
            if apart > 0 { s.settle = part } else { s.rise = part }
        }
        if !effects { s = s.volumeOnly }
        // The room dies away before the song is stopped.
        if seconds < 1.5 { s.room = 0 }
        let end = diesAway(s.room, seconds)
        s.bass = s.bass.within(gap: s.gap, end: end)
        s.lowMid = s.lowMid.within(gap: s.gap, end: end)
        s.mid = s.mid.within(gap: s.gap, end: end)
        s.presence = s.presence.within(gap: s.gap, end: end)
        s.air = s.air.within(gap: s.gap, end: end)
        return s
    }

    /// Until when all of this song is gone (0...1), so that its room has died away by the end.
    private static func diesAway(_ room: Double, _ seconds: Double) -> Double { room > 0 ? 1 - min(0.4, 0.6 / seconds) : 1 }

    // MARK: One pair of songs being looked at

    /// What a way's points are made of.
    private struct Points {
        var way = 0, together = 0, singing = 0, loudness = 0, length = 0, leaving = 0, coming = 0, trust = 0
        /// The songs sound alike where they meet.
        var alike = false
        var total: Int { way + together + singing + loudness + length + leaving + coming + trust }
    }

    private struct Candidate {
        var blend: FlowBlend
        var start: Int, beats: Int, entry: Int
        var matched: Bool
        var score: FlowScore
        var points: Points
    }

    /// How loud each band is through a score, step by step.
    private struct Shape {
        let score: FlowScore
        /// Power per step of bass, middle and top.
        let a: [Double], b: [Double]
        let count: Int

        init(_ score: FlowScore, _ n: Int) {
            self.score = score
            count = (before + n + after) * steps
            var a = [Double](repeating: 0, count: count * 3), b = a
            for k in 0..<count {
                let p = ((Double(k) + 0.5) / Double(steps) - Double(before)) / Double(max(1, n))
                for band in 0..<3 {
                    a[k * 3 + band] = p <= 0 ? 1 : p >= 1 ? 0 : Self.mean(band) { score.levelA($0, p) }
                    b[k * 3 + band] = p <= 0 ? 0 : p >= 1 ? 1 : Self.mean(band) { score.levelB($0, p) }
                }
            }
            self.a = a
            self.b = b
        }

        /// The score's five bands as the three that are measured.
        private static func mean(_ band: Int, _ level: (Int) -> Double) -> Double {
            func sq(_ x: Double) -> Double { x * x }
            return switch band {
            case 0: sq(level(0))
            case 1: 0.45 * sq(level(1)) + 0.55 * sq(level(2))
            default: 0.6 * sq(level(3)) + 0.4 * sq(level(4))
            }
        }
    }

    private struct Work {
        private let a: FlowInfo, b: FlowInfo
        private let choice: TransitionChoice
        private let taste: FlowTaste
        private let effects: Bool, knownA: Bool, barsA: Bool
        private let aEnd: TimeInterval
        private let gridA: BeatGrid
        /// The next song's beat where it can be mixed on, and the one it is only followed by.
        private let gridB: BeatGrid?, heardB: BeatGrid?
        private let songA: FlowChooser.Side
        private let songB: FlowChooser.Side?
        private let last: Int, firstB: Int, harmony: Int, bent: Int
        private let earliest: Int?
        private let pace: FlowPace
        /// The one's end and the other's start are calm. Whether they are where the songs meet: `isCalm`.
        private let calm: Bool
        private let pin: FlowPin?
        /// This song's beat at the place chosen in it.
        private let leave: Int?
        /// The next song's place is chosen: `firstB` is the beat there.
        private let enters: Bool
        private var kept: FlowBlend?

        init(a: FlowInfo, b: FlowInfo, aEnd: TimeInterval, choice: TransitionChoice, effects: Bool, earliest: TimeInterval?, taste: FlowTaste, pin: FlowPin?) {
            (self.a, self.b, self.aEnd, self.choice, self.effects, self.taste) = (a, b, aEnd, choice, effects, taste)
            kept = choice.blend
            enters = pin?.into != nil
            let knownA = Self.isMeasured(a, aEnd, pin), gridA = Self.count(a, aEnd, pin)
            let leave = pin?.out.map { FlowPin.nearest(gridA, $0) }
            self.leave = leave
            let startB = pin?.into != nil ? b.place : b.intro
            let gridB = startB.flatMap { $0.isTrusted ? $0 : nil }
            let heardB = gridB ?? startB.flatMap { $0.energy.count >= 8 ? $0 : nil }
            let firstB: Int = if let into = pin?.into { heardB.map { FlowPin.nearest($0, into) } ?? 0 }
                else if let gridB { gridB.barStart(atOrAfter: max(0, gridB.beat(atOrAfter: b.lead - 0.02))) }
                else if let heardB { max(0, heardB.beat(atOrAfter: b.lead - 0.02)) } else { 0 }
            let songA = FlowChooser.Side(gridA, sung: a.sung, other: a.intro, goesOn: leave != nil)
            let songB = heardB.map { FlowChooser.Side($0, sung: b.sung, other: b.tail, goesOn: pin?.into != nil) }
            let last = gridA.beat(atOrBefore: aEnd - 0.05)
            barsA = knownA && gridA.isTrusted
            harmony = taste.harmony ? FlowChooser.harmony(knownA ? gridA.chroma : nil, heardB?.chroma) : 0
            let pace = FlowPace.of(choice, barsA ? gridA : nil, gridB)
            bent = pace.match.map { Int((abs($0 - 1) * 1000).rounded()) } ?? 0
            calm = knownA && songB.map {
                Self.drumsA(songA, leave, last) < FlowComposer.calmDrums && Self.drums($0, firstB, firstB + 32) < FlowComposer.calmDrums
            } ?? false
            self.earliest = earliest.map { gridA.beat(atOrAfter: $0) }
            (self.knownA, self.gridA, self.gridB, self.heardB, self.firstB, self.songA, self.songB, self.last) = (knownA, gridA, gridB, heardB, firstB, songA, songB, last)
            (self.pace, self.pin) = (pace, pin?.at(pace))
        }

        private static func isMeasured(_ a: FlowInfo, _ aEnd: TimeInterval, _ pin: FlowPin?) -> Bool {
            if pin?.out != nil { return (a.place?.energy.count ?? 0) >= 16 }
            guard let grid = a.tail, grid.energy.count >= 16 else { return false }
            return grid.time(ofBeat: grid.energy.count) > aEnd - 12
        }

        /// What this song's beats are counted by, at its end or at the place chosen in it. Not measured: half seconds.
        static func count(_ a: FlowInfo, _ aEnd: TimeInterval, _ pin: FlowPin?) -> BeatGrid {
            if let grid = pin?.out == nil ? a.tail : a.place, isMeasured(a, aEnd, pin) { return grid }
            if let out = pin?.out { return FlowPin.halfSeconds(out) }
            return BeatGrid(bpm: 120, firstBeat: max(0, aEnd - 60), barPhase: 0, confidence: 0, energy: [])
        }

        /// Drums where this song is left: in its last 32 beats, or the 32 from the place on.
        private static func drumsA(_ songA: FlowChooser.Side, _ leave: Int?, _ last: Int) -> Int {
            if let leave { return drums(songA, leave, leave + 32) }
            return drums(songA, last - 32, last)
        }

        /// The next song's beats for one of this one's.
        private func beatsOfB(_ matched: Bool) -> Double { matched ? pace.beatsOfB : heardB.map { gridA.period / $0.period } ?? 1 }

        /// Neither song has a beat to speak of while both play. A quiet ending alone doesn't make a song calm: a long
        /// transition begins before it, over its drums.
        private func isCalm(_ start: Int, _ n: Int, _ into: Int, _ matched: Bool) -> Bool {
            guard calm, let songB else { return false }
            let endB = into + Int((Double(n) * beatsOfB(matched)).rounded(.down))
            return Self.drums(songA, start, start + n) < FlowComposer.calmDrums && Self.drums(songB, into, endB) < FlowComposer.calmDrums
        }

        /// In how many of these beats there are drums or a bass line, in percent.
        private static func drums(_ side: FlowChooser.Side, _ from: Int, _ to: Int) -> Int {
            guard from < to else { return 0 }
            var count = 0
            for i in from..<to where side.hasDrums(i) { count += 1 }
            return count * 100 / (to - from)
        }

        private func toneA(_ beat: Int, _ band: Int) -> Double { knownA ? songA.tone(beat, band) : beat <= last ? FlowChooser.Side.typical(band) : 0 }

        private func toneB(_ beat: Int, _ band: Int) -> Double {
            guard let songB else { return beat < 0 ? 0 : FlowChooser.Side.typical(band) }
            return songB.tone(beat, band, hold: true)
        }

        /// The mean loudness (power, 1 the loud part) of some beats.
        private static func power(_ tone: (Int, Int) -> Double, _ from: Int, _ to: Int) -> Double {
            guard from < to else { return 0 }
            var sum = 0.0
            for i in from..<to { for band in 0..<3 { sum += tone(i, band) } }
            return sum / Double(to - from)
        }

        /// How loud a song is around there when it plays on (dB): its louder stretches, not a break or its last bars.
        private static func usual(_ tone: (Int, Int) -> Double, _ from: Int, _ to: Int) -> Double {
            var levels: [Double] = []
            var i = max(0, from)
            while i + 4 <= to {
                levels.append(db(power(tone, i, i + 4)))
                i += 4
            }
            guard !levels.isEmpty else { return db(power(tone, from, to)) }
            levels.sort()
            return levels[Int(Double(levels.count) * 0.7)]
        }

        private static func db(_ power: Double) -> Double { 10 * log10(max(1e-5, power)) }

        mutating func run() -> Ranked {
            var best: [FlowBlend: Candidate] = [:]
            // A length the listener asked for that no way can have here gives way.
            if let kept {
                // As it was weighed among the others first, so that it plays as the editor showed it; then with any length,
                // then also where Flow wouldn't have thought of it.
                weigh(kept, strict: true, &best)
                if best.isEmpty { weigh(kept, strict: false, &best) }
                if best.isEmpty { weigh(kept, strict: false, &best, asked: true) }
                if best.isEmpty, leave != nil { weigh(kept, strict: false, &best, asked: true, shorter: true) }
                // Not possible with these songs (no line to change hands around, too little time left): Flow picks.
                if best.isEmpty { self.kept = nil }
            }
            for round in 0..<2 where best.isEmpty {
                for blend in FlowBlend.allCases { weigh(blend, strict: round == 0, &best) }
            }
            // Too little is left from the place for any way as long as it wants to be: as much as there is.
            if best.isEmpty, leave != nil {
                for blend in FlowBlend.allCases { weigh(blend, strict: false, &best, shorter: true) }
            }
            // As good as each other: in the order of the ways.
            let ranked = FlowBlend.allCases.compactMap { best[$0] }.enumerated()
                .sorted { ($1.element.points.total, $0.offset) < ($0.element.points.total, $1.offset) }.map(\.element)
            return (ranked.map(plan), ranked.map(\.points.total))
        }

        private func weigh(_ blend: FlowBlend, strict: Bool, _ best: inout [FlowBlend: Candidate], asked: Bool = false, shorter: Bool = false) {
            let (least, most, bend) = FlowComposer.range(blend)
            // On one beat because the listener wants it, any way is, as with two songs of one tempo.
            let matched = pace.match != nil && songB != nil && (pace.isAsked || bent <= bend)
            if !asked {
                switch blend {
                case .harmonic: if !(matched && harmony > 0) { return }
                case .rhythm:
                    guard matched, let songB, Self.drumsA(songA, leave, last) >= 40, Self.drums(songB, firstB, firstB + 32) >= 40 else { return }
                case .layered: if !(matched || calm) { return }
                case .ambient: if !calm { return }
                case .vocal: if a.sung == nil, b.sung == nil { return }
                default: break
                }
                // Nothing to hand over apart from each other.
                if !effects, blend == .bass || blend == .layered || blend == .vocal { return }
                // Nor when the listener wants the bands together, or the bass with them (a way they kept plays, as long as ever).
                if kept == nil, taste.intensity <= 0, blend == .bass || blend == .layered { return }
                if kept == nil, !taste.bassHandover, blend == .bass { return }
            }
            let (wantLeast, wantMost): (Double, Double) = if !strict { (0, 60) } else {
                switch taste.length {
                case .short: (0, 4)
                case .medium: (4, 10)
                case .long: (9, 24)
                case .automatic: (0, 60)
                }
            }
            let entries = entries()
            let beatsOfB = beatsOfB(matched)
            for n in counts(matched, all: shorter) {
                let seconds = Double(n) * gridA.period
                if choice.isAutomaticLength, !shorter, seconds < least || seconds > most || seconds < wantLeast || seconds > wantMost { continue }
                var shapes: [Int: Shape] = [:]
                let latest = leave ?? (barsA ? gridA.barStart(atOrBefore: last - n) : last - n)
                for bar in 0...(leave == nil ? FlowComposer.earlierBars : 0) {
                    let start = latest - bar * 4
                    if leave == nil {
                        if start < FlowComposer.before { break }
                        if let earliest, start < earliest { break }
                    }
                    var turns = blend == .vocal ? pivot(start, n) : 0
                    // Kept for songs with a place it goes the same way where the lyrics aren't loaded.
                    if turns == nil, pin != nil, kept == .vocal { turns = n / 2 }
                    guard let pivot = turns else { continue }
                    for (entry, early) in entries {
                        // An entry that is meant to arrive as this song leaves.
                        var into = early ? entry - Int(Double(n) * beatsOfB) : entry
                        if early, let gridB { into = gridB.barStart(atOrAfter: into) }
                        if into < firstB { continue }
                        // Coming in later, the next song would run out in the transition.
                        if into > firstB, let runsOut = pin?.lastB, let heardB,
                           heardB.time(ofBeat: into) + seconds * (pin?.pace ?? (matched ? pace.match ?? 1 : 1)) > runsOut { continue }
                        if !asked, blend == .ambient || (blend == .layered && !matched), !isCalm(start, n, into, matched) { continue }
                        func inB(_ i: Double) -> Int { into + Int((i * beatsOfB).rounded(.down)) }
                        let end = inB(Double(n))
                        let levelA = Self.db(Self.power(toneA, start - 8, start)), levelB = Self.db(Self.power(toneB, end, end + 8))
                        let apart = levelA - levelB
                        if blend == .bridge, abs(apart) < 4, !asked { continue }
                        let step = blend == .bridge ? Int(max(-10, min(10, apart)).rounded()) : 0
                        let shape: Shape
                        if let known = shapes[pivot * 100 + step] {
                            shape = known
                        } else {
                            shape = Shape(FlowComposer.make(blend, beats: n, seconds: seconds, pivot: Double(pivot) / Double(n), apart: Double(step), taste: taste, effects: effects), n)
                            shapes[pivot * 100 + step] = shape
                        }
                        let (points, ease) = points(blend, start, n, into, matched, shape, pace: beatsOfB, levelA, levelB)
                        // The later one when two are as good: more of the song.
                        if let was = best[blend], points.total <= was.points.total { continue }
                        var score = shape.score
                        if ease > 0 { score.ease = ease }
                        best[blend] = Candidate(blend: blend, start: start, beats: n, entry: into, matched: matched, score: score, points: points)
                    }
                }
            }
        }

        /// The lengths to weigh: with a place, only what fits there.
        private func counts(_ matched: Bool, all: Bool) -> [Int] {
            let room = pin?.room(aEnd: aEnd, period: gridA.period, rate: matched ? pace.match ?? 1 : 1, inAt: heardB?.time(ofBeat: firstB) ?? b.lead) ?? .max
            if all { return [min(room, choice.isAutomaticLength ? FlowComposer.lengths.last ?? 0 : choice.beats)] }
            if choice.isAutomaticLength { return FlowComposer.lengths.filter { $0 <= room } }
            // At its end, one that isn't among the lengths of old takes what was measured.
            let most = leave != nil || choice.knownBeats == choice.beats ? choice.beats : max(1, last - FlowComposer.before - 4)
            return [min(choice.beats, most, room)]
        }

        /// Where the next song may come in: its start, and where it gets going after a quiet one, at once or as this song
        /// leaves.
        private func entries() -> [(entry: Int, early: Bool)] {
            var entries = [(entry: firstB, early: false)]
            guard let songB, !enters else { return entries }
            let wake = songB.wake(firstB)
            if let wake {
                entries.append((wake, true))
                entries.append((wake, false))
            }
            if let gridB, let drop = FlowPlanner.dropStart(gridB, from: firstB), drop != wake { entries.append((drop, true)) }
            return entries
        }

        /// The beat of the transition where the middle changes hands: after this song's last line in it, else before the
        /// next one's first. Nil: nobody sings there.
        private func pivot(_ start: Int, _ n: Int) -> Int? {
            let most = Int(Double(n) * 0.72)
            for i in stride(from: n - 1, through: 0, by: -1) where songA.isSung(start + i) { return max(Int(Double(n) * 0.25), min(most, i + 2)) }
            guard let songB else { return nil }
            for i in 0..<max(0, n) where songB.isSung(firstB + i) { return max(Int(Double(n) * 0.3), min(most, i - 1)) }
            return nil
        }

        private func points(_ blend: FlowBlend, _ start: Int, _ n: Int, _ entry: Int, _ matched: Bool, _ shape: Shape, pace: Double,
                            _ levelA: Double, _ levelB: Double) -> (Points, ease: Double) {
            func inB(_ i: Double) -> Int { entry + Int((i * pace).rounded(.down)) }
            func r(_ x: Double) -> Int { Int(x.rounded()) }
            let period = gridA.period, seconds = Double(n) * period, step = period / Double(FlowComposer.steps)
            let end = start + n, endB = inB(Double(n))
            var p = Points()
            let bassA = knownA && Self.drums(songA, start, end) >= 40, bassB = songB.map { Self.drums($0, entry, endB) >= 40 } ?? false
            let apart = abs(levelA - levelB)
            // Quiet against how loud the song usually is: a quiet ending, a quiet start.
            let quietA = knownA && songA.level(start, end) < 50, quietB = songB.map { $0.level(entry, endB) < 55 } ?? false
            let bright = songB == nil || !knownA ? 0
                : abs(Self.brightness(toneA, start - 8, start) - Self.brightness(toneB, endB, endB + 8))
            let alike = knownA && songB != nil && apart < 3.5 && bright < 0.12 && harmony >= 0
            p.alike = alike

            // Does the way suit the two?
            let way = switch blend {
            case .silk: 6 + (alike ? 3 : 0) + (bassA && bassB && !matched ? -3 : 0)
            case .harmonic: 9 + (songA.isSteady(start, end) ? 2 : 0) + (quietA || quietB ? 1 : 0)
            case .bass: bassA && bassB ? 9 : bassA || bassB ? 5 : 0
            case .floating: 5 + (quietB ? 3 : 0) + (quietA ? 2 : 0) + (matched ? -2 : 0)
            case .layered: 7 + (harmony > 0 ? 2 : harmony < 0 ? -3 : 0)
            case .vocal: 8
            case .outro: (quietA ? 6 : -8) + (taste.naturalOutros ? 3 : 0)
            case .invisible: 5 + (alike ? 2 : 0) + (quietA || quietB ? 1 : 0)
            case .bridge: 6 + min(4, Int(apart - 4))
            case .rhythm: 9 + (harmony < 0 ? 1 : 0)
            case .separation: 4 + (harmony < 0 ? 2 : 0) + (bassA && bassB && self.pace.match == nil ? 3 : 0)
            case .ambient: 10
            }
            p.way = way + FlowComposer.liking(taste.character, blend)

            // The two together, step by step.
            var bass = 0.0, middle = 0.0, drums = 0.0, voices = 0.0, swallowed = 0.0
            var loud = [Double](repeating: 0, count: shape.count)
            for k in 0..<shape.count {
                let beat = (Double(k) + 0.5) / Double(FlowComposer.steps) - Double(FlowComposer.before)
                let i = start + Int(beat.rounded(.down)), j = beat < 0 ? -1 : enters ? max(0, inB(beat)) : inB(beat)
                let inA = (shape.a[k * 3], shape.a[k * 3 + 1], shape.a[k * 3 + 2]), ofB = (shape.b[k * 3], shape.b[k * 3 + 1], shape.b[k * 3 + 2])
                let a0 = toneA(i, 0) * inA.0, a1 = toneA(i, 1) * inA.1, a2 = toneA(i, 2) * inA.2
                let b0 = j < 0 ? 0 : toneB(j, 0) * ofB.0, b1 = j < 0 ? 0 : toneB(j, 1) * ofB.1, b2 = j < 0 ? 0 : toneB(j, 2) * ofB.2
                loud[k] = a0 + a1 + a2 + b0 + b1 + b2
                if beat < 0 || beat >= Double(n) { continue }
                bass += Self.clash(a0, b0, 0) * step
                middle += Self.clash(a1, b1, 1) * step
                if !matched {
                    let hitA = !knownA ? 0.4 : songA.hasDrums(i) ? 1 : 0
                    let hitB = songB.map { $0.hasDrums(j) ? 1 : 0 } ?? 0.4
                    drums += hitA * hitB * min(0.6 * inA.0 + 0.4 * inA.2, 0.6 * ofB.0 + 0.4 * ofB.2).squareRoot() * step
                }
                let heardA = inA.1.squareRoot(), heardB = ofB.1.squareRoot()
                // Without lyrics nobody knows: a full middle may well be a voice.
                let singsA: Double = a.sung != nil ? songA.isSung(i) ? 1 : 0 : a1 > 0.1 ? 0.35 : 0
                let singsB: Double = if b.sung != nil, let songB { songB.isSung(j) ? 1 : 0 } else { b1 > 0.1 ? 0.35 : 0 }
                voices += singsA * singsB * min(heardA, heardB) * step
                if singsA == 1, heardA < 0.45 { swallowed += step }
                if singsB == 1, heardB < 0.55 { swallowed += 1.3 * step }
            }
            let protect = taste.protectVocals ? 1.0 : 0.4
            // Long side by side, unless they belong together.
            p.together = -r(bass * (matched ? 1.0 : 1.5)) - r(middle * (harmony > 0 ? 0.35 : harmony == 0 ? 0.7 : 1.8)) - r(min(14, drums * 2.6))
            p.singing = -r(voices * 3.2 * protect) - r(swallowed * 1.4 * protect)

            // The loudness runs from this song's to the next one's: no hole, no swell, no jump.
            let usualA = max(levelA, Self.usual(toneA, start - 32, start)), usualB = max(levelB, Self.usual(toneB, endB, endB + 16))
            var (hole, swell, jump, low) = Self.course(loud, n, period, usualA, usualB)
            let ease = taste.evenLoudness && swell > 0.5 ? 1 - pow(10, -min(3, swell) / 20) : 0
            if ease > 0 { swell = max(0, swell - 3) }
            hole = max(0, hole - 2)
            jump = max(0, jump - 8)
            low = max(0, min(12, min(usualA, usualB) - 5 - low))
            p.loudness = -r(hole * 1.5) - r(max(0, swell - 1.5) * 2) - r(jump * 0.7) - r(low * 1.2) - r(max(0, min(10, levelA - levelB - 7)) * 0.7)

            // As long as the songs carry it.
            let target = switch taste.length {
            case .short: 3.0
            case .medium: 7.0
            case .long: 14.0
            case .automatic:
                switch blend {
                case .separation: 2.2
                case .invisible: 3.2
                case .rhythm: 6.5
                case .harmonic, .ambient: 14.0
                case .layered: 11.0
                case .outro: 9.0
                case .silk: alike ? 8.0 : 6.0
                default: 7.0
                }
            }
            p.length = -r(abs(log2(seconds / target)) * (taste.length == .automatic ? 2 : 4))

            // Where the songs are left and come in: on phrases, not in the middle of a line, little of them lost.
            if (barsA && gridA.barSure == nil) || (gridA.barSure ?? 0) >= 0.5 {
                let handed = start + r(shape.score.bass.at * Double(n))
                if songA.isPhrase(end) || songA.isPhrase(handed) { p.leaving += 2 }
                if songA.isLongPhrase(end) || songA.isLongPhrase(handed) { p.leaving += 1 }
            }
            if a.sung != nil, songA.isSung(end - 1), songA.isSung(end + 1) { p.leaving -= r(4 * protect) }
            if leave != nil {
                // The listener wants to leave it at the place: what is left of it isn't lost.
            } else if knownA {
                p.leaving -= r(Double(songA.loud(end, last)) * period / 4) + r(max(0, Double(last - end) * period) / (taste.naturalOutros ? 9 : 16))
            } else {
                p.leaving -= r(Double(last - end) * period / 3)
            }
            if let songB, entry > firstB {
                let skipped = entry - firstB, heard = songB.level(firstB, entry)
                p.coming -= 1 + skipped * heard / 160 + (heard > 25 ? skipped * (heard - 25) / 40 : 0)
            }
            if let songB, !enters, songB.isSungBefore(entry) { p.coming -= 8 }

            // How sure what this rests on is.
            if matched, let gridB {
                // One beat for both is what makes two songs one.
                p.trust += bent <= 20 ? 4 : 3
                p.trust -= r(Double(bent) / 14)
                p.trust -= r(max(0, 0.6 - min(gridA.confidence, gridB.confidence)) * 10)
                if blend == .rhythm || blend == .layered, min(gridA.barSure ?? 0.5, gridB.barSure ?? 0.5) < 0.5 { p.trust -= 2 }
            }
            if !knownA || songB == nil, seconds > 6 { p.trust -= 3 }
            return (p, ease)
        }

        /// How much two songs get in each other's way in a band, 0...1: both there, about as loud.
        private static func clash(_ a: Double, _ b: Double, _ band: Int) -> Double {
            2 * min(a, b) / (a + b + 1e-9) * min(1, (a + b) / FlowChooser.Side.typical(band))
        }

        /// The top's share of the sound.
        private static func brightness(_ tone: (Int, Int) -> Double, _ from: Int, _ to: Int) -> Double {
            var top = 0.0, all = 0.0
            for i in from..<max(from, to) {
                top += tone(i, 2)
                all += tone(i, 0) + tone(i, 1) + tone(i, 2)
            }
            return all > 0 ? top / all : 0
        }

        /// Over a second each (dB): the deepest fall under and the highest rise over the line from this song's loudness to
        /// the next one's, the biggest step up, and the quietest there is.
        private static func course(_ loud: [Double], _ n: Int, _ period: Double, _ levelA: Double, _ levelB: Double)
            -> (hole: Double, swell: Double, jump: Double, low: Double) {
            let window = max(1, Int((Double(steps) / period).rounded()))
            var hole = 0.0, swell = 0.0, jump = 0.0, low = 0.0, sum = 0.0
            var levels = [Double](repeating: 0, count: loud.count)
            for k in loud.indices {
                sum += loud[k]
                if k >= window { sum -= loud[k - window] }
                levels[k] = db(sum / Double(min(k + 1, window)))
                if k < window - 1 { continue }
                let p = max(0, min(1, ((Double(k + 1) - Double(window) / 2) / Double(steps) - Double(before)) / Double(max(1, n))))
                let line = levelA + (levelB - levelA) * p
                if p < 1 {
                    hole = max(hole, line - levels[k])
                    swell = max(swell, levels[k] - max(line, max(levelA, levelB)))
                }
                if k >= 2 * window { jump = max(jump, levels[k] - levels[k - window]) }
                low = min(low, levels[k])
            }
            return (hole, swell, jump, low)
        }

        private func plan(_ c: Candidate) -> FlowPlan {
            // Moved in the editor: as far as the song (and what was measured of it) allows.
            let start = choice.outShift == 0 ? c.start : max(0, min(last - c.beats, c.start + choice.outShift))
            let shift = Double(choice.inShift)
            let inStart: TimeInterval = if let into = pin?.into {
                into
            } else if let heardB {
                c.entry == firstB && gridB == nil ? b.lead + shift * heardB.period : heardB.time(ofBeat: max(0, c.entry + choice.inShift))
            } else {
                b.lead + shift * gridA.period
            }
            let outStart = pin?.out ?? gridA.time(ofBeat: start)
            let outEnd = leave == nil ? gridA.time(ofBeat: start + c.beats) : outStart + Double(c.beats) * gridA.period
            // (what the parts of the editor show for a way that isn't made of them: an even fade)
            var plan = FlowPlan(style: c.matched ? .blend : .fade, outStart: outStart, outEnd: min(outEnd, aEnd),
                                inStart: max(0, inStart), rate: c.matched ? pace.match ?? 1 : 1, beat: gridA.period, beats: c.beats, mix: TransitionMix(volume: .even))
            plan.score = withBass(c)
            plan.why = explain(c)
            plan.reasons = reasons(c)
            return plan.at(pace)
        }

        /// The bass changes hands where the songs have it: a way's own place is kept unless one of them has none to give there.
        /// This song keeps its bass until the next one carries it, or gives it up sooner when it has run out of it. Moved by
        /// whole beats, and handed over quicker where the time is short; never by more than it is worth, nor to where a beat would
        /// lose more of it than at the way's own place. Where someone put the songs themself, it stays as they heard it.
        private func withBass(_ c: Candidate) -> FlowScore {
            let score = c.score, n = c.beats
            guard effects, knownA, songB != nil, taste.bassHandover, taste.intensity >= 20, leave == nil, !enters,
                  choice.outShift == 0, choice.inShift == 0 else { return score }
            let pace = beatsOfB(c.matched)
            // What a song usually has around there. The quieter bass of the two is all there needs to be (3 dB under it is as
            // good): between two basses the louder one isn't missed while the other plays.
            func has(_ tone: (Int, Int) -> Double, _ from: Int, _ to: Int) -> Double { Self.usual({ $1 == 0 ? tone($0, 0) : 0 }, from, to) }
            let usual = min(has(toneA, c.start - 32, c.start + n), has({ toneB($0, $1) }, c.entry, c.entry + Int((Double(n) * pace).rounded(.down)) + 32))
            let full = max(FlowChooser.Side.typical(0) * 0.1, pow(10, usual / 10)) / 2
            // How much of that both have around each beat (three beats: a kick isn't on every one), 0…1.
            var a = [Double](repeating: 0, count: n), b = a
            for i in 0..<n {
                for near in (i - 1)...(i + 1) {
                    a[i] += toneA(c.start + near, 0) / 3
                    b[i] += toneB(c.entry + max(0, Int(((Double(near) + 0.5) * pace).rounded(.down))), 0) / 3
                }
                (a[i], b[i]) = (min(1, a[i] / full), min(1, b[i] / full))
            }
            // Both have it all along: nothing to go after.
            if (0..<n).allSatisfy({ min(a[$0], b[$0]) >= 0.5 }) { return score }
            // How loud the rest of both is meanwhile: a bass left alone loses some of itself to the shelf over it (`FlowShaper`).
            var even = score
            (even.ease, even.settle, even.rise) = (0, 1, 1)
            let parts = 4
            func at(_ k: Int) -> Double { (Double(k) + 0.5) / Double(parts) / Double(n) }
            let restA = (0..<(n * parts)).map { even.levelA(1, at($0)) }, restB = (0..<(n * parts)).map { even.levelB(1, at($0)) }
            func heard(_ bass: Double, _ rest: Double) -> Double {
                if bass <= 0.01 { return 0 }
                let gain = max(bass, rest), low = Float(bass / max(1e-3, gain)), high = Float(rest / max(1e-3, gain))
                return gain * gain * FlowShaper.power(FlowTone(bass: low, lowMid: high, mid: high, presence: high, air: high), at: 80)
            }
            // How much of the bass that could be heard is missing (dB), past what an even handover costs: over all beats, and
            // in the worst of them.
            func missing(_ turn: FlowTurn) -> (all: Double, worst: Double) {
                var moved = even
                moved.bass = turn
                var all = 0.0, worst = 0.0
                for i in 0..<n {
                    let had = max(a[i], b[i])
                    if had < 0.2 { continue }
                    var sum = 0.0
                    for k in (i * parts)..<((i + 1) * parts) {
                        let left = a[i] * heard(moved.levelA(0, at(k)), restA[k]) + b[i] * heard(moved.levelB(0, at(k)), restB[k])
                        sum += max(0, min(12, Self.db(had) - Self.db(left) - 2)) / Double(parts)
                    }
                    all += sum
                    worst = max(worst, sum)
                }
                return (all, worst)
            }
            let own = score.bass, kept = missing(own)
            var best = own, least = kept.all - 2
            let quick = min(own.width, 1 / Double(n)), end = FlowComposer.diesAway(score.room, Double(n) * gridA.period)
            for hasty in 0..<(quick < own.width ? 2 : 1) {
                for beat in stride(from: 1, to: n, by: 1) {
                    let turn = FlowTurn(Double(beat) / Double(n), hasty == 0 ? own.width : quick).within(gap: score.gap, end: end)
                    let lost = missing(turn)
                    if lost.worst > kept.worst + 1 { continue }
                    let cost = lost.all + abs(turn.at - own.at) * Double(n) * 0.5 + (n >= 8 && beat % 4 != 0 ? 1 : 0) + Double(hasty) * 0.5
                    if cost < least - 1e-6 { (least, best) = (cost, turn) }
                }
            }
            var moved = score
            moved.bass = best
            return moved
        }

        /// What the points were made of, for the log.
        private func explain(_ c: Candidate) -> String {
            func signed(_ x: Int) -> String { x > 0 ? "+\(x)" : "\(x)" }
            let p = c.points, tenths = Int((Double(c.beats) * gridA.period * 10).rounded())
            let beat = c.matched ? " on beat x\(String(format: "%.3f", pace.match ?? 1))" : ""
            return "\(c.blend.rawValue) \(c.beats) (\(tenths / 10).\(tenths % 10) s)\(beat) at beat \(c.start), in at \(c.entry): "
                + "way \(signed(p.way)), together \(signed(p.together)), voices \(signed(p.singing)), loudness \(signed(p.loudness)), "
                + "length \(signed(p.length)), leaving \(signed(p.leaving)), entry \(signed(p.coming)), sure \(signed(p.trust)) = \(p.total)"
        }

        private func reasons(_ c: Candidate) -> [FlowReason] {
            var reasons: [FlowReason] = []
            let end = c.start + c.beats, calm = isCalm(c.start, c.beats, c.entry, c.matched)
            if kept != nil { reasons.append(.kept) }
            if !knownA || songB == nil { reasons.append(.notMeasured) }
            if calm { reasons.append(.calm) }
            if knownA, songA.level(c.start, end) < 50 { reasons.append(.quietEnding) }
            if c.blend == .vocal { reasons.append(.voices) }
            if c.blend == .bridge { reasons.append(.levelsApart) }
            if c.matched {
                if !pace.isFree { reasons.append(.sameBeat) }
            } else if barsA, gridB != nil, !calm {
                if pace.match == nil { reasons.append(.temposApart) }
            } else if knownA, songB != nil, !calm {
                reasons.append(.noBeat)
            }
            if harmony > 0 { reasons.append(.keysFit) }
            if harmony < 0 { reasons.append(.keysClash) }
            // Said only where the bass is handed over.
            if effects, FlowComposer.handsBassOver(c.blend, taste), knownA, let songB, Self.drums(songA, c.start, end) >= 40, Self.drums(songB, c.entry, c.entry + c.beats) >= 40 {
                reasons.append(.bothBass)
            }
            if let songB, songB.level(c.entry, c.entry + 8) < 55 { reasons.append(.quietStart) }
            if c.blend == .silk || c.blend == .invisible, c.points.alike, !reasons.contains(.temposApart) { reasons.append(.alike) }
            return Array(reasons.prefix(4))
        }
    }
}
