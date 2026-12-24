import Foundation

/// How one song goes into the next.
public enum TransitionStyle: String, Codable, CaseIterable, Sendable, Hashable {
    /// Flow picks the way that suits the two songs (`FlowRecipe`); a plain fade without a beat. (Echo Out only when picked:
    /// unasked, the last beat coming back sounds as if the song got stuck.)
    case auto
    /// Beats matched, the next song's bass held back, then swapped in on a bar: a DJ's mix.
    case blend
    /// The song closes through a falling filter while the next one opens from thin to full.
    case filter
    /// The last beat repeats and fades as an echo while the next song starts on the bar.
    case echo
    /// Straight into the next song on the bar, no overlap.
    case cut
    /// The classic crossfade, volume only.
    case fade
}

/// A transition someone picked: its style and how many beats it takes (4, 8, 16 or 32, or `automaticBeats`: Flow
/// picks the length for each pair of songs, see `FlowPlanner.autoBeats`), and, from the editor, how far it was moved
/// from where Flow would put it: `outShift` beats later (negative: earlier) in the song that ends, `inShift` beats
/// later into the song that starts.
///
/// JSON (the same on Windows): `{"style":"blend","beats":16}`, the shifts and the mix only when set; `"beats":0` is an
/// automatic length (an older app reads it as 4). Before lengths could be automatic the default was Automatic with 16
/// beats, so that exact shape (style auto, 16 beats, no shifts, no mix) is read as an automatic length; one picked
/// that way on purpose is written with `"fixedLength":true` so it stays 16. `"flow"` (`version`) and `"blend"` only when
/// set; a word there that isn't known (a newer version's) reads as not set. An app that doesn't know those two sees the
/// old default, so `"fixedLength"` is written with them too.
public struct TransitionChoice: Codable, Sendable, Hashable {
    public var style: TransitionStyle
    /// 4, 8, 16 or 32; `automaticBeats` (0): Flow picks (`isAutomaticLength`).
    public var beats: Int
    public var outShift: Int
    public var inShift: Int
    /// Picked part by part in the editor (volume, EQ, filter, effect); nil: what the style does.
    public var mix: TransitionMix?
    /// The way of Flow Experimental kept for these songs; nil: it picks one. Flow Classic doesn't look at it.
    public var blend: FlowBlend?
    /// The Flow these songs were kept with in the editor, whichever one is on; nil: the one in Settings.
    public var version: FlowVersion?

    public init(style: TransitionStyle = .auto, beats: Int = TransitionChoice.automaticBeats, outShift: Int = 0, inShift: Int = 0,
                mix: TransitionMix? = nil, blend: FlowBlend? = nil, version: FlowVersion? = nil) {
        self.blend = blend
        self.version = version
        self.style = style
        self.beats = beats
        self.outShift = outShift
        self.inShift = inShift
        self.mix = mix
    }

    /// `beats` for "Flow picks the length" (what the plan then takes is its `beats`).
    public static let automaticBeats = 0

    /// Flow picks how many beats the transition takes, for each pair of songs.
    public var isAutomaticLength: Bool { beats <= 0 }

    /// The lengths someone can pick.
    public static let beatOptions = [4, 8, 16, 32]
    /// The lengths for a picker: automatic first, then `beatOptions`.
    public static let lengthOptions = [automaticBeats] + beatOptions

    /// The old default's shape (Automatic, 16 beats, nothing moved or picked part by part) to an app from before there
    /// were two Flows.
    private var looksLikeOldDefault: Bool { style == .auto && beats == 16 && outShift == 0 && inShift == 0 && mix == nil }
    private var isOldDefault: Bool { looksLikeOldDefault && blend == nil && version == nil }

    private enum CodingKeys: String, CodingKey { case style, beats, outShift, inShift, blend, version = "flow", mix, fixedLength }

    /// Further than any song goes. A number past it (a damaged or edited backup) would overflow where the planner adds to it.
    private static let farthest = 4096.0

