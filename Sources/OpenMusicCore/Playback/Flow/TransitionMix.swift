import Foundation

/// A transition taken apart, as the editor's pages show it: how the two volumes move, what happens to the bass (EQ),
/// which filters sweep, and an effect. Every style is one of these (`of(_:)`); a customized one is kept with the choice.
public struct TransitionMix: Codable, Sendable, Hashable {
    public enum Volume: String, Codable, CaseIterable, Sendable, Hashable {
        /// The next song rises over the first half, this one falls over the second (equal power).
        case seamless
        /// Both move over the whole transition, equal power.
        case even
        /// Both at full volume; this one stops at the end.
        case overlap
        /// Straight lines in and out.
        case linear
        /// The next song at full volume at once; this one fades out.
        case hardIn
        /// The next song fades in; this one plays on and stops at the end.
        case hardOut
        /// The next song early, this one late.
        case earlyLate
        /// The next song within two beats, this one late.
        case quickIn
    }

    public enum EQ: String, Codable, CaseIterable, Sendable, Hashable {
        case none
        /// The bass lines swap on the middle bar.
        case swapMiddle
        /// The bass lines swap at the end.
        case swapEnd
        /// The bass lines swap at the start.
        case swapStart
        /// Bass, mids and highs hand over one after another.
        case gradual
        /// This song's bass goes within a beat; the next one's is there from the start.
        case quickCut
    }

    public enum Filter: String, Codable, CaseIterable, Sendable, Hashable {
        case none
        /// This song closes through a falling low-pass.
        case lowPassOut
        /// The next song opens through a rising low-pass.
        case lowPassIn
        case lowPassBoth
        /// This song thins out through a rising high-pass.
        case highPassOut
        /// The next song opens from thin to full.
        case highPassIn
        case lowPassOutHighPassIn
        case lowPassInHighPassOut
        /// This song's top end closes in the last quarter.
        case closeLate
    }

    public enum Effect: String, Codable, CaseIterable, Sendable, Hashable {
        case none
        /// This song's last beat repeats and fades as an echo.
        case echo
    }

    public var volume: Volume
    public var eq: EQ
    public var filter: Filter
    public var effect: Effect

    public init(volume: Volume = .even, eq: EQ = .none, filter: Filter = .none, effect: Effect = .none) {
        self.volume = volume
        self.eq = eq
        self.filter = filter
        self.effect = effect
    }

    /// What each style does.
    public static func of(_ style: TransitionStyle) -> TransitionMix {
        switch style {
        case .auto, .blend: TransitionMix(volume: .seamless, eq: .swapMiddle, filter: .closeLate)
        case .filter: TransitionMix(volume: .earlyLate, filter: .lowPassOutHighPassIn)
        case .echo: TransitionMix(volume: .quickIn, effect: .echo)
        case .cut, .fade: TransitionMix(volume: .even)
        }
    }

    /// Only what can be played without effects (volume).
    public var volumeOnly: TransitionMix { TransitionMix(volume: volume) }

    // Unknown values from a newer version fall back instead of dropping the choice.
    private enum CodingKeys: String, CodingKey { case volume, eq, filter, effect }

    public init(from decoder: any Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        volume = (try? c.decode(Volume.self, forKey: .volume)) ?? .even
        eq = (try? c.decode(EQ.self, forKey: .eq)) ?? .none
        filter = (try? c.decode(Filter.self, forKey: .filter)) ?? .none
        effect = (try? c.decode(Effect.self, forKey: .effect)) ?? .none
    }
}

/// Each part of a transition at one moment, apart (the editor draws them one at a time) and together (`fx`).
public struct FlowLayers: Sendable {
    public var volumeA: Float = 1
    public var volumeB: Float = 1
    public var eqA = FlowFX(), eqB = FlowFX()
    public var filterA = FlowFX(), filterB = FlowFX()
    /// The echo on this song (send, feedback, delay, dry), and the bass it takes out under it.
    public var effectA = FlowFX()

    /// The two songs' effect settings.
    public var fx: (a: FlowFX, b: FlowFX) {
        var a = FlowFX(), b = FlowFX()
        a.gain = volumeA
        b.gain = volumeB
        a.highPass = max(eqA.highPass, filterA.highPass, effectA.highPass)
        b.highPass = max(eqB.highPass, filterB.highPass)
        a.lowPass = Self.lowest(eqA.lowPass, filterA.lowPass)
        b.lowPass = Self.lowest(eqB.lowPass, filterB.lowPass)
        a.dry = effectA.dry
        a.echoSend = effectA.echoSend
        a.echoFeedback = effectA.echoFeedback
        a.echoDelay = effectA.echoDelay
        return (a, b)
    }

