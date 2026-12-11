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

    public init(style: TransitionStyle = .auto, beats: Int = 16, outShift: Int = 0, inShift: Int = 0) {
        self.style = style
        self.beats = beats
        self.outShift = outShift
        self.inShift = inShift
    }

    private enum CodingKeys: String, CodingKey { case style, beats, outShift, inShift }

    public init(from decoder: any Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        style = try c.decode(TransitionStyle.self, forKey: .style)
        beats = try c.decode(Int.self, forKey: .beats)
        outShift = try c.decodeIfPresent(Int.self, forKey: .outShift) ?? 0
        inShift = try c.decodeIfPresent(Int.self, forKey: .inShift) ?? 0
    }

    public func encode(to encoder: any Encoder) throws {
        var c = encoder.container(keyedBy: CodingKeys.self)
        try c.encode(style, forKey: .style)
        try c.encode(beats, forKey: .beats)
        if outShift != 0 { try c.encode(outShift, forKey: .outShift) }
        if inShift != 0 { try c.encode(inShift, forKey: .inShift) }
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

    public var length: TimeInterval { outEnd - outStart }

    public init(style: TransitionStyle, outStart: TimeInterval, outEnd: TimeInterval, inStart: TimeInterval, rate: Double,
                beat: TimeInterval, beats: Int) {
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
        var a = FlowFX(), b = FlowFX()
        let n = Double(max(1, beats))
        let sp = max(0, min(n, t / max(0.01, beat)))  // beats into the transition
        let p = sp / n
        func ease(_ x: Double) -> Float { Float(x * x * (3 - 2 * x)) }
        func clamp(_ x: Double) -> Double { max(0, min(1, x)) }
        switch style {
        case .blend, .auto:
            // B comes in without its bass, the bass lines swap on the middle bar (over half a beat), then A leaves.
            let swap = clamp((sp - n / 2) / 0.5)
            b.gain = Float(sin(clamp(p / 0.5) * .pi / 2))
            b.highPass = Float(220 * (1 - swap))
            a.highPass = Float(220 * swap)
            a.gain = Float(cos(clamp((p - 0.5) / 0.5) * .pi / 2))
            // A's top end closes in the last quarter so the two don't clash.
            let close = clamp((p - 0.75) / 0.25)
            a.lowPass = close > 0 ? Float(18000 * pow(2000 / 18000, close)) : 0
        case .filter:
            a.lowPass = Float(18000 * pow(250 / 18000, p))
            a.gain = Float(cos(clamp((p - 0.6) / 0.4) * .pi / 2))
            b.highPass = p < 1 ? Float(1800 * pow(20 / 1800, p)) : 0
            b.gain = Float(sin(clamp(p / 0.6) * .pi / 2))
        case .echo:
            // A's last beat feeds the echo; A itself is gone after that beat, the echo fades over the rest.
            a.echoDelay = Float(beat)
            a.echoSend = sp < 1 ? 1 : 0
            a.echoFeedback = Float(0.55 * (1 - clamp((sp - 1) / max(1, n - 1)) * 0.5))
            a.dry = sp < 1 ? Float(1 - sp) : 0
            a.gain = Float(cos(clamp((p - 0.6) / 0.4) * .pi / 2))
            a.highPass = Float(180 * clamp(sp / 2))
            b.gain = ease(clamp(sp / 2))
        case .cut:
            a.gain = 0
            b.gain = 1
        case .fade:
            a.gain = Float(cos(p * .pi / 2))
            b.gain = Float(sin(p * .pi / 2))
        }
        return (a, b)
    }
}

public enum FlowPlanner {
    /// The most B's tempo is bent to meet A's (and eased back afterwards).
    public static let maxBend = 0.08

    /// The plan for A (ending, quiet from `aEnd` on) into B, or nil when it can't be timed (no beat at A's end for
    /// the beat-bound styles, or not enough of A analyzed).
    /// `effects`: filters and echo can be applied to both songs (otherwise only volume and tempo).
    public static func plan(a: FlowInfo, b: FlowInfo, aEnd: TimeInterval, choice: TransitionChoice, effects: Bool = true) -> FlowPlan? {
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
            return FlowPlan(style: style, outStart: aEnd + shift - length, outEnd: aEnd + shift,
                            inStart: max(0, b.lead + Double(choice.inShift) * 0.5), rate: 1, beat: 0.5, beats: choice.beats)
        }

        let n = style == .cut ? 0 : max(4, choice.beats)
        let lastA = gridA.beat(atOrBefore: aEnd - 0.05)
        guard lastA > n + 4 else { return nil }
        var startA = gridA.barStart(atOrBefore: lastA - max(n, 4))
        // A long quiet outro: start the mix where it starts (and leave A before its end) instead of waiting it out.
        if let outro = outroStart(gridA, last: lastA), outro < startA, outro >= 0 { startA = gridA.barStart(atOrAfter: outro) }
        // Moved in the editor: as far as the song (and what was measured of it) allows.
        if choice.outShift != 0 { startA = max(0, min(lastA - max(n, 1), startA + choice.outShift)) }
        guard startA >= 0 else { return nil }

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
                        rate: matched, beat: gridA.period, beats: max(1, n))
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