    public init(from decoder: any Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        func whole(_ number: Double) -> Int { Int(max(-Self.farthest, min(Self.farthest, number.rounded()))) }
        style = try c.decode(TransitionStyle.self, forKey: .style)
        beats = whole(try c.decodeIfPresent(Double.self, forKey: .beats) ?? Double(Self.automaticBeats))
        if !Self.lengthOptions.contains(beats) { beats = Self.automaticBeats }
        outShift = whole(try c.decodeIfPresent(Double.self, forKey: .outShift) ?? 0)
        inShift = whole(try c.decodeIfPresent(Double.self, forKey: .inShift) ?? 0)
        mix = try? c.decodeIfPresent(TransitionMix.self, forKey: .mix)
        blend = try? c.decodeIfPresent(FlowBlend.self, forKey: .blend)
        version = try? c.decodeIfPresent(FlowVersion.self, forKey: .version)
        // Written before lengths could be automatic: the old default becomes an automatic length.
        let fixed = (try? c.decodeIfPresent(Bool.self, forKey: .fixedLength)) == true
        if isOldDefault, !fixed { beats = Self.automaticBeats }
    }

    public func encode(to encoder: any Encoder) throws {
        var c = encoder.container(keyedBy: CodingKeys.self)
        try c.encode(style, forKey: .style)
        try c.encode(beats, forKey: .beats)
        if outShift != 0 { try c.encode(outShift, forKey: .outShift) }
        if inShift != 0 { try c.encode(inShift, forKey: .inShift) }
        try c.encodeIfPresent(blend, forKey: .blend)
        try c.encodeIfPresent(version, forKey: .version)
        if let mix { try c.encode(mix, forKey: .mix) }
        if looksLikeOldDefault { try c.encode(true, forKey: .fixedLength) }
    }
}

/// What Flow knows about one song: the beat at its start and at its end, where its sound starts, and its length.
public struct FlowInfo: Codable, Sendable, Hashable {
    public var intro: BeatGrid?
    public var tail: BeatGrid?
    /// Seconds of silence before the first sound.
    public var lead: TimeInterval
    public var length: TimeInterval?
    /// How loud the measured pieces are, dB above -14 LUFS as the services say it (`LoudnessMeter`): Sound Check for
    /// songs whose service doesn't say (SoundCloud). Nil: measured before it was (2026-12-16).
    public var loudness: Double?
    /// Which analyzer measured it (`BeatAnalyzer.version`). Nil: one before 3 (2026-12-24).
    public var analyzer: Int?
    /// When someone sings, as far as the song's lyrics say so (the player adds it). Nil: not known. Not saved.
    public var sung: [SungLine]?

    private enum CodingKeys: String, CodingKey { case intro, tail, lead, length, loudness, analyzer }

    /// Measured with bass, notes and bars (since 2026-12-14): an older one still works, with less to go by.
    public var isDetailed: Bool { (intro == nil || intro?.bands != nil) && (tail == nil || tail?.bands != nil) }

    /// As this version would measure it. An older one is used until the song is measured again, which happens when its audio
    /// is there anyway. A song without a clear beat has nothing to gain.
    public var isCurrent: Bool { isDetailed && ((analyzer ?? 0) >= BeatAnalyzer.version || (intro?.isTrusted != true && tail?.isTrusted != true)) }

    /// How good it is, to pick between two: roughly measured, detailed, or as this version would.
    public var grade: Int { isCurrent ? 2 : isDetailed ? 1 : 0 }

    public init(intro: BeatGrid?, tail: BeatGrid?, lead: TimeInterval, length: TimeInterval?, loudness: Double? = nil, analyzer: Int? = nil) {
        self.intro = intro
        self.tail = tail
        self.lead = lead
        self.length = length
        self.loudness = loudness
        self.analyzer = analyzer
    }
}

/// From when to when (s, in the song) a line is sung.
public struct SungLine: Sendable, Hashable {
    public var start: TimeInterval
    public var end: TimeInterval
    public init(start: TimeInterval, end: TimeInterval) { self.start = start; self.end = end }

    /// The lines of synced lyrics. How long a line is sung isn't always known: until the next one, at most as long as
    /// its text takes. Nil without times.
    public static func of(_ lyrics: Lyrics?) -> [SungLine]? {
        guard let lyrics, lyrics.isSynced else { return nil }
        let timed = lyrics.lines.filter { $0.time != nil }.sorted { $0.time! < $1.time! }
        var lines: [SungLine] = []
        for (i, line) in timed.enumerated() {
            // An empty line or a note sign: nobody sings.
            let letters = line.text.filter(\.isLetter).count
            guard letters > 0, let start = line.time else { continue }
            var end = start + min(8, max(1, 0.6 + Double(letters) * 0.09))
            if i + 1 < timed.count { end = min(end, timed[i + 1].time!) }
            if end > start { lines.append(SungLine(start: start, end: end)) }
        }
        return lines
    }
}

