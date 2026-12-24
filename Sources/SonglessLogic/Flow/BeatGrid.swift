import Foundation

// Flow: transitions that blend one song into the next like a mix — beats matched, bass swapped, filters swept.
// The grid is plain Swift (Foundation only) so the planning can be tested anywhere, Linux included; the analysis that
// finds it from PCM is `BeatAnalyzer`.

/// Where a piece of music's beats fall: a steady tempo and the time of one beat, plus how loud each beat is.
public struct BeatGrid: Codable, Sendable, Hashable {
    /// Beats per minute.
    public var bpm: Double
    /// Time (s, in the song) of a beat, the first one in the analyzed piece.
    public var firstBeat: TimeInterval
    /// Index of a beat that starts a bar (0...3), counted from `firstBeat`.
    public var barPhase: Int
    /// How clearly the beat stands out, 0...1. Below `minConfidence` the grid isn't trusted.
    public var confidence: Double
    /// Loudness of each beat from `firstBeat` on (RMS, 0...1), for finding intros and outros.
    public var energy: [Float]
    /// Loudness of each beat's bass (below 150 Hz), middle and top (above 2 kHz), three bytes a beat: 255 times the square
    /// root of it. Nil: measured before 2026-12-14.
    public var bands: Data?
    /// How much each note sounds in the piece, C to B, 12 bytes: 255 for the one that sounds most.
    public var chroma: Data?
    /// How sure `barPhase` is, 0.25...1.
    public var barSure: Double?

    public init(bpm: Double, firstBeat: TimeInterval, barPhase: Int, confidence: Double, energy: [Float], bands: Data? = nil, chroma: Data? = nil,
                barSure: Double? = nil) {
        self.bpm = bpm
        self.firstBeat = firstBeat
        self.barPhase = barPhase
        self.confidence = confidence
        self.energy = energy
        self.bands = bands
        self.chroma = chroma
        self.barSure = barSure
    }

    public var period: TimeInterval { 60 / bpm }

    public func time(ofBeat index: Int) -> TimeInterval { firstBeat + Double(index) * period }

    /// The beat at or after `t`.
    public func beat(atOrAfter t: TimeInterval) -> Int { Int(((t - firstBeat) / period - 0.001).rounded(.up)) }

    /// The beat at or before `t`.
    public func beat(atOrBefore t: TimeInterval) -> Int { Int(((t - firstBeat) / period + 0.001).rounded(.down)) }

    /// The first beat of a bar at or after `index`.
    public func barStart(atOrAfter index: Int) -> Int {
        let r = ((index - barPhase) % 4 + 4) % 4
        return r == 0 ? index : index + 4 - r
    }

    /// The first beat of a bar at or before `index`.
    public func barStart(atOrBefore index: Int) -> Int {
        index - ((index - barPhase) % 4 + 4) % 4
    }

    /// The same beats and bars over the same piece, as near as nobody could tell: what is counted on one comes to the same place
    /// on the other.
    func lies(on other: BeatGrid) -> Bool {
        guard isTrusted == other.isTrusted, abs(energy.count - other.energy.count) <= 2 else { return false }
        let beat = Int(max(-1e6, min(1e6, (other.firstBeat - firstBeat) / period)).rounded())
        return abs(beat) <= 2 && (beat - barPhase + other.barPhase) % 4 == 0 && abs(time(ofBeat: beat) - other.firstBeat) < 0.02
            && abs(time(ofBeat: beat + other.energy.count) - other.time(ofBeat: other.energy.count)) < 0.02
    }

    /// Below this confidence the beat isn't clear enough to mix on.
    public static let minConfidence = 0.3

    public var isTrusted: Bool { confidence >= Self.minConfidence }
}

