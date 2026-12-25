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

/// A transition someone picked: its style and how many beats it takes (1 to `mostBeats`, or `automaticBeats`: Flow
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
///
/// For two songs it may hold places too, in each song's own time: where the first one is left (`outAt`) and where the next
/// one comes in (`inAt`), instead of the shifts, and the way Flow Classic went there (`recipe`). Which of them count at the
/// moment: `fitted`. An app from before them, and before lengths other than 4, 8, 16 and 32 (`"exactBeats"`), skips them and
/// plays its own transition in the nearest length it knows.
///
/// For two songs it may also say how fast the next one plays until the transition is over: on this one's beat however far apart
/// they are (`tempoMatch`), or at a tempo of the listener's (`tempoRate`). With neither Flow bends it where the two are near
/// enough (`FlowPlanner.maxBend`).
public struct TransitionChoice: Codable, Sendable, Hashable {
    public var style: TransitionStyle
    /// 1 to `mostBeats`; `automaticBeats` (0): Flow picks (`isAutomaticLength`).
    public var beats: Int
    public var outShift: Int
    public var inShift: Int
    /// Where the transition begins in the song that ends, its own time in ms (`FlowPlan.outStart`); `outShift` doesn't count
    /// then. Nil: where Flow puts it.
    public var outAt: Int?
    /// Where the song that starts comes in at that moment, its own time in ms (`FlowPlan.inStart`).
    public var inAt: Int?
    /// Flow Classic's own way for these places, as `blend` is Flow Experimental's: only with a place, an automatic style and
    /// no mix.
    public var recipe: FlowRecipe?
    /// The next song always meets this one's beat (counted in halves or doubles where that is nearer), however far it has to be
    /// bent. Without a beat in both it is as if nothing was picked; `tempoRate` doesn't count beside it.
    public var tempoMatch: Bool
    /// How fast the next song plays in the transition, of the tempo it plays at otherwise (1: not bent), within `tempoRates` and
    /// kept to five decimals; anything else is nil: not picked.
    public var tempoRate: Double? {
        didSet { tempoRate = tempoRate.flatMap(Self.allowed) }
    }
    /// Picked part by part in the editor (volume, EQ, filter, effect); nil: what the style does.
    public var mix: TransitionMix?
    /// The way of Flow Experimental kept for these songs; nil: it picks one. Flow Classic doesn't look at it.
    public var blend: FlowBlend?
    /// The Flow these songs were kept with in the editor, whichever one is on; nil: the one in Settings.
    public var version: FlowVersion?

