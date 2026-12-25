import Foundation

// How fast the next song plays in a transition, and the editor's row for it. Port:
// windows/src/OpenMusic.Core/Playback/Flow/TransitionTempo.cs; both run Fixtures/transition-tempo.json.

/// How the next song's tempo goes with this one's, for the planner: what the two beats say, and what the listener picked. All of
/// it against the tempo the next song plays at otherwise.
struct FlowPace: Sendable, Equatable {
    /// What brings it on this one's beat; nil: too far apart, or no beat in one of them. By this the way, the length and the places
    /// are weighed.
    var match: Double?
    /// Its beats that go by on one of this one's then (half and double time).
    var beatsOfB = 1.0
    /// What it runs at whatever way is taken. Nil: nothing was picked, the way decides. (A cut has no overlap, so there is nothing
    /// to set: at most it goes as with nothing picked.)
    var set: Double?
    /// The listener wants it on the beat, however far apart.
    var isAsked = false

    /// A tempo set so near the matching one counts as that: nobody hears the difference, and the beats meet.
    private static let near = 0.001

    /// The next song runs at another tempo than this one's beat, as the listener set it.
    var isFree: Bool { self.set != nil && !isAsked }

    /// `a`: the beat it is brought on, nil without a trusted one.
    static func of(_ choice: TransitionChoice, _ a: BeatGrid?, _ b: BeatGrid?) -> FlowPace {
        let picked = choice.tempoMatch ? nil : choice.tempoRate
        guard let (ratio, beats) = ratio(a, b) else { return FlowPace(set: picked) }
        if choice.tempoMatch || picked.map({ counts($0, as: ratio) }) == true { return FlowPace(match: ratio, beatsOfB: beats, set: ratio, isAsked: true) }
        return FlowPace(match: abs(ratio - 1) <= FlowPlanner.maxBend ? ratio : nil, beatsOfB: beats, set: picked)
    }

    /// By the beats the Tempo row counts with (at a chosen place the one there), for songs that play at a tempo of their own.
    static func of(_ choice: TransitionChoice, _ a: FlowInfo, _ b: FlowInfo, rateA: Double, rateB: Double) -> FlowPace {
        of(choice, (choice.outAt == nil ? a.tail : a.place)?.heard(at: rateA), (choice.inAt == nil ? b.intro : b.place)?.heard(at: rateB))
    }

    /// What brings `b` on the beat of `a`, counted in halves or doubles when that is closer. Nil without a beat in both, and for
    /// two so far apart that not even that brings them within what a song is bent.
    static func ratio(_ a: BeatGrid?, _ b: BeatGrid?) -> (rate: Double, beatsOfB: Double)? {
        guard let a, a.isTrusted, a.bpm > 0, let b, b.isTrusted, b.bpm > 0 else { return nil }
        var best = Double.nan, beats = 1.0
        for times in [0.5, 1, 2] {
            let r = a.bpm / (b.bpm * times)
            if best.isNaN || abs(log(r)) < abs(log(best)) { (best, beats) = (r, 1 / times) }
        }
        return TransitionChoice.tempoRates.contains(best) ? (best, beats) : nil
    }

    /// Whether a rate is as good as the matching one.
    static func counts(_ rate: Double, as match: Double) -> Bool { abs(rate / match - 1) <= near }
}

extension FlowPlan {
    /// The plan at the tempo the listener set.
    func at(_ pace: FlowPace) -> FlowPlan {
        guard let set = pace.set else { return self }
        var plan = self
        if style != .cut {
            (plan.rate, plan.runsFree) = (set, pace.isFree)
        } else if !pace.isAsked || abs(rate - 1) > FlowPlanner.maxBend {
            // (Matched it goes as Flow has it, which bends it no further than unasked.)
            plan.rate = 1
        }
        return plan
    }
}

/// What the Tempo row picks: `TransitionChoice.tempoMatch` and `tempoRate`.
public struct TempoPick: Sendable, Hashable {
    public var match: Bool
    public var rate: Double?

    public init(match: Bool, rate: Double?) {
        self.match = match
        self.rate = rate
    }

    /// Flow bends the next song where the two are near enough.
    public static let automatic = TempoPick(match: false, rate: nil)
    /// Match the Beat.
    public static let onBeat = TempoPick(match: true, rate: nil)
    /// Own Tempo: not bent.
    public static let own = TempoPick(match: false, rate: 1)
}

/// Which line of the row's menu is checked.
public enum TempoMode: String, Sendable, Hashable {
    case automatic, match, own
    /// A tempo set by the listener: none of the three.
    case set
}

/// The Tempo row of the transition editor: what it shows, and what - and + make of it. It counts in BPM as heard, or in percent
/// where the next song has no beat to count. On the way it stops at the tempo that meets this song's beat, which is kept as Match
/// the Beat, and at the next song's own.
public struct TempoRow: Sendable, Hashable {
    /// How fast the next song plays in the transition, of its own tempo.
    public let rate: Double
    /// Its own tempo as heard (BPM); nil: no beat is known.
    public let own: Double?
    /// The rate that meets this song's beat; nil: there is none, and Match the Beat is off.
    public let match: Double?
    public let mode: TempoMode
    /// Not for a cut, which has no overlap.
    public let canChange: Bool

    /// A bend up to here nobody hears.
    private static let hair = 0.0005