/// Effect settings for one song at one moment of a transition.
public struct FlowFX: Sendable, Equatable {
    /// Volume, 0...1 (the player's: it scales the echo too).
    public var gain: Float = 1
    /// The song itself without its echo, 0...1 (inside the effects: the echo rings on after it).
    public var dry: Float = 1
    /// High-pass corner in Hz, 0 = off (the bass held back).
    public var highPass: Float = 0
    /// Low-pass corner in Hz, 0 = off.
    public var lowPass: Float = 0
    /// How much of the song goes into the echo, 0...1, and how much of the echo comes back each repeat.
    public var echoSend: Float = 0
    public var echoFeedback: Float = 0
    /// The repeat time (one beat).
    public var echoDelay: Float = 0

    // Flow Experimental's (`FlowShaper`); Classic leaves them as they are.

    /// How much of each band is heard.
    public var tone = FlowTone()
    /// The stereo width, 1 as it is, 0 mono.
    public var width: Float = 1
    /// How much of the song goes into a short room, 0...1.
    public var room: Float = 0
    /// The song itself without its room, 0...1 (the room rings on after it).
    public var body: Float = 1

    public init() {}
    public static let neutral = FlowFX()
}

/// When and how the current song (A) hands over to the next (B): B starts at `inStart` in its own time at the moment
/// A reaches `outStart`, plays at `rate` until A is gone at `outEnd`, then goes back to its own tempo.
public struct FlowPlan: Sendable, Equatable {
    public var style: TransitionStyle
    public var outStart: TimeInterval
    public var outEnd: TimeInterval
    public var inStart: TimeInterval
    /// B's playback rate while it plays with A (1 when the beats aren't matched).
    public var rate: Double
    /// A's beat length (s).
    public var beat: TimeInterval
    public var beats: Int
    /// What happens to the two songs over the transition (the style's, or one picked part by part).
    public var mix: TransitionMix
    /// What Automatic chose; nil for a style someone picked.
    public var recipe: FlowRecipe?
    /// Beats before `outStart` on which A's filter already begins (`before`).
    public var leadBeats = 0
    /// How far the filters close, 1 all the way: Automatic closes them less where a song would lose too much of its
    /// sound (`TransitionMix.layers`).
    public var depth = 1.0
    /// Automatic: what its points were made of, for the log (not part of the timing).
    public var why: String?
    /// Flow Experimental: what the transition does, in place of `mix`. Nil: Flow Classic.
    public var score: FlowScore?
    /// Flow Experimental: what spoke for this way, the most important first (the apps have words for them).
    public var reasons: [FlowReason] = []

    /// Which way it goes, for the log.
    public var way: String { recipe?.rawValue ?? score?.blend.rawValue ?? style.rawValue }

    /// What to keep for two songs so that they go together this way again (`choice`: what is picked for them now).
    public func kept(_ choice: TransitionChoice) -> TransitionChoice {
        var kept = choice
        kept.version = score == nil ? .classic : .experimental
        kept.blend = score?.blend
        return kept
    }

    public var length: TimeInterval { outEnd - outStart }
    /// When A begins to change (its time): the filter's start, else `outStart`.
    public var leadStart: TimeInterval { outStart - Double(leadBeats) * beat }

    public init(style: TransitionStyle, outStart: TimeInterval, outEnd: TimeInterval, inStart: TimeInterval, rate: Double,
                beat: TimeInterval, beats: Int, mix: TransitionMix? = nil) {
        self.mix = mix ?? .of(style)
        self.style = style
        self.outStart = outStart
        self.outEnd = outEnd
        self.inStart = inStart
        self.rate = rate
        self.beat = beat
        self.beats = beats
    }

    /// Both songs' effects `t` seconds after `outStart` (in A's time).
    public func fx(at t: TimeInterval) -> (a: FlowFX, b: FlowFX) {
        if let score { return score.fx(t / max(0.01, length)) }
        if style == .cut {
            var a = FlowFX(), b = FlowFX()
            a.gain = 0
            b.gain = 1
            return (a, b)
        }
        return layers(at: t).fx
    }

    /// A's effects `t` seconds after `outStart` while that is still to come (negative): untouched, or its filter closing
    /// already.
    public func before(_ t: TimeInterval) -> FlowFX {
        guard leadBeats > 0, t < 0, t > -Double(leadBeats) * beat else { return .neutral }
        var a = mix.layers(beatsIn: t / max(0.01, beat), of: Double(max(1, beats)), beat: beat, lead: Double(leadBeats), depth: depth).fx.a
        a.gain = 1
        return a
    }

