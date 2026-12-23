import Foundation

// The bands of Flow Experimental. Port: windows/src/OpenMusic.Core/Playback/Flow/FlowShaper.cs (`FlowTone`).

/// How much of a song's five bands is heard, 0...1 each (1: as it is), on top of its volume. Flow Experimental hands songs
/// over band by band with it; Flow Classic leaves it flat.
public struct FlowTone: Sendable, Equatable {
    /// Under 150 Hz: kick, bass line, sub.
    public var bass: Float = 1
    /// 150 to 500 Hz: the body of voices, keys and guitars.
    public var lowMid: Float = 1
    /// 500 Hz to 2 kHz: melody and voice.
    public var mid: Float = 1
    /// 2 to 6 kHz: words, attack.
    public var presence: Float = 1
    /// Over 6 kHz: hats, breath, shine.
    public var air: Float = 1

    public init() {}

    public init(bass: Float, lowMid: Float, mid: Float, presence: Float, air: Float) {
        self.bass = bass
        self.lowMid = lowMid
        self.mid = mid
        self.presence = presence
        self.air = air
    }

    public static let flat = FlowTone()

    public var isFlat: Bool { bass >= 0.9995 && lowMid >= 0.9995 && mid >= 0.9995 && presence >= 0.9995 && air >= 0.9995 }

    public subscript(band: Int) -> Float {
        switch band {
        case 0: bass
        case 1: lowMid
        case 2: mid
        case 3: presence
        default: air
        }
    }
}

extension FlowFX {
    /// Flow Experimental's part leaves the sound as it is (`FlowShaper` has nothing to do).
    public var isFlat: Bool { tone.isFlat && width >= 0.9995 && room <= 0 && body >= 0.9995 }

    /// How much of the song's middle (500 Hz to 2 kHz) is let through, 0...1, for the editor's picture: the band Flow
    /// Experimental turns, and what Flow Classic's filters leave of it.
    public var middle: Double {
        func above(_ corner: Float) -> Double { max(0, min(1, log(Double(corner) / 500) / log(4))) }
        return Double(tone.mid) * (highPass > 0 ? 1 - above(highPass) : 1) * (lowPass > 0 ? above(lowPass) : 1)
    }

    /// Part of the way (0...1) from these settings back to untouched: volumes and bands straight, filters by their corners (a
    /// low-pass up to 20 kHz, a high-pass down to 20 Hz, then off), what goes into the echo and the room down; what they
    /// have rings on.
    public func glide(toNeutral part: Double) -> FlowFX {
        let p = Float(max(0, min(1, part)))
        guard p < 1 else { return .neutral }
        func up(_ x: Float) -> Float { x + (1 - x) * p }
        var fx = self
        fx.gain = up(gain)
        fx.dry = up(dry)
        if highPass >= 20 { fx.highPass = highPass * pow(20 / highPass, p) }
        if lowPass >= 20 { fx.lowPass = lowPass * pow(max(1, 20_000 / lowPass), p) }
        fx.echoSend = echoSend * (1 - p)
        fx.tone = FlowTone(bass: up(tone.bass), lowMid: up(tone.lowMid), mid: up(tone.mid), presence: up(tone.presence), air: up(tone.air))
        fx.width = up(width)
        fx.room = room * (1 - p)
        fx.body = up(body)
        return fx
    }
}