    /// - Parameters:
    ///   - shown: the plan shown; nil: none yet.
    ///   - a, b: what is measured of the songs, with the pieces around their places.
    ///   - rateA, rateB: the tempos the listener plays the songs at.
    public init(_ choice: TransitionChoice, shown: FlowPlan?, a: FlowInfo, b: FlowInfo, rateA: Double = 1, rateB: Double = 1) {
        self.init(choice, shown: shown, a: choice.outAt == nil ? a.tail : a.place, b: choice.inAt == nil ? b.intro : b.place, rateA: rateA, rateB: rateB)
    }

    /// `a`, `b`: this song's beat where it is left, and the next one's where it comes in, as measured.
    init(_ choice: TransitionChoice, shown: FlowPlan?, a: BeatGrid?, b: BeatGrid?, rateA: Double, rateB: Double) {
        let match = FlowPace.ratio(a?.heard(at: rateA), b?.heard(at: rateB))?.rate
        let isCut = shown?.style == .cut
        let bent = shown.map { $0.rate / rateB } ?? 1
        // Without a beat in both, Match the Beat is as automatic.
        var (rate, mode) = (bent, TempoMode.automatic)
        if choice.tempoMatch {
            if let match { (rate, mode) = (match, .match) }
        } else if let picked = choice.tempoRate {
            if picked == 1 {
                (rate, mode) = (1, .own)
            } else if let match, FlowPace.counts(picked, as: match) {
                (rate, mode) = (match, .match)
            } else {
                (rate, mode) = (picked, .set)
            }
        }
        self.rate = isCut ? bent : rate
        own = b.flatMap { $0.isTrusted && $0.bpm > 0 ? $0.bpm * rateB : nil }
        self.match = match
        self.mode = mode
        canChange = !isCut
    }

    /// The number to show: BPM, or by how many percent it is bent; one decimal, and that only where it isn't whole.
    public var value: Double { tenths(rate) / 10 }

    /// Counted in percent, with its sign.
    public var isPercent: Bool { own == nil }

    /// The next song's own tempo to show before the arrow ("90 → 126 BPM"). Nil: it isn't bent, or has no beat.
    public var from: Double? { own != nil && abs(rate - 1) > Self.hair && tenths(1) != tenths(rate) ? tenths(1) / 10 : nil }

    /// - and + have somewhere to go.
    public var canLower: Bool { canChange && rate > TransitionChoice.tempoRates.lowerBound + 1e-9 }
    public var canRaise: Bool { canChange && rate < TransitionChoice.tempoRates.upperBound - 1e-9 }

    /// - (`up` false) or +: one BPM or percent on, to a whole one, or to the matching tempo or the song's own where that comes
    /// first. `fine`: by a tenth.
    public func step(up: Bool, fine: Bool = false) -> TempoPick {
        guard up ? canRaise : canLower else { return picked }
        let d = up ? 1.0 : -1.0
        // (counted on from the number that is seen; a tenth may still be as good as the matching tempo it leaves: further then)
        var to = fine ? tenths(rate) + d : (value + d).rounded() * 10
        while isOnBeat(rate), isOnBeat(rate(ofTenths: to)) { to += fine ? d : 10 * d }
        var stop: Double?
        for at in [match, 1] {
            // One it stands on isn't on the way, nor one like the matching tempo beside that.
            guard let at, tenths(at) != tenths(rate), (at - rate) * d > 0, !(isOnBeat(at) && (isOnBeat(rate) || at != match)) else { continue }
            if (rate(ofTenths: to) - at) * d < 0, tenths(at) != to, !(at == match && isOnBeat(rate(ofTenths: to))) { continue }
            if stop.map({ (at - $0) * d < 0 }) ?? true { stop = at }
        }
        return kept(stop ?? rate(ofTenths: to))
    }

    /// A number typed in: BPM, or percent. As near as it can be had; nil: not a number.
    public func typed(_ value: Double) -> TempoPick? {
        guard value.isFinite else { return nil }
        guard canChange else { return picked }
        let to = (value * 10).rounded()
        // (what shows the same as a tempo to stop at is that one)
        return kept(match.flatMap { tenths($0) == to ? $0 : nil } ?? (tenths(1) == to ? 1 : rate(ofTenths: to)))
    }

    /// What is picked now.
    private var picked: TempoPick {
        switch mode {
        case .automatic: .automatic
        case .match: .onBeat
        case .own, .set: TempoPick(match: false, rate: rate)
        }
    }

    private func isOnBeat(_ rate: Double) -> Bool { match.map { FlowPace.counts(rate, as: $0) } ?? false }

    private func kept(_ rate: Double) -> TempoPick {
        let limits = TransitionChoice.tempoRates
        let rate = TransitionChoice.allowed(max(limits.lowerBound, min(limits.upperBound, rate))) ?? 1
        return isOnBeat(rate) ? .onBeat : TempoPick(match: false, rate: rate)
    }

    /// A rate in tenths of what the row counts, and back.
    private func tenths(_ rate: Double) -> Double { ((own.map { $0 * rate } ?? (rate - 1) * 100) * 10).rounded() + 0 }
    private func rate(ofTenths tenths: Double) -> Double { own.map { tenths / 10 / $0 } ?? 1 + tenths / 1000 }
}