    /// What the transition does to A at `seconds` of A, from start to end: untouched before it, silent after it.
    public func atA(_ seconds: TimeInterval) -> FlowFX {
        let t = seconds - outStart
        if t < 0 { return before(t) }
        guard t < length else { var fx = FlowFX.neutral; fx.gain = 0; return fx }
        return fx(at: t).a
    }

    /// What it does to B at `seconds` of B: silent until it comes in, untouched once the transition is over. `rateA`:
    /// A's own tempo.
    public func atB(_ seconds: TimeInterval, rateA: Double = 1) -> FlowFX {
        let t = (seconds - inStart) / rate * rateA
        if t < 0 { var fx = FlowFX.neutral; fx.gain = 0; return fx }
        return t >= length ? .neutral : fx(at: t).b
    }

    /// The plan as it can still be played from `now` (A's time): a filter that should have begun already begins now,
    /// with the beats that are left, instead of halfway closed.
    public func leading(from now: TimeInterval) -> FlowPlan {
        guard leadBeats > 0, now > leadStart else { return self }
        var plan = self
        plan.leadBeats = max(0, Int(((outStart - now) / max(0.01, beat)).rounded(.down)))
        return plan
    }

    /// Each part of the transition `t` seconds after `outStart`.
    public func layers(at t: TimeInterval) -> FlowLayers {
        if let score {
            // For drawing: the volumes, and the bass and the top as the filters that would do about the same.
            let (a, b) = score.fx(t / max(0.01, length))
            var l = FlowLayers()
            l.volumeA = a.gain * a.body
            l.volumeB = b.gain * b.body
            l.eqA.highPass = FlowFX.highPass(bass: Double(a.tone.bass))
            l.eqB.highPass = FlowFX.highPass(bass: Double(b.tone.bass))
            l.filterA.lowPass = FlowFX.lowPass(open: Double(a.tone.air))
            l.filterB.lowPass = FlowFX.lowPass(open: Double(b.tone.air))
            return l
        }
        let n = Double(max(1, beats))
        let sp = max(0, min(n, t / max(0.01, beat)))  // beats into the transition
        return mix.layers(beatsIn: sp, of: n, beat: beat, lead: Double(leadBeats), depth: depth)
    }
}

public enum FlowPlanner {
    /// The most B's tempo is bent to meet A's (and eased back afterwards).
    public static let maxBend = 0.08

    /// What is known of a song that couldn't be measured (or isn't yet): no beat, sound from its start.
    public static let unmeasured = FlowInfo(intro: nil, tail: nil, lead: 0, length: nil)

    /// Everything a plan's place depends on, for the log: Windows and Android write the same line, so held side by side two
    /// devices' logs show where they part (the end counted back from, a grid, the moves, the rate).
    public static func trace(_ plan: FlowPlan, aEnd: TimeInterval, a: FlowInfo?, b: FlowInfo?, choice: TransitionChoice) -> String {
        func grid(_ g: BeatGrid?) -> String {
            g.map { String(format: "%.3f BPM, beat 0 at %.3f s, bar on %d", $0.bpm, $0.firstBeat, $0.barPhase) } ?? "no beat"
        }
        return String(format: "from A's end at %.3f s (", aEnd) + grid(a?.tail) + ") and B (" + grid(b?.intro)
            + String(format: "), moved %d and %d beats: A %.3f s, B %.3f s, ×%.5f", choice.outShift, choice.inShift, plan.outStart, plan.inStart, plan.rate)
    }

