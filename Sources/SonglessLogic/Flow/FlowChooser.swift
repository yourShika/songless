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
        /// How far its filters close (`FlowPlan.depth`).
        var depth = 1.0
        /// Where in B it comes in (s), when that isn't its start and B has no beat to count by.
        var entryAt: TimeInterval?
        /// What its points are made of, for the log.
        var why: String?
        /// The next song comes in through a high-pass that opens (`opening`).
        var opens = false
    }

    /// What a way's points are made of: the way itself for these songs, the two together (drums, voices), a hole in the
    /// loudness, its length, where this song is left and where the next one comes in.
    private struct Parts {
        var way = 0, together = 0, hole = 0, length = 0, leaving = 0, entry = 0, turn = 0
    }

    /// How far the filters of a way may close: all the way, or less where the song would lose too much.
    private static let depths = [1, 0.7, 0.45]

    /// Ways whose filters take something away from this song before or while the next one comes.
    private static func filters(_ recipe: FlowRecipe) -> Bool { recipe == .wash || recipe == .lift || recipe == .dive || recipe == .sink }

    /// Ways the next song may come into through a high-pass that opens, while this one's low-pass closes: the two hand the
    /// bass over instead of running two bass lines side by side.
    private static func opening(_ recipe: FlowRecipe) -> Bool { recipe == .sink }

    /// The way's parts, the next song opening (`Choice.opens`) or not.
    static func mix(_ recipe: FlowRecipe, opens: Bool) -> TransitionMix {
        var mix = recipe.mix
        if opens, mix.filter == .lowPassOut { mix.filter = .lowPassOutHighPassIn }
        return mix
    }

    private static let ways: [(recipe: FlowRecipe, lengths: [Int])] = [
        (.blend, [16, 32]), (.drop, [8, 16, 32]), (.quick, [4, 8]), (.handover, [16, 32]), (.wash, [8, 16]), (.lift, [4]), (.dive, [4]), (.trail, [4]),
        (.sink, [8]), (.cut, [0]), (.playOut, [8, 16]),
    ]

    /// Bars A may be left earlier than its last one.
    private static let earlierBars = 16

    /// - Parameters:
    ///   - rate: how far B is bent to A's tempo; nil: too far apart (or no beat in B). What the listener set instead is in `pin`
    ///     alone: it doesn't change the way.
    ///   - beatsOfB: beats of B that go by on one of A's when matched (half and double time).
    ///   - beats: a length someone picked; 0: any.
    ///   - effects: filters can be played (otherwise only ways that need none).
    ///   - earliest: A's beat before which nothing may begin.
    ///   - recent: the ways Automatic played last, the latest last: one way doesn't come too often, and never three times in
    ///     a row.
    ///   - pin: places chosen in the songs: the only beats weighed there, and how long the transition may be. The music lost by
    ///     them isn't held against a way; the listener wants it so.
    ///   - onlyKept: nothing but the way kept for them.
    ///   - onBeat: B is on A's beat whatever way is taken: the listener wants it so.
    /// - Returns: nil when nothing fits (too little of A is left, or was measured).
    static func choose(a: FlowInfo, b: FlowInfo, gridA: BeatGrid, gridB: BeatGrid?, aEnd: TimeInterval, rate: Double?, beatsOfB: Double, beats: Int,
                       effects: Bool, earliest: Int?, recent: [FlowRecipe]? = nil, pin: FlowPin? = nil, onlyKept: Bool = false,
                       onBeat: Bool = false) -> Choice? {
        let leave = pin?.out.map { FlowPin.nearest(gridA, $0) }
        let enters = pin?.into != nil
        let kept = pin?.recipe
        let last = gridA.beat(atOrBefore: aEnd - 0.05)
        // B's start as measured, also where its beat isn't sure: how loud it comes in counts all the same (its beats are then
        // only a measure of time).
        let heardB = gridB ?? (enters ? b.place : b.intro).flatMap { $0.energy.count >= 8 ? $0 : nil }
        let firstB: Int
        if let into = pin?.into {
            firstB = heardB.map { FlowPin.nearest($0, into) } ?? 0
        } else {
            firstB = gridB.map { $0.barStart(atOrAfter: max(0, $0.beat(atOrAfter: b.lead - 0.02))) }
                ?? heardB.map { max(0, $0.beat(atOrAfter: b.lead - 0.02)) } ?? 0
        }
        let songA = Side(gridA, sung: a.sung, other: a.intro, goesOn: leave != nil)
        let songB = heardB.map { Side($0, sung: b.sung, other: b.tail, goesOn: enters) }
        let drop = gridB.flatMap { FlowPlanner.dropStart($0, from: max(0, firstB)) }
        // Where B gets going after a quiet start nobody sings in: it may come in there.
        let wake = enters ? nil : songB?.wake(firstB)
        let harmony = Self.harmony(gridA.chroma, gridB?.chroma)
        // The same for these two songs every time, different for the next pair.
        let turn = Self.turn(gridA, gridB, aEnd: aEnd, pin: pin)
        let bent = rate.map { Int((abs($0 - 1) * 1000).rounded()) } ?? 0

        var mixed = [Double](repeating: 0, count: (16 + 1 + max(32, beats) + 8) * steps)
        var shapes: [ShapeKey: Shape] = [:]

        func points(_ recipe: FlowRecipe, _ start: Int, _ n: Int, _ entry: Int, _ shape: Shape, _ opens: Bool) -> (points: Int, parts: Parts) {
            let end = start + n
            let matched = recipe.isMatched || onBeat && songB != nil && recipe != .cut
            // B's beat while A is at beat i of the transition (side by side when they aren't matched).
            let step: Double = matched ? beatsOfB : heardB.map { gridA.period / $0.period } ?? 1
            func inB(_ i: Int) -> Int { entry + Int(Double(i) * step) }
            var points = 0

            // The two together.
            var drums = 0, voices = 0
            if let songB {
                for i in 0..<n {
                    let j = inB(i)
                    // The next song opening: its kick is held back over the first half.
                    if songA.hasDrums(start + i), songB.hasDrums(j) { drums += opens && i * 2 < n ? 1 : 2 }
                    if songA.isSung(start + i), songB.isSung(j) { voices += 1 }
                }
            }
            drums /= 2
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
            var parts = Parts()
            parts.way = points
            // Two drum tracks that aren't on one beat: a train wreck.
            if !matched { points -= min(10, drums) }
            points -= min(6, voices / 2)
            parts.together = points - parts.way

            // The loudness, as the two would sound together through their filters, against how loud A is before it begins:
            // no hole (one song gone, or filtered away, before the other is there).
            Self.mix(shape, start: start, songA, songB, inB, into: &mixed)
            let hole = Self.hole(mixed, shape, songA, start: start, period: gridA.period)
            points -= hole
            parts.hole = hole
            var before = points

            // Seconds: long ones tire, hurried ones stumble.
            let seconds = Double(n) * gridA.period
            if seconds > 20 { points -= 6 } else if seconds > 16 { points -= 1 }
            if n >= 8, seconds < 3 { points -= 2 }
            parts.length = points - before
            before = points

            // Where A is left: at the end of a phrase, where its ending begins, not in the middle of a line, and not with much
            // of it still to come.
            let leaves = recipe == .lift || recipe == .dive || recipe == .trail ? start : end
            if songA.isPhrase(leaves) { points += 2 }
            // And the end of a phrase of eight bars, where one was heard.
            if songA.isLongPhrase(leaves) { points += 1 }
            if songA.level(start - 8, start) - songA.level(start, start + 8) >= 25 { points += 2 }
            if songA.isSung(end - 1), songA.isSung(end + 1) { points -= recipe == .cut || recipe == .lift || recipe == .dive ? 3 : 2 }
            if leave == nil { points -= Int(Double(songA.loud(end, last)) * gridA.period / 5) }
            parts.leaving = points - before
            before = points
            // A line of B that would be skipped.
            if let songB, !enters, songB.isSungBefore(entry) { points -= 6 }
            // Its start skipped (FRAGE-01): by how much of it would be heard. An empty start (silence, a sound or two) costs
            // little, one with music in it a lot: only a song that really begins later is come into later.
            if let songB, entry > firstB {
                let skipped = entry - firstB, heard = songB.level(firstB, entry)
                points -= 1 + skipped * heard / 200 + (heard > Self.empty ? skipped * (heard - Self.empty) / 40 : 0)
            }
            parts.entry = points - before

            parts.turn = (turn >> (recipe.index * 2)) & 3
            return (points * 2 + parts.turn, parts)
        }

        var best: Choice?
        for (recipe, lengths) in ways {
            if let kept, recipe != kept { continue }
            if recipe.isMatched, rate == nil || songB == nil { continue }
            // The listener wants to hear the two on one beat: not a cut, unless that is the way kept.
            if recipe == .cut, onBeat, kept == nil { continue }
            if recipe == .drop, drop == nil, kept == nil { continue }
            let needsEffects: Set<FlowRecipe> = [.wash, .lift, .dive, .trail, .sink]
            if !effects, needsEffects.contains(recipe) { continue }
            let short: Set<FlowRecipe> = [.cut, .lift, .dive, .trail, .quick]
            var counts = beats > 0 && recipe != .cut ? [beats] : lengths
            if let pin, recipe != .cut {
                let room = pin.room(aEnd: aEnd, period: gridA.period, rate: recipe.isMatched ? rate ?? 1 : 1, inAt: heardB?.time(ofBeat: firstB) ?? b.lead)
                counts = beats > 0 ? [min(beats, room)] : lengths[0] <= room ? lengths.filter { $0 <= room } : [room]
            }
            for n in counts {
                if kept == nil, beats > 0, beats != 4, short.contains(recipe) { continue }
                var lead: Int
                switch recipe {
                case .lift, .dive: lead = gridA.period < 0.5 && (turn >> 24) & 1 == 1 ? 16 : 8
                case .sink: lead = 8
                case .trail: lead = 1
                default: lead = 0
                }
                // Not from before A's start.
                if let pin, let out = pin.out { lead = min(lead, max(0, Int(((out - pin.startA) / gridA.period + 0.001).rounded(.down)))) }
                var before = firstB
                if recipe == .drop, let drop { before = drop - Int(Double(n) * beatsOfB) }
                if enters {
                    // The drop has to fall on the end from where B comes in.
                    if recipe == .drop, kept == nil, abs(before - firstB) > 1 { continue }
                    before = firstB
                }
                if before < firstB {
                    if kept == nil { continue }
                    before = firstB
                }
                var entries = [before]
                if recipe != .drop, let wake { entries.append(wake) }
                // Opening the next song only where it keeps two kicks apart (it takes away from its start): as good, it stays
                // closed (weighed first).
                for depth in effects && Self.filters(recipe) ? Self.depths : [1.0] {
                for opens in effects && Self.opening(recipe) && songB != nil ? [false, true] : [false] {
                    let key = ShapeKey(recipe: recipe, n: n, lead: lead, depth: depth, opens: opens)
                    let shape = shapes[key] ?? Shape(recipe, n: n, lead: lead, depth: depth, effects: effects, opens: opens)
                    shapes[key] = shape
                    for entry in entries {
                        // Coming in later, the next song would run out in the transition.
                        if let runsOut = pin?.lastB, entry > firstB, let heardB,
                           heardB.time(ofBeat: entry) + Double(n) * gridA.period * (pin?.pace ?? (recipe.isMatched ? rate ?? 1 : 1)) > runsOut { continue }
                        let latest = leave ?? gridA.barStart(atOrBefore: last - max(n, 1))
                        for bar in 0...(leave == nil ? earlierBars : 0) {
                            let start = latest - bar * 4
                            if leave == nil {
                                if start - lead < 4 { break }
                                if let earliest, start - lead < earliest { break }
                            }
                            let weighed = points(recipe, start, n, entry, shape, opens)
                            // A filter closed all the way sounds as it is meant; less only where that loses too much.
                            let variety = Self.variety(recipe, recent)
                            let points = weighed.points + (depth == 1 ? 1 : 0) + variety
                            // The later one when two are as good: more of the song.
                            if best.map({ points > $0.points }) ?? true {
                                best = Choice(recipe: recipe, start: start, beats: n, lead: lead, entryB: entry, points: points, depth: depth,
                                              entryAt: gridB == nil && entry > firstB ? heardB?.time(ofBeat: entry) : nil,
                                              why: Self.explain(recipe, n, depth, opens, start, entry, weighed.parts, variety, points), opens: opens)
                            }
                        }
                    }
                }
                }
            }
        }
        // The way kept can't be made here (no common beat, no filters): Flow picks another.
        if best == nil, kept != nil, !onlyKept, var pin {
            pin.recipe = nil
            return choose(a: a, b: b, gridA: gridA, gridB: gridB, aEnd: aEnd, rate: rate, beatsOfB: beatsOfB, beats: beats, effects: effects,
                          earliest: earliest, recent: recent, pin: pin, onBeat: onBeat)
        }
        return best
    }

    /// How loud a start may be (percent of the song's loud part) and still count as empty.
    private static let empty = 25

    /// Points off for a way heard lately: the last one again, and a way that would have more than a third of the last ones.
    /// Three times in a row only when there is nothing else.
    static func variety(_ recipe: FlowRecipe, _ recent: [FlowRecipe]?) -> Int {
        guard let recent, !recent.isEmpty else { return 0 }
        let n = min(recent.count, FlowVariety.remembered)
        if n >= 2, recent[recent.count - 1] == recipe, recent[recent.count - 2] == recipe { return -1000 }
        var points = recent[recent.count - 1] == recipe ? -6 : 0
        if n >= 5 {
            let count = recent[(recent.count - n)...].filter { $0 == recipe }.count
            let share = (count + 1) * 100 / (n + 1)
            if share > 30 { points -= (share - 30) / 2 }
        }
        return points
    }

    /// For the log: the way, and what its points are made of.
    private static func explain(_ recipe: FlowRecipe, _ n: Int, _ depth: Double, _ opens: Bool, _ start: Int, _ entry: Int, _ p: Parts, _ variety: Int,
                                _ points: Int) -> String {
        func signed(_ x: Int) -> String { x > 0 ? "+\(x)" : "\(x)" }
        // As C#'s "0.##": at most two decimals, none that are zero.
        var filter = ""
        if depth < 1 {
            var d = String(Int((depth * 100).rounded()))
            while d.count < 3 { d = "0" + d }
            var text = String(d.dropLast(2)) + "." + String(d.suffix(2))
            while text.hasSuffix("0") { text.removeLast() }
            if text.hasSuffix(".") { text.removeLast() }
            filter = " (filter \(text))"
        }
        if opens { filter += " (next opens)" }
        return "\(recipe.rawValue) \(n)\(filter) at beat \(start), in at \(entry): way \(signed(p.way)), together \(signed(p.together)), "
            + "hole \(signed(-p.hole)), length \(signed(p.length)), leaving \(signed(p.leaving)), entry \(signed(p.entry)) (×2), turn \(p.turn), "
            + "variety \(signed(variety)) = \(points)"
    }

    // MARK: Listening ahead: how the two would sound together

    /// Steps per beat the sound of a transition is followed by.
    private static let steps = 2

    /// How much the ear makes of the power of bass, middle and top: fitted to how loud (K weighted, as loudness is
    /// measured) real songs are through Flow's filters.
    fileprivate static let ear = [0.55, 1, 3.1]

    private struct ShapeKey: Hashable {
        var recipe: FlowRecipe, n: Int, lead: Int, depth: Double, opens: Bool
    }

    /// What a way does to the two songs, step by step from `from` beats before it begins to some beats after it: their
    /// volumes, how much of their bass, middle and top passes their filters, and A's echo.
    private struct Shape {
        var from = 0, count = 0
        var gainA: [Float] = [], gainB: [Float] = [], dryA: [Float] = [], sendA: [Float] = [], feedbackA: [Float] = [], delayA: [Float] = []
        /// Per step three values: bass, middle, top.
        var passA: [Float] = [], passB: [Float] = []

        init(_ recipe: FlowRecipe, n: Int, lead: Int, depth: Double, effects: Bool, opens: Bool = false) {
            let mix = effects ? FlowChooser.mix(recipe, opens: opens) : recipe.mix.volumeOnly
            from = lead + 1
            count = (from + max(n, 0) + 8) * FlowChooser.steps
            gainA = [Float](repeating: 0, count: count)
            gainB = gainA; dryA = gainA; sendA = gainA; feedbackA = gainA; delayA = gainA
            passA = [Float](repeating: 0, count: count * 3)
            passB = passA
            for k in 0..<count {
                let sp = (Double(k) + 0.5) / Double(FlowChooser.steps) - Double(from)
                var a = FlowFX.neutral, b = FlowFX.neutral
                if sp < 0 {
                    if lead > 0, sp > -Double(lead) {
                        a = mix.layers(beatsIn: sp, of: Double(max(1, n)), beat: 0.5, lead: Double(lead), depth: depth).fx.a
                        a.gain = 1
                    }
                    b.gain = 0
                } else if sp < Double(n), recipe != .cut {
                    (a, b) = mix.layers(beatsIn: sp, of: Double(n), beat: 0.5, lead: Double(lead), depth: depth).fx
                } else {
                    a.gain = 0
                }
                gainA[k] = a.gain; gainB[k] = b.gain; dryA[k] = a.dry
                sendA[k] = a.echoSend; feedbackA[k] = min(0.85, a.echoFeedback); delayA[k] = a.echoDelay / 0.5
                for band in 0..<3 {
                    passA[k * 3 + band] = Float(FlowChooser.pass(a, band))
                    passB[k * 3 + band] = Float(FlowChooser.pass(b, band))
                }
            }
        }
    }

    /// How much of a band's power (bass to 150 Hz, middle to 2 kHz, top) passes a song's filters (two stages each, as the
    /// tap runs them).
    static func pass(_ fx: FlowFX, _ band: Int) -> Double {
        let (low, high): (Double, Double) = band == 0 ? (40, 150) : band == 1 ? (150, 2000) : (2000, 12000)
        let hp = fx.highPass >= 20, lp = fx.lowPass >= 20 && fx.lowPass <= 19000
        if !hp, !lp { return 1 }
        var sum = 0.0
        let points = 6
        for i in 0..<points {
            let f = low * pow(high / low, (Double(i) + 0.5) / Double(points))
            var t = 1.0
            if hp { let x = 1 + pow(Double(fx.highPass) / f, 4); t /= x * x }
            if lp { let x = 1 + pow(f / Double(fx.lowPass), 4); t /= x * x }
            sum += t
        }
        return sum / Double(points)
    }

    /// How loud the two are together at each step of `shape` (power, 1 = the loud part of a song), beginning on A's beat
    /// `start`; B's beat at A's beat i of it is `inB(i)`.
    private static func mix(_ shape: Shape, start: Int, _ a: Side, _ b: Side?, _ inB: (Int) -> Int, into: inout [Double]) {
        var echo = 0.0
        for k in 0..<shape.count {
            let beat = Double(k) / Double(steps) - Double(shape.from)
            let i = Int(beat.rounded(.down))
            var wetA = 0.0, heardB = 0.0
            for band in 0..<3 {
                wetA += a.tone(start + i, band) * Double(shape.passA[k * 3 + band])
                heardB += (b.map { $0.tone(i < 0 ? -1 : inB(i), band, hold: true) } ?? Side.typical(band)) * Double(shape.passB[k * 3 + band])
            }
            // The echo: what goes in, and what of it comes back each repeat (a step against the repeat time).
            if shape.sendA[k] > 0 || echo > 1e-6 {
                let f = shape.feedbackA[k]
                let keep = shape.delayA[k] > 0 ? pow(Double(f * f), 1.0 / Double(steps) / Double(shape.delayA[k])) : 0
                echo = echo * keep + Double(shape.sendA[k] * shape.sendA[k]) * wetA * (1 - keep) / max(0.05, Double(1 - f * f))
            }
            let ga = Double(shape.gainA[k]), gb = Double(shape.gainB[k]), dry = Double(shape.dryA[k])
            into[k] = ga * ga * (dry * dry * wetA + echo) + gb * gb * heardB
        }
    }

    /// Points off for a hole: how far the two together fall below how loud A was before it began (dB, as heard over a
    /// second). Up to 3 dB is the music; from 10 on it is a hole.
    private static func hole(_ mixed: [Double], _ shape: Shape, _ a: Side, start: Int, period: Double) -> Int {
        // A as it was: the loudness of its beats over the 12 s before (the louder of each two thirds).
        let span = Int((12 / period).rounded(.up))
        var levels: [Double] = []
        let most = min(span + 1, 96)
        var i = start - shape.from - span
        while i <= start - shape.from, levels.count < most {
            if i >= 0 || a.goesOn { levels.append(a.tone(i, 0) + a.tone(i, 1) + a.tone(i, 2)) }
            i += 1
        }
        guard levels.count >= 4 else { return 0 }
        levels.sort()
        let was = levels[levels.count * 6 / 10]
        guard was > 1e-6 else { return 0 }
        // The quietest second from just before A's filter begins to two seconds after it is over.
        let window = max(1, Int((Double(steps) / period).rounded()))
        var sum = 0.0, lowest = Double.greatestFiniteMagnitude
        let last = min(shape.count, shape.count - (8 - Int((2 / period).rounded(.up))) * steps)
        var k = 0
        while k < last {
            sum += mixed[k]
            if k >= window { sum -= mixed[k - window] }
            if k >= window - 1 { lowest = min(lowest, sum / Double(window)) }
            k += 1
        }
        let dip = -10 * log10(max(1e-6, lowest) / was)
        if dip <= 3 { return 0 }
        return Int((dip - 3) * 1.2) + (dip > 10 ? 8 : 0) + (dip > 16 ? 12 : 0)
    }

    /// How well the notes of two songs go together: 1 well, -1 not, 0 in between or not known. The notes alike, and their
    /// keys near on the circle of fifths (`camelot`): where the notes don't say, the keys do; notes alike in keys far apart
    /// aren't taken for well.
    static func harmony(_ a: Data?, _ b: Data?) -> Int {
        let alike = Self.alike(a, b)
        guard let ka = key(a), let kb = key(b) else { return alike }
        let steps = camelot(ka, kb)
        if alike == 0 { return steps <= 1 ? 1 : steps >= 4 ? -1 : 0 }
        return alike == 1 && steps >= 3 ? 0 : alike
    }

    // Krumhansl's key profiles: how much each note belongs to a major and a minor key on C.
    private static let majorKey = [6.35, 2.23, 3.48, 2.33, 4.38, 4.09, 2.52, 5.19, 2.39, 3.66, 2.29, 2.88]
    private static let minorKey = [6.33, 2.68, 3.52, 5.38, 2.60, 3.53, 2.54, 4.75, 3.98, 2.69, 3.34, 3.17]

    /// The key the notes are most like: its root (0 = C) and whether it is minor; nil without notes.
    static func key(_ chroma: Data?) -> (root: Int, minor: Bool)? {
        guard let chroma, chroma.count == 12 else { return nil }
        let c = chroma.map { Double($0) }
        var mean = 0.0, spread = 0.0
        for i in 0..<12 { mean += c[i] }
        mean /= 12
        for i in 0..<12 { spread += (c[i] - mean) * (c[i] - mean) }
        guard spread > 0 else { return nil }
        var key: (root: Int, minor: Bool)?
        var best = -Double.infinity
        for minor in [false, true] {
            let profile = minor ? minorKey : majorKey
            var pm = 0.0, pp = 0.0
            for i in 0..<12 { pm += profile[i] }
            pm /= 12
            for i in 0..<12 { pp += (profile[i] - pm) * (profile[i] - pm) }
            for root in 0..<12 {
                var cov = 0.0
                for i in 0..<12 { cov += (profile[(i - root + 12) % 12] - pm) * (c[i] - mean) }
                let r = cov / (pp * spread).squareRoot()
                if r > best { (best, key) = (r, (root, minor)) }
            }
        }
        return key
    }

    /// How far two keys are on the circle of fifths (a minor key where its relative major is): 0 the same, 1 a neighbour
    /// (they go together), up to 6.
    static func camelot(_ a: (root: Int, minor: Bool), _ b: (root: Int, minor: Bool)) -> Int {
        func place(_ k: (root: Int, minor: Bool)) -> Int { (k.minor ? (k.root + 3) % 12 : k.root) * 7 % 12 }
        let d = abs(place(a) - place(b))
        return min(d, 12 - d)
    }

    /// How alike the notes of two songs are: 1, -1, 0 in between or not known.
    private static func alike(_ a: Data?, _ b: Data?) -> Int {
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

    /// A number from the two songs' measurements, for ways that are about as good to take turns. `pin`: moved by a hair, or a
    /// little longer, two songs with a place still go the same way: neither where A ends nor where B's beats begin counts then.
    private static func turn(_ a: BeatGrid, _ b: BeatGrid?, aEnd: TimeInterval, pin: FlowPin?) -> Int {
        var x: UInt32 = 2_166_136_261
        for value in [a.bpm, pin?.out == nil ? aEnd : 0, b?.bpm ?? 0, pin == nil ? b?.firstBeat ?? 0 : 0] {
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

    /// One song's measured piece, as percentages of how loud it usually is (`FlowComposer` listens with it too).
    struct Side {
        private let levels: [Int], bass: [Int]
        private var sung: [Bool]
        private var firstSung = Int.max
        private var phrase: Int?
        private var longPhrase: Int?

        /// Per beat the power of its bass, middle and top as the ear weighs them, against the loud part of the song (where
        /// both of its measured pieces count: a quiet start is quiet, not the measure).
        private let tones: [Float]

        /// The song goes on before and after what was measured, around a place chosen in its middle: as its first beat, and as
        /// its last bars. Else there is nothing.
        let goesOn: Bool

        init(_ grid: BeatGrid, sung lines: [SungLine]?, other: BeatGrid?, goesOn: Bool = false) {
            self.goesOn = goesOn
            let count = grid.energy.count
            tones = Self.measure(grid, other)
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
            // The beat a phrase of eight bars starts on (0...31): of every second phrase of four bars, the half where the
            // music changes more, by a quarter at least; nil when it isn't heard.
            if let phrase {
                var even = 0, odd = 0
                for i in stride(from: phrase % 16, to: count, by: 16) {
                    if (i - phrase % 16) / 16 % 2 == 0 { even += section(i) } else { odd += section(i) }
                }
                if even > 0, even * 4 >= odd * 5 { longPhrase = phrase % 16 } else if odd > 0, odd * 4 >= even * 5 { longPhrase = phrase % 16 + 16 }
            }
        }

        /// Bass, middle and top of a song nothing is known of (power, weighed by the ear).
        static func typical(_ band: Int) -> Double {
            (band == 0 ? 0.75 * FlowChooser.ear[0] : band == 1 ? 0.2 * FlowChooser.ear[1] : 0.05 * FlowChooser.ear[2]) / 0.7675
        }

        private static func measure(_ grid: BeatGrid, _ other: BeatGrid?) -> [Float] {
            func banded(_ g: BeatGrid) -> Bool { (g.bands?.count ?? 0) >= g.energy.count * 3 }
            func fill(_ g: BeatGrid, _ banded: Bool) -> [Float] {
                var into = [Float](repeating: 0, count: g.energy.count * 3)
                let bands = g.bands.map { [UInt8]($0) } ?? []
                for i in 0..<g.energy.count {
                    if banded {
                        for band in 0..<3 {
                            let rms = Double(bands[i * 3 + band]) / 255 * (Double(bands[i * 3 + band]) / 255)
                            into[i * 3 + band] = Float(rms * rms * FlowChooser.ear[band])
                        }
                    } else {
                        let power = Double(g.energy[i]) * Double(g.energy[i])
                        for band in 0..<3 { into[i * 3 + band] = Float(power * typical(band)) }
                    }
                }
                return into
            }
            let isBanded = banded(grid)
            var tone = fill(grid, isBanded)
            var all: [Float] = []
            all.reserveCapacity(grid.energy.count * 2)
            for i in 0..<grid.energy.count { all.append(tone[i * 3] + tone[i * 3 + 1] + tone[i * 3 + 2]) }
            if let other, banded(other) == isBanded, !other.energy.isEmpty {
                let more = fill(other, isBanded)
                for i in 0..<other.energy.count { all.append(more[i * 3] + more[i * 3 + 1] + more[i * 3 + 2]) }
            }
            all.sort()
            let loud = all.isEmpty ? 0 : all[all.count * 3 / 4]
            for i in 0..<tone.count { tone[i] = loud > 0 ? min(4, tone[i] / loud) : 0 }
            return tone
        }

        /// One band of a beat (power against the loud part of the song): 0 outside what was measured, or with `hold` after
        /// it, as the last bars were.
        func tone(_ beat: Int, _ band: Int, hold: Bool = false) -> Double {
            let count = tones.count / 3
            let beat = goesOn ? max(0, beat) : beat, hold = hold || goesOn
            if beat < 0 || count == 0 { return 0 }
            if beat < count { return Double(tones[beat * 3 + band]) }
            if !hold { return 0 }
            var sum = 0.0
            let from = max(0, count - 8)
            for i in from..<count { sum += Double(tones[i * 3 + band]) }
            return sum / Double(count - from)
        }

        /// Each beat against the loud part of the song (the beat louder than three quarters of them).
        private static func percent(_ values: [Float]) -> [Int] {
            guard !values.isEmpty else { return [] }
            let loud = values.sorted()[values.count * 3 / 4]
            return values.map { loud > 0 ? Int(min(200, $0 / loud * 100)) : 0 }
        }

        private func mean(_ x: [Int], _ from: Int, _ to: Int) -> Int {
            if goesOn, !x.isEmpty, to > from, from < 0 || to > x.count {
                let after = mean(x, max(0, x.count - 8), x.count)
                var all = 0
                for i in from..<to { all += i < 0 ? x[0] : i < x.count ? x[i] : after }
                return all / (to - from)
            }
            let from = max(0, from), to = min(x.count, to)
            guard to > from else { return 0 }
            var sum = 0
            for i in from..<to { sum += x[i] }
            return sum / (to - from)
        }

        func level(_ from: Int, _ to: Int) -> Int { mean(levels, from, to) }

        /// Drums (or a bass line): the bass of this bar is at least half as loud as usual.
        func hasDrums(_ beat: Int) -> Bool { mean(bass, beat - 1, beat + 3) >= 45 && mean(levels, beat - 1, beat + 3) >= 35 }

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
            guard goesOn || (from >= 0 && to <= levels.count) else { return false }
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
                let before = mean(x, beat - 8, beat), after = mean(x, beat, beat + 8), most = max(before, after)
                return most < 20 ? 0 : abs(after - before) * 100 / most
            }
            return max(change(levels), change(bass))
        }

        func isPhrase(_ beat: Int) -> Bool {
            guard let phrase else { return false }
            return ((beat - phrase) % 16 + 16) % 16 == 0
        }

        func isLongPhrase(_ beat: Int) -> Bool {
            guard let longPhrase else { return false }
            return ((beat - longPhrase) % 32 + 32) % 32 == 0
        }
    }
}