    public init(style: TransitionStyle = .auto, beats: Int = TransitionChoice.automaticBeats, outShift: Int = 0, inShift: Int = 0,
                mix: TransitionMix? = nil, blend: FlowBlend? = nil, version: FlowVersion? = nil,
                outAt: Int? = nil, inAt: Int? = nil, recipe: FlowRecipe? = nil, tempoMatch: Bool = false, tempoRate: Double? = nil) {
        self.tempoMatch = tempoMatch
        self.tempoRate = tempoRate.flatMap(Self.allowed)
        self.outAt = outAt
        self.inAt = inAt
        self.recipe = recipe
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

    /// The longest transition someone can make.
    public static let mostBeats = 64

    /// A place was chosen in one of the songs.
    public var hasPlace: Bool { outAt != nil || inAt != nil }

    /// Moved by beats and without a place: where it lies hangs on the beat that is found.
    public var isCounted: Bool { !hasPlace && (outShift != 0 || inShift != 0) }

    /// What the next song's tempo may be set to: every match of two songs up to 2.8 times apart lies within, counted in halves or
    /// doubles.
    public static let tempoRates = 0.70...1.43

    /// The rate as it is kept, nil for one a transition can't have.
    static func allowed(_ rate: Double) -> Double? { tempoRates.contains(rate) ? (rate * 100_000).rounded() / 100_000 : nil }

    /// A tempo for the next song was picked, or that it meets the beat.
    public var hasTempo: Bool { tempoMatch || tempoRate != nil }

    /// What counts of it for more than one pair of songs: places are one pair's, and so is the next song's tempo.
    public func withoutPlaces() -> TransitionChoice { placeless.withoutTempo }

    /// Only the places gone, and the way kept for them: the two songs are the same.
    var placeless: TransitionChoice {
        var choice = self
        (choice.outAt, choice.inAt, choice.recipe) = (nil, nil, nil)
        return choice
    }

    /// Flow bends the next song where the two are near enough.
    private var withoutTempo: TransitionChoice {
        var choice = self
        (choice.tempoMatch, choice.tempoRate) = (false, nil)
        return choice
    }

    /// Whether `copy` is what an older app has of it, and sends on: one from before the next song's tempo could be picked, or from
    /// before places and exact lengths too.
    func isLeft(by copy: TransitionChoice) -> Bool {
        var known = withoutPlaces()
        known.beats = knownBeats
        return self != copy && (withoutTempo == copy || known == copy)
    }

    /// What counts of it as Flow's default: no places, and a length Settings offers (any other is automatic).
    public func asDefault() -> TransitionChoice {
        var choice = withoutPlaces()
        if !Self.lengthOptions.contains(choice.beats) { choice.beats = Self.automaticBeats }
        return choice
    }

    /// The nearest length every app knows, the shorter one of two.
    private static func nearestKnown(_ beats: Int) -> Int {
        guard beats > 0 else { return automaticBeats }
        return beatOptions.min { abs($0 - min(beats, 4096)) < abs($1 - min(beats, 4096)) } ?? automaticBeats
    }

    /// The length for an app that knows only the ones of `lengthOptions`.
    var knownBeats: Int { Self.nearestKnown(beats) }

    /// The lengths Flow weighs and every app knows.
    public static let beatOptions = [4, 8, 16, 32]
    /// The lengths for a picker: automatic first, then `beatOptions`.
    public static let lengthOptions = [automaticBeats] + beatOptions

    /// The old default's shape (Automatic, 16 beats, nothing moved or picked part by part) to an app from before there
    /// were two Flows (and places, and other lengths).
    private var looksLikeOldDefault: Bool { style == .auto && knownBeats == 16 && outShift == 0 && inShift == 0 && mix == nil }
    private var isOldDefault: Bool { looksLikeOldDefault && blend == nil && version == nil && !hasPlace && recipe == nil && !hasTempo }

    private enum CodingKeys: String, CodingKey {
        case style, beats, exactBeats, outShift, inShift, outAt, inAt, recipe, tempoMatch, tempoRate, blend, version = "flow", mix, fixedLength
    }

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
        recipe = try? c.decodeIfPresent(FlowRecipe.self, forKey: .recipe)
        // A place is a number from 0 to a day. Anything else is no place, and never costs the rest of the transition.
        func place(_ key: CodingKeys) -> Int? {
            guard let ms = try? c.decodeIfPresent(Double.self, forKey: key), ms >= 0, ms <= 86_400_000 else { return nil }
            return Int(ms.rounded())
        }
        outAt = place(.outAt)
        inAt = place(.inAt)
        tempoMatch = (try? c.decodeIfPresent(Bool.self, forKey: .tempoMatch)) == true
        tempoRate = (try? c.decodeIfPresent(Double.self, forKey: .tempoRate)).flatMap(Self.allowed)
        let fixed = (try? c.decodeIfPresent(Bool.self, forKey: .fixedLength)) == true
        if let exact = try? c.decodeIfPresent(Double.self, forKey: .exactBeats), exact >= 1, exact <= Double(Self.mostBeats),
           exact.rounded(.down) == exact, Self.nearestKnown(Int(exact)) == beats {
            // An exact length counts only beside the known one it was written with: an app that doesn't know it may have
            // changed that.
            beats = Int(exact)
        } else if isOldDefault, !fixed {
            // Written before lengths could be automatic: the old default becomes an automatic length.
            beats = Self.automaticBeats
        }
    }