    /// The plan for A (ending, quiet from `aEnd` on) into B, or nil when it can't be timed (no beat at A's end for
    /// the beat-bound styles, or not enough of A analyzed).
    /// `effects`: filters and echo can be applied to both songs (otherwise only volume and tempo).
    /// `earliest`: the transition starts no sooner (in A's time), on the first bar from there, shortened to what is left
    /// of A; for a start that was missed (a seek past it, a start that came too late). Nil when not even 4 beats are left.
    /// `recent`: the ways Automatic played last (`FlowVariety`), for Automatic to vary.
    /// `taste`: Flow Experimental, as the listener wants it; nil: Flow Classic. `recentBlends`: the ways it played last.
    public static func plan(a: FlowInfo, b: FlowInfo, aEnd: TimeInterval, choice: TransitionChoice, effects: Bool = true,
                            earliest: TimeInterval? = nil, recent: [FlowRecipe]? = nil, taste: FlowTaste? = nil, recentBlends: [FlowBlend]? = nil) -> FlowPlan? {
        // Flow Experimental plans what is left to Flow; a style someone picked plays as it always did.
        if let taste, choice.style == .auto, choice.mix == nil {
            return FlowComposer.compose(a: a, b: b, aEnd: aEnd, choice: choice, effects: effects, earliest: earliest, taste: taste, recent: recentBlends)
        }
        let gridA = a.tail.flatMap { $0.isTrusted ? $0 : nil }
        let gridB = b.intro.flatMap { $0.isTrusted ? $0 : nil }
        // B's tempo against A's, B counted in halves or doubles when that is closer.
        var rate: Double?
        var beatsOfB = 1.0
        if let gridA, let gridB {
            let ratios = [0.5, 1, 2].map { (rate: gridA.bpm / (gridB.bpm * $0), times: $0) }
            if let r = ratios.min(by: { abs(log($0.rate)) < abs(log($1.rate)) }) {
                beatsOfB = 1 / r.times
                if abs(r.rate - 1) <= maxBend { rate = r.rate }
            }
        }
        var style = choice.style
        if style == .auto, choice.mix == nil, let gridA,
           let chosen = chosen(a: a, b: b, gridA: gridA, gridB: gridB, aEnd: aEnd, rate: rate, beatsOfB: beatsOfB, choice: choice, effects: effects, earliest: earliest,
                                recent: recent) {
            return chosen
        }
        if style == .auto { style = rate != nil ? .blend : (gridA != nil ? .filter : .fade) }
        if style == .blend, rate == nil { style = gridA != nil ? .filter : .fade }
        // Without effects the filter and the echo become a plain mix (beat-matched when it can be).
        if !effects, style == .filter || style == .echo { style = rate != nil ? .blend : .fade }
        guard let gridA else {
            // No beat to cut on: a fade over about as long as the beats asked for would last at 120 BPM. Automatic doesn't wait
            // until the song has faded away by itself.
            var aEnd = aEnd
            if choice.style == .auto, choice.outShift == 0, let measured = a.tail, earliest == nil { aEnd = min(aEnd, loudUntil(measured, aEnd: aEnd) + 4) }
            guard style == .fade || style == .filter else { return nil }
            let shift = min(0, Double(choice.outShift) * 0.5)
            let beats = choice.isAutomaticLength ? fadeBeats(a: a, aEnd: aEnd, shift: shift) : choice.beats
            let length = Double(beats) * 0.5
            guard aEnd + shift > length + 1 else { return nil }
            var fadeStart = aEnd + shift - length
            if let earliest, fadeStart < earliest {
                fadeStart = earliest
                guard aEnd + shift - fadeStart >= 1 else { return nil }
            }
            return FlowPlan(style: style, outStart: fadeStart, outEnd: aEnd + shift,
                            inStart: max(0, b.lead + Double(choice.inShift) * 0.5), rate: 1, beat: 0.5,
                            beats: max(1, Int(((aEnd + shift - fadeStart) / 0.5).rounded())), mix: mix(choice, style, effects))
        }

        let lastA = gridA.beat(atOrBefore: aEnd - 0.05)
        // B's first bar with sound.
        let firstB = gridB.map { $0.barStart(atOrAfter: max(0, $0.beat(atOrAfter: b.lead - 0.02))) } ?? 0
        let bent = (style == .blend || style == .filter) && gridB != nil ? rate.map { abs($0 - 1) } : nil
        var n = style == .cut ? 0
            : choice.isAutomaticLength ? autoBeats(style: style, gridA: gridA, last: lastA, gridB: gridB, firstB: firstB, bend: bent)
            : max(4, choice.beats)
        guard lastA > n + 4 else { return nil }
        var startA = gridA.barStart(atOrBefore: lastA - max(n, 4))
        // A long quiet outro: start the mix where it starts (and leave A before its end) instead of waiting it out.
        if let outro = outroStart(gridA, last: lastA), outro < startA, outro >= 0 { startA = gridA.barStart(atOrAfter: outro) }
        // Moved in the editor: as far as the song (and what was measured of it) allows.
        if choice.outShift != 0 { startA = max(0, min(lastA - max(n, 1), startA + choice.outShift)) }
        guard startA >= 0 else { return nil }
        // Too late for that bar: the first bar from `earliest`, with the beats left before A's last one.
        if let earliest, gridA.time(ofBeat: startA) < earliest {
            startA = gridA.barStart(atOrAfter: gridA.beat(atOrAfter: earliest))
            if n > 0 { n = min(n, lastA - startA) }
            if (style == .cut ? startA > lastA : n < 4) { return nil }
        }

        // B: its first bar with sound, or later, so that its full sound arrives as A leaves.
        var startB = 0
        var inStart = b.lead
        if let gridB {
            startB = firstB
            if let drop = dropStart(gridB, from: startB), drop - n > startB { startB = gridB.barStart(atOrAfter: drop - n) }
            if choice.inShift != 0 { startB = max(0, startB + choice.inShift) }
            inStart = gridB.time(ofBeat: startB)
        } else if choice.inShift != 0 {
            inStart += Double(choice.inShift) * gridA.period
        }
        let matched = (style == .blend || style == .filter || style == .cut) && gridB != nil ? (rate ?? 1) : 1
        let outStart = gridA.time(ofBeat: startA)
        let outEnd = style == .cut ? outStart + 0.03 : gridA.time(ofBeat: startA + n)
        return FlowPlan(style: style, outStart: outStart, outEnd: min(outEnd, aEnd), inStart: max(0, inStart),
                        rate: matched, beat: gridA.period, beats: max(1, n), mix: mix(choice, style, effects))
    }

