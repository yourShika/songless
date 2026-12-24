import Foundation

/// A stretch of a song drawn as a waveform: per short bin the loudest sample of the whole sound and of its bass, its
/// mids and its highs, for the transition editor. As measured (`SongWaveform` draws it), or 0...1 against the loudest bin of
/// the stretch (`scaled`). Made from the sound by `FlowWaveform.make` in OpenMusicCore.
public struct FlowWaveform: Sendable {
    /// Song time of the first bin, and each bin's length.
    public var start: TimeInterval
    public var bin: TimeInterval
    public var full: [Float]
    public var low: [Float]
    public var mid: [Float]
    public var high: [Float]

    public init(start: TimeInterval, bin: TimeInterval, full: [Float], low: [Float], mid: [Float], high: [Float]) {
        self.start = start
        self.bin = bin
        self.full = full
        self.low = low
        self.mid = mid
        self.high = high
    }

    public var end: TimeInterval { start + Double(full.count) * bin }

    /// The loudest value of `band` between two song times (0 outside the stretch).
    public func peak(_ band: KeyPath<FlowWaveform, [Float]>, from a: TimeInterval, to b: TimeInterval) -> Float {
        let values = self[keyPath: band]
        let i = max(0, Int(((a - start) / bin).rounded(.down)))
        let j = min(values.count - 1, Int(((b - start) / bin).rounded(.up)))
        guard i <= j, i < values.count, j >= 0 else { return 0 }
        var m: Float = 0
        for k in i...j where values[k] > m { m = values[k] }
        return m
    }
}

/// A song's waveform as far as it is known, in pieces that may lie apart or overlap, kept as measured: how loud it is drawn
/// depends on all of them. Port: `SongWaveform` in windows/src/OpenMusic.Core/Playback/Flow/FlowStretches.cs.
public struct SongWaveform: Sendable {
    public static let empty = SongWaveform(pieces: [])

    /// By where they begin.
    public let pieces: [FlowWaveform]
    /// The loudest there is: 1 when drawn.
    public let loudest: Float

    private init(pieces: [FlowWaveform]) {
        self.pieces = pieces
        loudest = pieces.reduce(0) { max($0, $1.full.max() ?? 0) }
    }

    /// With one more piece, as measured. One that only repeats what is there as finely changes nothing.
    public func with(_ piece: FlowWaveform?) -> SongWaveform {
        guard let piece, !pieces.contains(where: { $0.bin <= piece.bin && $0.start <= piece.start + 0.05 && $0.end >= piece.end - 0.05 }) else { return self }
        let others = pieces.filter { $0.bin < piece.bin || $0.start < piece.start - 0.05 || $0.end > piece.end + 0.05 }
        return SongWaveform(pieces: (others + [piece]).sorted { $0.start < $1.start })
    }

    /// Everything between two times is known.
    public func covers(_ from: TimeInterval, _ to: TimeInterval) -> Bool {
        var from = from
        for piece in pieces where piece.start <= from + 0.05 { from = max(from, piece.end) }
        return from >= to - 0.05
    }

    /// The loudest value of one band between two times, 0...1. Nil: nothing is known there.
    public func peak(_ band: KeyPath<FlowWaveform, [Float]>, from: TimeInterval, to: TimeInterval) -> Float? {
        var peak: Float?
        for piece in pieces where piece.end > from && piece.start < to { peak = max(peak ?? 0, piece.peak(band, from: from, to: to)) }
        return peak.map { loudest > 0 ? min(1, $0 / loudest) : 0 }
    }

    /// How long a piece of a file is that is drawn at once (s).
    public static let piece = 60.0

    /// A song longer than 20 minutes is drawn from coarser bins, but for the pieces that were measured.
    public static func bin(of length: TimeInterval) -> TimeInterval { length > 1200 ? 0.2 : 0.02 }
}