    /// The lower of two low-pass corners, 0 meaning off.
    static func lowest(_ x: Float, _ y: Float) -> Float {
        if x <= 0 { return y }
        if y <= 0 { return x }
        return min(x, y)
    }
}

extension TransitionMix {
    /// The parts `sp` beats into a transition of `n` beats of `beat` seconds.
    func layers(beatsIn sp: Double, of n: Double, beat: TimeInterval) -> FlowLayers {
        var l = FlowLayers()
        let p = sp / n
        func ease(_ x: Double) -> Float { Float(x * x * (3 - 2 * x)) }
        func clamp(_ x: Double) -> Double { max(0, min(1, x)) }
        // Near the end of the transition, in beats (a short stop instead of a cut that clicks).
        let endFall = clamp((sp - (n - 0.5)) / 0.5)

        switch volume {
        case .seamless:
            l.volumeB = Float(sin(clamp(p / 0.5) * .pi / 2))
            l.volumeA = Float(cos(clamp((p - 0.5) / 0.5) * .pi / 2))
        case .even:
            l.volumeA = Float(cos(p * .pi / 2))
            l.volumeB = Float(sin(p * .pi / 2))
        case .overlap:
            l.volumeB = ease(clamp(sp / 0.5))
            l.volumeA = Float(1 - endFall)
        case .linear:
            l.volumeA = Float(1 - p)
            l.volumeB = Float(p)
        case .hardIn:
            l.volumeB = ease(clamp(sp / 0.25))
            l.volumeA = Float(cos(p * .pi / 2))
        case .hardOut:
            l.volumeB = Float(sin(p * .pi / 2))
            l.volumeA = Float(1 - endFall)
        case .earlyLate:
            l.volumeA = Float(cos(clamp((p - 0.6) / 0.4) * .pi / 2))
            l.volumeB = Float(sin(clamp(p / 0.6) * .pi / 2))
        case .quickIn:
            l.volumeA = Float(cos(clamp((p - 0.6) / 0.4) * .pi / 2))
            l.volumeB = ease(clamp(sp / 2))
        }

        func swap(at beatIndex: Double) {
            let s = clamp((sp - beatIndex) / 0.5)
            l.eqB.highPass = Float(220 * (1 - s))
            l.eqA.highPass = Float(220 * s)
        }
        switch eq {
        case .none: break
        case .swapMiddle: swap(at: n / 2)
        case .swapEnd: swap(at: max(0, n - 1))
        case .swapStart: swap(at: min(1, n / 4))
        case .gradual:
            // A loses its bass first, then its mids; B gains its highs first, then mids, then bass.
            l.eqA.highPass = p > 0 ? Float(20 * pow(2400 / 20, p)) : 0
            l.eqB.highPass = p < 1 ? Float(2400 * pow(20 / 2400, p)) : 0
        case .quickCut:
            l.eqA.highPass = Float(220 * clamp(sp / 0.5))
        }

        let lowOut = Float(18000 * pow(250 / 18000, p))
        let lowIn = p < 1 ? Float(250 * pow(18000 / 250, p)) : 0
        let highOut = p > 0 ? Float(20 * pow(1800 / 20, p)) : 0
        let highIn = p < 1 ? Float(1800 * pow(20 / 1800, p)) : 0
        switch filter {
        case .none: break
        case .lowPassOut: l.filterA.lowPass = lowOut
        case .lowPassIn: l.filterB.lowPass = lowIn
        case .lowPassBoth: l.filterA.lowPass = lowOut; l.filterB.lowPass = lowIn
        case .highPassOut: l.filterA.highPass = highOut
        case .highPassIn: l.filterB.highPass = highIn
        case .lowPassOutHighPassIn: l.filterA.lowPass = lowOut; l.filterB.highPass = highIn
        case .lowPassInHighPassOut: l.filterB.lowPass = lowIn; l.filterA.highPass = highOut
        case .closeLate:
            let close = clamp((p - 0.75) / 0.25)
            l.filterA.lowPass = close > 0 ? Float(18000 * pow(2000 / 18000, close)) : 0
        }

        if effect == .echo {
            // A's last beat feeds the echo; A itself is gone after that beat, the echo fades over the rest.
            l.effectA.echoDelay = Float(beat)
            l.effectA.echoSend = sp < 1 ? 1 : 0
            l.effectA.echoFeedback = Float(0.55 * (1 - clamp((sp - 1) / max(1, n - 1)) * 0.5))
            l.effectA.dry = sp < 1 ? Float(1 - sp) : 0
            l.effectA.highPass = Float(180 * clamp(sp / 2))
        }
        return l
    }
}