    /// Until when the song is at least half as loud as usual, two seconds at a time (30 s before its end at most).
    static func loudUntil(_ tail: BeatGrid, aEnd: TimeInterval) -> TimeInterval {
        let e = tail.energy
        guard e.count >= 16 else { return aEnd }
        let half = median(e) * 0.5
        var i = min(e.count, tail.beat(atOrAfter: aEnd)) - 4
        while i >= 0, tail.time(ofBeat: i) > aEnd - 30 {
            if (e[i] + e[i + 1] + e[i + 2] + e[i + 3]) / 4 >= half { return tail.time(ofBeat: i + 4) }
            i -= 1
        }
        return aEnd
    }

    /// What Automatic does with these two songs (`FlowChooser`); nil: nothing fits.
    private static func chosen(a: FlowInfo, b: FlowInfo, gridA: BeatGrid, gridB: BeatGrid?, aEnd: TimeInterval, rate: Double?, beatsOfB: Double,
                               choice: TransitionChoice, effects: Bool, earliest: TimeInterval?, recent: [FlowRecipe]?) -> FlowPlan? {
        guard let c = FlowChooser.choose(a: a, b: b, gridA: gridA, gridB: gridB, aEnd: aEnd, rate: rate, beatsOfB: beatsOfB,
                                         beats: choice.isAutomaticLength ? 0 : max(4, choice.beats), effects: effects,
                                         earliest: earliest.map { gridA.beat(atOrAfter: $0) }, recent: recent) else { return nil }
        // Moved in the editor: as far as the song (and what was measured of it) allows.
        let last = gridA.beat(atOrBefore: aEnd - 0.05)
        let start = choice.outShift == 0 ? c.start : max(0, min(last - max(c.beats, 1), c.start + choice.outShift))
        let inStart = gridB.map { $0.time(ofBeat: max(0, c.entryB + choice.inShift)) } ?? (c.entryAt ?? b.lead) + Double(choice.inShift) * gridA.period
        let outStart = gridA.time(ofBeat: start)
        let outEnd = c.beats == 0 ? outStart + 0.03 : gridA.time(ofBeat: start + c.beats)
        let mix = FlowChooser.mix(c.recipe, opens: c.opens)
        var plan = FlowPlan(style: c.recipe.style, outStart: outStart, outEnd: min(outEnd, aEnd), inStart: max(0, inStart),
                            rate: c.recipe.isMatched ? rate ?? 1 : 1, beat: gridA.period, beats: max(1, c.beats), mix: effects ? mix : mix.volumeOnly)
        plan.recipe = c.recipe
        plan.leadBeats = effects ? c.lead : 0
        plan.depth = effects ? c.depth : 1
        plan.why = c.why
        return plan
    }

    /// Nothing to time it by (or no time left for the planned one): a plain fade over A's last seconds (6 at most), not
    /// before `earliest`. Nil when less than a second would be left.
    public static func fallbackFade(aEnd: TimeInterval, earliest: TimeInterval, inStart: TimeInterval) -> FlowPlan? {
        let start = max(earliest, aEnd - 6)
        let length = aEnd - start
        guard length >= 1 else { return nil }
        return FlowPlan(style: .fade, outStart: start, outEnd: aEnd, inStart: max(0, inStart), rate: 1, beat: 0.5,
                        beats: max(1, Int(length / 0.5)))
    }

