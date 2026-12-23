import Foundation

// What a transition of Flow Experimental does, moment by moment. Port: windows/src/OpenMusic.Core/Playback/Flow/FlowScore.cs,
// same numbers.

/// The ways Flow Experimental brings one song into the next.
public enum FlowBlend: String, Codable, CaseIterable, Sendable, Hashable {
    /// Two songs that are alike melt into each other, all bands nearly together.
    case silk
    /// Keys and beats that fit: a long time together, the next song already under this one.
    case harmonic
    /// The next song comes without its bass; the bass is handed over on a bar.
    case bass
    /// This song dies away, the next one rises from the background.
    case floating
    /// Top, middle and bass change one after another.
    case layered
    /// The middle changes hands where nobody sings.
    case vocal
    /// This song's ending is heard to the end, the next one comes in under it.
    case outro
    /// A short plain crossfade: nothing more is needed, or would help.
    case invisible
    /// One song much louder than the other: the levels meet first.
    case bridge
    /// On one beat and short: tops together, the kicks change hands within a beat.
    case rhythm
    /// Songs that don't go together: this one leaves, a breath, the next one comes.
    case separation
    /// Calm music without a beat: very long, very slow.
    case ambient
}

/// When a band changes hands: the middle of it and how long before and after (0...1 of the transition).
public struct FlowTurn: Sendable, Equatable {
    public var at: Double
    public var width: Double

    public init(_ at: Double, _ width: Double) {
        self.at = at
        self.width = width
    }

    func toward(_ other: FlowTurn, _ part: Double) -> FlowTurn { FlowTurn(at + (other.at - at) * part, width + (other.width - width) * part) }

    /// How far it is at `p`, 0...1, without a corner at either end.
    func done(_ p: Double) -> Double { FlowScore.smooth((p - at + width) / (2 * max(1e-4, width))) }

    /// Moved and narrowed so that it begins and ends within the transition, `gap` included.
    func within(gap: Double, end: Double) -> FlowTurn {
        let half = abs(gap) / 2
        let width = min(self.width, max(0.01, (end - 2 * half) / 2))
        return FlowTurn(max(half + width, min(end - half - width, at)), width)
    }
}

/// A transition of Flow Experimental: when each band goes from this song (A) to the next (B). Both sides of a band move
/// together with equal power, so it is neither louder nor quieter in between; the bands together make a volume and a tone
/// (`FlowTone`) for each song. A begins untouched and ends silent, B the other way round.
///
/// The taps ask it on the audio thread: plain numbers only, nothing that allocates.
public struct FlowScore: Sendable, Equatable {
    public var blend: FlowBlend
    public var bass: FlowTurn
    public var lowMid: FlowTurn
    public var mid: FlowTurn
    public var presence: FlowTurn
    public var air: FlowTurn
    /// A leaves by so much later than B comes (negative: earlier), 0...1 of the transition.
    public var gap = 0.0
    /// How loud B's middle and top are already under A, 0...0.4.
    public var under = 0.0
    /// How much of A goes into the room as it leaves, 0...1, and how much of its width it loses.
    public var room = 0.0
    public var narrow = 0.0
    /// The two are turned down together in the middle by so much, 0...0.3 (where they would be too loud).
    public var ease = 0.0
    /// The level A goes to before it leaves, and the one B begins with (1: its own).
    public var settle = 1.0
    public var rise = 1.0

    public init(_ blend: FlowBlend, bass: FlowTurn, lowMid: FlowTurn, mid: FlowTurn, presence: FlowTurn, air: FlowTurn,
                gap: Double = 0, under: Double = 0, room: Double = 0, narrow: Double = 0) {
        self.blend = blend
        self.bass = bass
        self.lowMid = lowMid
        self.mid = mid
        self.presence = presence
        self.air = air
        self.gap = gap
        self.under = under
        self.room = room
        self.narrow = narrow
    }

    public func turn(_ band: Int) -> FlowTurn {
        switch band {
        case 0: bass
        case 1: lowMid
        case 2: mid
        case 3: presence
        default: air
        }
    }

    static func smooth(_ x: Double) -> Double {
        let x = max(0, min(1, x))
        return x * x * (3 - 2 * x)
    }

    /// How loud a band of A is at `p` (0...1 of the transition).
    public func levelA(_ band: Int, _ p: Double) -> Double {
        var turn = turn(band)
        turn.at += gap / 2
        let level = cos(turn.done(p) * Double.pi / 2)
        return level * shared(p) * (1 + (settle - 1) * Self.smooth(p * 2))
    }

    /// How loud a band of B is.
    public func levelB(_ band: Int, _ p: Double) -> Double {
        var turn = turn(band)
        turn.at -= gap / 2
        var level = sin(turn.done(p) * Double.pi / 2)
        if under > 0, band > 0 { level = (level * level + (1 - level * level) * under * under * Self.smooth(p / 0.35)).squareRoot() }
        return level * shared(p) * (rise + (1 - rise) * Self.smooth(p * 1.6 - 0.6))
    }

    private func shared(_ p: Double) -> Double {
        guard ease > 0 else { return 1 }
        let s = sin(max(0, min(1, p)) * Double.pi)
        return 1 - ease * s * s
    }

    /// Both songs' effects at `p`.
    public func fx(_ p: Double) -> (a: FlowFX, b: FlowFX) {
        var a = FlowFX(), b = FlowFX()
        if p <= 0 { b.gain = 0; return (a, b) }
        if p >= 1 { a.gain = 0; return (a, b) }
        let (gainA, toneA) = Self.split(levelA(0, p), levelA(1, p), levelA(2, p), levelA(3, p), levelA(4, p))
        let (gainB, toneB) = Self.split(levelB(0, p), levelB(1, p), levelB(2, p), levelB(3, p), levelB(4, p))
        a.gain = Float(gainA)
        a.tone = toneA
        a.width = Float(1 - narrow * Self.smooth((1 - gainA) * 1.5))
        if room > 0 {
            // The room rings on behind the song: the volume stays up for it, and closes at the very end.
            a.gain = Float(1 - Self.smooth((p - 0.94) / 0.06))
            a.body = Float(gainA)
            a.room = Float(room * 2 * gainA.squareRoot() * (1 - gainA))
        }
        b.gain = Float(gainB)
        b.tone = toneB
        return (a, b)
    }

    /// Five levels as a volume and what is left of each band against it.
    private static func split(_ bass: Double, _ lowMid: Double, _ mid: Double, _ presence: Double, _ air: Double) -> (gain: Double, tone: FlowTone) {
        let gain = max(bass, max(lowMid, max(mid, max(presence, air))))
        guard gain > 1e-3 else { return (gain, .flat) }
        return (gain, FlowTone(bass: Float(bass / gain), lowMid: Float(lowMid / gain), mid: Float(mid / gain), presence: Float(presence / gain), air: Float(air / gain)))
    }

    /// This song audibly loses some of its width, or goes into a room, as it leaves (the editor says so).
    public var narrows: Bool { narrow >= 0.01 }
    public var leavesIntoRoom: Bool { room >= 0.01 }

    /// Only what the volume can do.
    var volumeOnly: FlowScore {
        var score = self
        (score.bass, score.lowMid, score.presence, score.air) = (mid, mid, mid, mid)
        (score.under, score.room, score.narrow) = (0, 0, 0)
        return score
    }
}