    public func encode(to encoder: any Encoder) throws {
        var c = encoder.container(keyedBy: CodingKeys.self)
        try c.encode(style, forKey: .style)
        try c.encode(knownBeats, forKey: .beats)
        if (1...Self.mostBeats).contains(beats), !Self.beatOptions.contains(beats) { try c.encode(beats, forKey: .exactBeats) }
        if outShift != 0 { try c.encode(outShift, forKey: .outShift) }
        if inShift != 0 { try c.encode(inShift, forKey: .inShift) }
        try c.encodeIfPresent(outAt, forKey: .outAt)
        try c.encodeIfPresent(inAt, forKey: .inAt)
        try c.encodeIfPresent(recipe, forKey: .recipe)
        if tempoMatch { try c.encode(true, forKey: .tempoMatch) }
        try c.encodeIfPresent(tempoRate, forKey: .tempoRate)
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
    /// The beat and the bar as they were first found, where they are found elsewhere now: a transition moved by beats before
    /// places were kept is counted on these (`FlowPlanner.plan`). Nil: as `intro`, and at the end as `tail`.
    public var introBefore: BeatGrid?, tailBefore: BeatGrid?
    /// When someone sings, as far as the song's lyrics say so (the player adds it). Nil: not known. Not saved.
    public var sung: [SungLine]?
    /// The beat around a place chosen in the song (`FlowAnalyzer.at` adds it). Nil: none chosen, or not known there. Not
    /// saved.
    public var place: BeatGrid?

    private enum CodingKeys: String, CodingKey { case intro, tail, lead, length, loudness, analyzer, introBefore, tailBefore }

    /// Measured with bass, notes and bars (since 2026-12-14): an older one still works, with less to go by.
    public var isDetailed: Bool { (intro == nil || intro?.bands != nil) && (tail == nil || tail?.bands != nil) }

    /// As this version would measure it. An older one is used until the song is measured again, which happens when its audio
    /// is there anyway. A song without a clear beat has nothing to gain.
    public var isCurrent: Bool { isDetailed && ((analyzer ?? 0) >= BeatAnalyzer.version || (intro?.isTrusted != true && tail?.isTrusted != true)) }

    /// The song as it was first measured.
    var asBefore: FlowInfo {
        var info = self
        info.intro = introBefore ?? intro
        info.tail = tailBefore ?? tail
        info.introBefore = nil
        info.tailBefore = nil
        return info
    }

    /// This measurement in place of `old`: what was counted on the beat then goes on being counted on it. A rough one
    /// (`isDetailed`) isn't kept, the released apps measured those again too.
    public func remembering(_ old: FlowInfo?) -> FlowInfo {
        guard let old, old.isDetailed else { return self }
        func kept(_ first: BeatGrid?, _ now: BeatGrid?, _ own: BeatGrid?) -> BeatGrid? {
            guard let first else { return own }
            return now.map(first.lies(on:)) == true ? nil : first
        }
        var info = self
        info.introBefore = kept(old.introBefore ?? old.intro, intro, introBefore)
        info.tailBefore = kept(old.tailBefore ?? old.tail, tail, tailBefore)
        return info
    }

    /// How good it is, to pick between two: roughly measured, detailed, or as this version would.
    public var grade: Int { isCurrent ? 2 : isDetailed ? 1 : 0 }

    /// What this device measured, or another device's when that is better. Moves by beats go on being counted from the beat
    /// known here.
    public func or(_ other: FlowInfo?) -> FlowInfo {
        guard let other, other.grade > grade else { return self }
        return other.remembering(self)
    }

    public init(intro: BeatGrid?, tail: BeatGrid?, lead: TimeInterval, length: TimeInterval?, loudness: Double? = nil, analyzer: Int? = nil,
                introBefore: BeatGrid? = nil, tailBefore: BeatGrid? = nil) {
        self.intro = intro
        self.tail = tail
        self.lead = lead
        self.length = length
        self.loudness = loudness
        self.analyzer = analyzer
        self.introBefore = introBefore
        self.tailBefore = tailBefore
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
    /// The listener set the next song's tempo, and it isn't this one's: the two run at two tempos on purpose, and nothing may
    /// bring their beats together.
    public var runsFree = false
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
        return withWay(kept)
    }

    /// For two songs with a place, `choice` with the way and the length this plan came to where it leaves them to Flow: weighed
    /// anew somewhere else (the lyrics not loaded, another step), they could come out differently. Without a place it stays as
    /// it is.
    public func withWay(_ choice: TransitionChoice) -> TransitionChoice {
        guard choice.hasPlace else { return choice }
        let isAutomatic = choice.style == .auto && choice.mix == nil
        var with = choice
        with.recipe = isAutomatic && score == nil ? choice.recipe ?? recipe : nil
        with.blend = isAutomatic ? choice.blend ?? score?.blend : choice.blend
        // A cut has no length.
        if choice.isAutomaticLength, style != .cut { with.beats = beats }
        return with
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
    /// The most B's tempo is bent to meet A's unasked (and eased back afterwards).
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
        plan(a: a, b: b, aEnd: aEnd, choice: choice, effects: effects, earliest: earliest, recent: recent, taste: taste, recentBlends: recentBlends,
             pin: .of(choice, nil, lengthB: b.length, rateA: 1, rateB: 1))
    }

    /// `pin`: the places chosen in the songs, in seconds of listening. With one in A there always is a plan, and `earliest`
    /// doesn't count.
    static func plan(a: FlowInfo, b: FlowInfo, aEnd: TimeInterval, choice: TransitionChoice, effects: Bool, earliest: TimeInterval?,
                     recent: [FlowRecipe]?, taste: FlowTaste?, recentBlends: [FlowBlend]?, pin: FlowPin?) -> FlowPlan? {
        let earliest = pin?.out == nil ? earliest : nil
        // Flow Experimental plans what is left to Flow; a style someone picked plays as it always did.
        if let taste, choice.style == .auto, choice.mix == nil {
            return FlowComposer.compose(a: a, b: b, aEnd: aEnd, choice: choice, effects: effects, earliest: earliest, taste: taste, recent: recentBlends,
                                        pin: pin)
        }
        let gridA = (pin?.out == nil ? a.tail : a.place).flatMap { $0.isTrusted ? $0 : nil }
        let gridB = (pin?.into == nil ? b.intro : b.place).flatMap { $0.isTrusted ? $0 : nil }
        let pace = FlowPace.of(choice, gridA, gridB)
        return planned(a: a, b: b, gridA: gridA, gridB: gridB, aEnd: aEnd, choice: choice, effects: effects, earliest: earliest, recent: recent,
                       pin: pin?.at(pace), pace: pace)?.at(pace)
    }

    /// Flow Classic: style, way, length and places. What the next song's tempo is set to comes after.
    private static func planned(a: FlowInfo, b: FlowInfo, gridA: BeatGrid?, gridB: BeatGrid?, aEnd: TimeInterval, choice: TransitionChoice, effects: Bool,
                                earliest: TimeInterval?, recent: [FlowRecipe]?, pin: FlowPin?, pace: FlowPace) -> FlowPlan? {
        let rate = pace.match
        var style = choice.style
        // A way kept for places goes by half seconds where there is no beat (or none known yet).
        let halves = pin?.recipe.flatMap { kept in kept.isMatched ? nil : pin?.out.map { FlowPin.halfSeconds($0) } }
        if style == .auto, choice.mix == nil, let counted = gridA ?? halves,
           let chosen = chosen(a: a, b: b, gridA: counted, gridB: gridB, aEnd: aEnd, pace: pace, choice: choice, effects: effects, earliest: earliest,
                                recent: recent, pin: pin, onlyKept: gridA == nil) {
            return chosen
        }
        if style == .auto { style = rate != nil ? .blend : (gridA != nil ? .filter : .fade) }
        if style == .blend, rate == nil { style = gridA != nil ? .filter : .fade }
        // Without effects the filter and the echo become a plain mix (beat-matched when it can be).
        if !effects, style == .filter || style == .echo { style = rate != nil ? .blend : .fade }
        if gridA == nil, let pin, let place = pin.out {
            // No steady beat around the place: by half seconds, from there. What needs a beat becomes a fade.
            let inAt = pin.into ?? max(0, b.lead + Double(choice.inShift) * 0.5)
            if style == .cut {
                return FlowPlan(style: style, outStart: place, outEnd: min(place + 0.03, aEnd), inStart: inAt, rate: 1, beat: 0.5, beats: 1,
                                mix: mix(choice, style, effects))
            }
            if style != .filter { style = .fade }
            let room = pin.room(aEnd: aEnd, period: 0.5, rate: 1, inAt: inAt)
            let half = choice.isAutomaticLength ? FlowPin.longest(aEnd < 90 ? 8 : 16, room: room) : min(choice.beats, room)
            return FlowPlan(style: style, outStart: place, outEnd: min(place + Double(half) * 0.5, aEnd), inStart: inAt, rate: 1, beat: 0.5, beats: half,
                            mix: mix(choice, style, effects))
        }
        guard let gridA else {
            // No beat to cut on: a fade over about as long as the beats asked for would last at 120 BPM. Automatic doesn't wait
            // until the song has faded away by itself.
            var aEnd = aEnd
            if choice.style == .auto, choice.outShift == 0, let measured = a.tail, earliest == nil { aEnd = min(aEnd, loudUntil(measured, aEnd: aEnd) + 4) }
            guard style == .fade || style == .filter else { return nil }
            let shift = min(0, Double(choice.outShift) * 0.5)
            // (The place in A was passed: the one chosen in B counts all the same.)
            let inAt = pin?.into ?? max(0, b.lead + Double(choice.inShift) * 0.5)
            let beats = min(choice.isAutomaticLength ? fadeBeats(a: a, aEnd: aEnd, shift: shift) : choice.beats,
                            pin?.room(aEnd: aEnd, period: 0.5, rate: 1, inAt: inAt) ?? .max)
            let length = Double(beats) * 0.5
            guard aEnd + shift > length + 1 else { return nil }
            var fadeStart = aEnd + shift - length
            if let earliest, fadeStart < earliest {
                fadeStart = earliest
                guard aEnd + shift - fadeStart >= 1 else { return nil }
            }
            return FlowPlan(style: style, outStart: fadeStart, outEnd: aEnd + shift, inStart: inAt, rate: 1, beat: 0.5,
                            beats: max(1, Int(((aEnd + shift - fadeStart) / 0.5).rounded())), mix: mix(choice, style, effects))
        }

        let lastA = gridA.beat(atOrBefore: aEnd - 0.05)
        // B's first bar with sound, or the beat at the place chosen in it.
        let firstB = gridB.map { grid in
            pin?.into.map { FlowPin.nearest(grid, $0) } ?? grid.barStart(atOrAfter: max(0, grid.beat(atOrAfter: b.lead - 0.02)))
        } ?? 0
        let bent = (style == .blend || style == .filter) && gridB != nil ? rate.map { abs($0 - 1) } : nil
        let matched = (style == .blend || style == .filter || style == .cut) && gridB != nil ? (rate ?? 1) : 1
        let beatA = pin?.out.map { FlowPin.nearest(gridA, $0) }
        let fits = pin?.room(aEnd: aEnd, period: gridA.period, rate: matched, inAt: gridB?.time(ofBeat: firstB) ?? b.lead)
        var n = style == .cut ? 0
            : choice.isAutomaticLength ? autoBeats(style: style, gridA: gridA, last: lastA, gridB: gridB, firstB: firstB, bend: bent, start: beatA, room: fits)
            : min(picked(choice, last: beatA == nil ? lastA : nil), fits ?? .max)
        guard beatA != nil || lastA > n + 4 else { return nil }
        var startA = beatA ?? gridA.barStart(atOrBefore: lastA - max(n, 4))
        if beatA == nil {
            // A long quiet outro: start the mix where it starts (and leave A before its end) instead of waiting it out.
            if let outro = outroStart(gridA, last: lastA), outro < startA, outro >= 0 { startA = gridA.barStart(atOrAfter: outro) }
            // Moved in the editor: as far as the song (and what was measured of it) allows.
            if choice.outShift != 0 { startA = max(0, min(lastA - max(n, 1), startA + choice.outShift)) }
            guard startA >= 0 else { return nil }
        }
        // Too late for that bar: the first bar from `earliest`, with the beats left before A's last one.
        if let earliest, gridA.time(ofBeat: startA) < earliest {
            startA = gridA.barStart(atOrAfter: gridA.beat(atOrAfter: earliest))
            let least = min(n, 4)
            if n > 0 { n = min(n, lastA - startA) }
            if (style == .cut ? startA > lastA : n < least) { return nil }
        }

        // B: its first bar with sound, or later, so that its full sound arrives as A leaves.
        var startB = 0
        var inStart = b.lead
        if let into = pin?.into {
            // As chosen.
            inStart = into
        } else if let gridB {
            startB = firstB
            if let drop = dropStart(gridB, from: startB), drop - n > startB { startB = gridB.barStart(atOrAfter: drop - n) }
            if choice.inShift != 0 { startB = max(0, startB + choice.inShift) }
            inStart = gridB.time(ofBeat: startB)
        } else if choice.inShift != 0 {
            inStart += Double(choice.inShift) * gridA.period
        }
        let outStart = pin?.out ?? gridA.time(ofBeat: startA)
        let outEnd = style == .cut ? outStart + 0.03 : beatA != nil ? outStart + Double(n) * gridA.period : gridA.time(ofBeat: startA + n)
        return FlowPlan(style: style, outStart: outStart, outEnd: min(outEnd, aEnd), inStart: max(0, inStart),
                        rate: matched, beat: gridA.period, beats: max(1, n), mix: mix(choice, style, effects))
    }

    /// The length someone picked. At A's end, one that isn't among the lengths of old and is longer than what was measured of
    /// A takes what there is. `last`: A's last beat; nil: it is left at a chosen place.
    private static func picked(_ choice: TransitionChoice, last: Int?) -> Int {
        guard let last, choice.knownBeats != choice.beats else { return choice.beats }
        return max(1, min(choice.beats, last - 12))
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
    private static func chosen(a: FlowInfo, b: FlowInfo, gridA: BeatGrid, gridB: BeatGrid?, aEnd: TimeInterval, pace: FlowPace,
                               choice: TransitionChoice, effects: Bool, earliest: TimeInterval?, recent: [FlowRecipe]?, pin: FlowPin?,
                               onlyKept: Bool) -> FlowPlan? {
        let last = gridA.beat(atOrBefore: aEnd - 0.05)
        guard let c = FlowChooser.choose(a: a, b: b, gridA: gridA, gridB: gridB, aEnd: aEnd, rate: pace.match, beatsOfB: pace.beatsOfB,
                                         beats: choice.isAutomaticLength ? 0 : picked(choice, last: pin?.out == nil ? last : nil), effects: effects,
                                         earliest: earliest.map { gridA.beat(atOrAfter: $0) }, recent: recent, pin: pin, onlyKept: onlyKept, onBeat: pace.isAsked) else { return nil }
        // Moved in the editor: as far as the song (and what was measured of it) allows.
        let start = choice.outShift == 0 ? c.start : max(0, min(last - max(c.beats, 1), c.start + choice.outShift))
        let inStart = pin?.into ?? gridB.map { $0.time(ofBeat: max(0, c.entryB + choice.inShift)) }
            ?? (c.entryAt ?? b.lead) + Double(choice.inShift) * gridA.period
        let outStart = pin?.out ?? gridA.time(ofBeat: start)
        let outEnd = c.beats == 0 ? outStart + 0.03 : pin?.out != nil ? outStart + Double(c.beats) * gridA.period : gridA.time(ofBeat: start + c.beats)
        let mix = FlowChooser.mix(c.recipe, opens: c.opens)
        var plan = FlowPlan(style: c.recipe.style, outStart: outStart, outEnd: min(outEnd, aEnd), inStart: max(0, inStart),
                            rate: c.recipe.isMatched ? pace.match ?? 1 : 1, beat: gridA.period, beats: max(1, c.beats), mix: effects ? mix : mix.volumeOnly)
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
    /// `start`: the beat at a place chosen in A: its beats from there count instead of its last ones. `room`: with a place in
    /// either song, the beats that fit: all of them when no length does.
    static func autoBeats(style: TransitionStyle, gridA: BeatGrid, last: Int, gridB: BeatGrid?, firstB: Int, bend: Double?,
                          start: Int? = nil, room: Int? = nil) -> Int {
        let options = TransitionChoice.beatOptions
        // What fits: the plan needs more than n + 4 beats of A.
        let fits = options.filter { (start != nil || last > $0 + 4) && $0 <= room ?? .max }
        guard let longest = fits.last else { return room.map { min($0, options[0]) } ?? options[0] }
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
        if start == nil, let outro = outroStart(gridA, last: last), outro >= 0 { add(upTo(last - outro), 4) }
        if let gridB, let drop = dropStart(gridB, from: max(0, firstB)) { add(upTo(drop - firstB), 4) }
        if let gridB, style == .blend || style == .filter {
            if isFull(gridA.energy, from: start ?? last - 16, to: start.map { $0 + 16 } ?? last), isFull(gridB.energy, from: firstB, to: firstB + 16) {
                add(8, 4)
                add(32, -2)
            } else if style == .blend, isSteady(gridA.energy, from: start ?? last - 32, to: start.map { $0 + 32 } ?? last),
                      isSteady(gridB.energy, from: firstB, to: firstB + 32) {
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