    /// The parts of the transition: picked in the editor, else the style's; without effects only its volume.
    static func mix(_ choice: TransitionChoice, _ style: TransitionStyle, _ effects: Bool) -> TransitionMix {
        let mix = choice.mix ?? .of(style)
        return effects ? mix : mix.volumeOnly
    }

    // MARK: Automatic length
    //
    // The same rules, numbers and order as windows/src/OpenMusic.Core/Playback/Flow/FlowPlan.cs (`AutoBeats`,
    // `FadeBeats`); both are checked against windows/tests/OpenMusic.Core.Tests/Fixtures/flow-auto-beats.json
    // (FlowAutoBeatsTests on both platforms). Scores are whole numbers so both platforms pick the same.

    /// How many beats (4, 8, 16 or 32) a transition of `style` (not cut) takes when Flow picks: A's beats up to `last`,
    /// B from its bar `firstB` (its grid nil without a trusted beat), `bend` how far B's tempo is bent (nil: not bent).
    /// Each length scores points; the most wins (a tie: 16, 8, 32, 4 in that order).
    /// - Style: Echo takes 4 or 8 beats, Filter 8 or 16, Blend and Fade any (16 first).
    /// - Seconds: over 20 s hardly ever, over 14 s a little less, under 3 s less (Echo: under 1.5 s or over 6 s).
    /// - Tempo: bent 2 % or less, 32 a little more; up to 5 %, 32 less; more, 32 and 16 less and 8 more (a bent tempo is
    ///   audible over a long mix).
    /// - Filter with beats that don't match: 16 less (two beats apart are heard side by side no longer than needed).
    /// - A quiet outro of k beats: as long as it (the longest length up to k).
    /// - B's build-up of u beats before its drop: the longest length up to u, so the drop arrives as A leaves.
    /// - Blend or Filter: both songs at full loudness where they meet (drop into drop), 8 beats; else (Blend) both
    ///   steady over 32 beats, 32.
    /// - Bars both sides are sure of (confidence 0.5 or more): 16 and 32, a whole phrase or two, a point more. Where the
    ///   transition then starts is the planner's (a bar `n` beats or more before A's last beat); whether it ends on one
    ///   of the songs' own phrase boundaries isn't checked.
    /// Lengths that don't fit in what was measured of A are left out; when none of the style's fit, the longest that does.
    static func autoBeats(style: TransitionStyle, gridA: BeatGrid, last: Int, gridB: BeatGrid?, firstB: Int, bend: Double?) -> Int {
        let options = TransitionChoice.beatOptions
        // What fits: the plan needs more than n + 4 beats of A.
        let fits = options.filter { last > $0 + 4 }
        guard let longest = fits.last else { return options[0] }
        let range: [Int]
        var score: [Int]  // per option: 4, 8, 16, 32
        switch style {
        case .echo: range = [4, 8]; score = [2, 3, 0, 0]
        case .filter: range = [8, 16]; score = [0, 3, 3, 0]
        default: range = options; score = [0, 2, 4, 2]
        }
        let candidates = range.filter { fits.contains($0) }
        guard !candidates.isEmpty else { return longest }
        func add(_ n: Int, _ points: Int) { if let i = options.firstIndex(of: n) { score[i] += points } }
        // The longest candidate up to `beats` (the shortest when none is that short).
        func upTo(_ beats: Int) -> Int { candidates.last { $0 <= beats } ?? candidates[0] }

        for n in options {
            let seconds = Double(n) * gridA.period
            if style == .echo {
                if seconds < 1.5 { add(n, -2) }
                if seconds > 6 { add(n, -2) }
            } else {
                if seconds > 20 { add(n, -6) } else if seconds > 14 { add(n, -1) }
                if seconds < 3 { add(n, -2) }
            }
        }
        if let bend {
            if bend <= 0.02 { add(32, 1) } else if bend <= 0.05 { add(32, -2) } else { add(32, -4); add(16, -3); add(8, 1) }
        } else if style == .filter {
            add(16, -2)
        }
        if let outro = outroStart(gridA, last: last), outro >= 0 { add(upTo(last - outro), 4) }
        if let gridB, let drop = dropStart(gridB, from: firstB) { add(upTo(drop - firstB), 4) }
        if let gridB, style == .blend || style == .filter {
            if isFull(gridA.energy, from: last - 16, to: last), isFull(gridB.energy, from: firstB, to: firstB + 16) {
                add(8, 4)
                add(32, -2)
            } else if style == .blend, isSteady(gridA.energy, from: last - 32, to: last), isSteady(gridB.energy, from: firstB, to: firstB + 32) {
                add(32, 3)
            }
        }
        if gridA.confidence >= 0.5, (gridB?.confidence ?? 1) >= 0.5 {
            add(16, 1)
            add(32, 1)
        }

        var best = -1, bestScore = Int.min
        for n in [16, 8, 32, 4] where candidates.contains(n) {
            let s = score[options.firstIndex(of: n) ?? 0]
            if s > bestScore { best = n; bestScore = s }
        }
        return best
    }

