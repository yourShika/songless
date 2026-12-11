import Foundation

/// How one song goes into the next.
public enum TransitionStyle: String, Codable, CaseIterable, Sendable, Hashable {
    /// Flow picks: Blend when the beats can be matched, Echo Out when they can't, a plain fade without a beat.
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

/// A transition someone picked: its style and how many beats it takes (4, 8, 16 or 32), and, from the editor, how far
/// it was moved from where Flow would put it: `outShift` beats later (negative: earlier) in the song that ends,
/// `inShift` beats later into the song that starts.
public struct TransitionChoice: Codable, Sendable, Hashable {
    public var style: TransitionStyle
    public var beats: Int
    public var outShift: Int
    public var inShift: Int
    /// Picked part by part in the editor (volume, EQ, filter, effect); nil: what the style does.
    public var mix: TransitionMix?

    public init(style: TransitionStyle = .auto, beats: Int = 16, outShift: Int = 0, inShift: Int = 0, mix: TransitionMix? = nil) {
        self.style = style
        self.beats = beats
        self.outShift = outShift
        self.inShift = inShift
        self.mix = mix
    }

    private enum CodingKeys: String, CodingKey { case style, beats, outShift, inShift, mix }

    public init(from decoder: any Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        style = try c.decode(TransitionStyle.self, forKey: .style)
        beats = try c.decode(Int.self, forKey: .beats)
        outShift = try c.decodeIfPresent(Int.self, forKey: .outShift) ?? 0
        inShift = try c.decodeIfPresent(Int.self, forKey: .inShift) ?? 0
        mix = try? c.decodeIfPresent(TransitionMix.self, forKey: .mix)
    }

    public func encode(to encoder: any Encoder) throws {
        var c = encoder.container(keyedBy: CodingKeys.self)
        try c.encode(style, forKey: .style)
        try c.encode(beats, forKey: .beats)
        if outShift != 0 { try c.encode(outShift, forKey: .outShift) }
        if inShift != 0 { try c.encode(inShift, forKey: .inShift) }
        if let mix { try c.encode(mix, forKey: .mix) }
    }

    public static let beatOptions = [4, 8, 16, 32]
}

/// What Flow knows about one song: the beat at its start and at its end, where its sound starts, and its length.
public struct FlowInfo: Codable, Sendable, Hashable {
    public var intro: BeatGrid?
    public var tail: BeatGrid?
    /// Seconds of silence before the first sound.
    public var lead: TimeInterval
    public var length: TimeInterval?

    public init(intro: BeatGrid?, tail: BeatGrid?, lead: TimeInterval, length: TimeInterval?) {
        self.intro = intro
        self.tail = tail
        self.lead = lead
        self.length = length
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

    public init() {}
    public static let neutral = FlowFX()
}

/// When and how the current song (A) hands over to the next (B): B starts at `inStart` in its own time at the moment
/// A reaches `outStart`, plays at `rate` until A is gone at `outEnd`, then eases back to its own tempo.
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

    public var length: TimeInterval { outEnd - outStart }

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
        if style == .cut {
            var a = FlowFX(), b = FlowFX()
            a.gain = 0
            b.gain = 1
            return (a, b)
        }
        return layers(at: t).fx
    }

    /// Each part of the transition `t` seconds after `outStart`.
    public func layers(at t: TimeInterval) -> FlowLayers {
        let n = Double(max(1, beats))
        let sp = max(0, min(n, t / max(0.01, beat)))  // beats into the transition
        return mix.layers(beatsIn: sp, of: n, beat: beat)
    }
}

public enum FlowPlanner {
    /// The most B's tempo is bent to meet A's (and eased back afterwards).
    public static let maxBend = 0.08

    /// What is known of a song that couldn't be measured (or isn't yet): no beat, sound from its start.
    public static let unmeasured = FlowInfo(intro: nil, tail: nil, lead: 0, length: nil)

    /// The plan for A (ending, quiet from `aEnd` on) into B, or nil when it can't be timed (no beat at A's end for
    /// the beat-bound styles, or not enough of A analyzed).
    /// `effects`: filters and echo can be applied to both songs (otherwise only volume and tempo).
    /// `earliest`: the transition starts no sooner (in A's time), on the first bar from there, shortened to what is left
    /// of A; for a start that was missed (a seek past it, a start that came too late). Nil when not even 4 beats are left.
    public static func plan(a: FlowInfo, b: FlowInfo, aEnd: TimeInterval, choice: TransitionChoice, effects: Bool = true,
                            earliest: TimeInterval? = nil) -> FlowPlan? {
        let gridA = a.tail.flatMap { $0.isTrusted ? $0 : nil }
        let gridB = b.intro.flatMap { $0.isTrusted ? $0 : nil }
        // B's tempo against A's, B counted in halves or doubles when that is closer.
        var rate: Double?
        if let gridA, let gridB {
            let ratios = [0.5, 1, 2].map { gridA.bpm / (gridB.bpm * $0) }
            if let r = ratios.min(by: { abs(log($0)) < abs(log($1)) }), abs(r - 1) <= maxBend { rate = r }
        }
        var style = choice.style
        if style == .auto { style = rate != nil ? .blend : (gridA != nil ? .echo : .fade) }
        if style == .blend, rate == nil { style = gridA != nil ? .filter : .fade }
        // Without effects the filter and the echo become a plain mix (beat-matched when it can be).
        if !effects, style == .filter || style == .echo { style = rate != nil ? .blend : .fade }
        guard let gridA else {
            // No beat to cut on: a fade over about as long as the beats asked for would last at 120 BPM.
            guard style == .fade || style == .filter else { return nil }
            let length = Double(choice.beats) * 0.5
            let shift = min(0, Double(choice.outShift) * 0.5)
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

        var n = style == .cut ? 0 : max(4, choice.beats)
        let lastA = gridA.beat(atOrBefore: aEnd - 0.05)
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
            startB = gridB.barStart(atOrAfter: max(0, gridB.beat(atOrAfter: b.lead - 0.02)))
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

    /// Where the transition out of A will be (its start and end in A's time), known from A alone: what B is only
    /// decides its style, tempo and where B comes in. Nil when it can't be timed.
    public static func outWindow(a: FlowInfo, aEnd: TimeInterval, choice: TransitionChoice, effects: Bool = true,
                                 earliest: TimeInterval? = nil) -> (start: TimeInterval, end: TimeInterval)? {
        plan(a: a, b: unmeasured, aEnd: aEnd, choice: choice, effects: effects, earliest: earliest).map { ($0.outStart, $0.outEnd) }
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