    /// The automatic length of a fade without a beat at A's end, in half seconds (as the beats of that fade are):
    /// about 8 s, 16 s when A ends in a quiet outro of 12 s or more (measured, even on a beat Flow doesn't trust), 4 s
    /// when A is short (under 90 s); no longer than what fits before A's end (`shift`: moved earlier).
    static func fadeBeats(a: FlowInfo, aEnd: TimeInterval, shift: TimeInterval) -> Int {
        var wanted = 16
        if let tail = a.tail, tail.bpm > 0, let outro = outroStart(tail, last: tail.beat(atOrBefore: aEnd - 0.05)),
           Double(tail.beat(atOrBefore: aEnd - 0.05) - outro) * tail.period >= 12 {
            wanted = 32
        } else if aEnd < 90 {
            wanted = 8
        }
        for n in TransitionChoice.beatOptions.reversed() where n <= wanted && aEnd + shift > Double(n) * 0.5 + 1 { return n }
        return TransitionChoice.beatOptions[0]
    }

    /// Whether beats `from..<to` are at full loudness: on average at least 90 % of the loud part of what was measured
    /// (its upper quartile).
    static func isFull(_ e: [Float], from: Int, to: Int) -> Bool {
        guard from >= 0, to <= e.count, to > from else { return false }
        let loud = e.sorted()[e.count * 3 / 4]
        guard loud > 0 else { return false }
        var sum: Float = 0
        for i in from..<to { sum += e[i] }
        return sum / Float(to - from) >= loud * 0.9
    }

    /// Whether beats `from..<to` (32 of them, all measured) are even: every bar at least 70 % as loud as the loudest.
    static func isSteady(_ e: [Float], from: Int, to: Int) -> Bool {
        guard from >= 0, to <= e.count, to - from >= 32 else { return false }
        var low = Float.greatestFiniteMagnitude, high: Float = 0
        var i = from
        while i + 4 <= to {
            let bar = (e[i] + e[i + 1] + e[i + 2] + e[i + 3]) / 4
            low = min(low, bar)
            high = max(high, bar)
            i += 4
        }
        return high > 0 && low >= high * 0.7
    }

    /// The first bar of a quiet ending that lasts at least 16 beats: every bar from there is under half of the
    /// song's usual loudness.
    static func outroStart(_ grid: BeatGrid, last: Int) -> Int? {
        let e = grid.energy
        guard e.count > 32, last < e.count + 8 else { return nil }
        let usual = median(Array(e.prefix(max(8, min(e.count, last) / 2))))
        guard usual > 0 else { return nil }
        var start = min(last, e.count - 1)
        while start - 4 >= 0, e[(start - 4)...min(start - 1, e.count - 1)].allSatisfy({ $0 < usual * 0.5 }) { start -= 4 }
        return last - start >= 16 ? grid.barStart(atOrAfter: start) : nil
    }

    /// Where the music gets going: the first bar after which the next 8 beats are clearly louder than the 8 before.
    static func dropStart(_ grid: BeatGrid, from first: Int) -> Int? {
        let e = grid.energy
        guard e.count >= first + 24 else { return nil }
        let usual = median(e)
        var i = grid.barStart(atOrAfter: first + 8)
        while i + 8 <= e.count {
            let before = e[(i - 8)..<i].reduce(0, +) / 8, after = e[i..<(i + 8)].reduce(0, +) / 8
            if after > before * 1.6, after > usual * 0.7 { return i }
            if before > usual * 0.7 { return nil }  // already full before this point: no build-up to wait for
            i += 4
        }
        return nil
    }

    static func median(_ x: [Float]) -> Float {
        guard !x.isEmpty else { return 0 }
        let s = x.sorted()
        return s[s.count / 2]
    }
}
