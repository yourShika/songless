import Foundation

/// A stretch of a song drawn as a waveform: per short bin the loudest sample of the whole sound and of its bass, its
/// mids and its highs (0...1, against the loudest bin of the stretch), for the transition editor.
public struct FlowWaveform: Sendable {
    /// Song time of the first bin, and each bin's length.
    public var start: TimeInterval
    public var bin: TimeInterval
    public var full: [Float]
    public var low: [Float]
    public var mid: [Float]
    public var high: [Float]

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

    /// Splits `samples` (mono, `rate` Hz, starting at song time `start`) into bass (< 200 Hz), highs (> 2 kHz) and the
    /// rest, and keeps each one's peak per `bin` seconds.
    static func make(_ samples: ArraySlice<Float>, rate: Double, start: TimeInterval, bin: TimeInterval = 0.02) -> FlowWaveform? {
        let size = max(1, Int(rate * bin))
        let bins = samples.count / size
        guard bins > 4 else { return nil }
        var lp1 = Biquad(.lowPass, frequency: 200, sampleRate: rate), lp2 = lp1
        var hp1 = Biquad(.highPass, frequency: 2000, sampleRate: rate), hp2 = hp1
        var full = [Float](repeating: 0, count: bins), low = full, mid = full, high = full
        var index = samples.startIndex
        for b in 0..<bins {
            var f: Float = 0, l: Float = 0, m: Float = 0, h: Float = 0
            for _ in 0..<size {
                let x = Double(samples[index])
                index += 1
                let bass = lp2.run(lp1.run(x))
                let top = hp2.run(hp1.run(x))
                f = max(f, Float(abs(x)))
                l = max(l, Float(abs(bass)))
                h = max(h, Float(abs(top)))
                m = max(m, Float(abs(x - bass - top)))
            }
            full[b] = f; low[b] = l; mid[b] = m; high[b] = h
            lp1.flush(); lp2.flush(); hp1.flush(); hp2.flush()
        }
        let loudest = max(0.0001, full.max() ?? 1)
        func scaled(_ v: [Float]) -> [Float] { v.map { min(1, $0 / loudest) } }
        return FlowWaveform(start: start, bin: Double(size) / rate, full: scaled(full), low: scaled(low), mid: scaled(mid), high: scaled(high))
    }
}

/// A song's start and end as waveforms.
public struct FlowWaveforms: Sendable {
    public var intro: FlowWaveform?
    public var tail: FlowWaveform?
}

extension FlowAnalyzer {
    /// The waveforms of the song's first 45 s and last 60 s, decoded again (kept for a few songs while the editor is
    /// open). A downloaded song from its file, a stream from the two pieces fetched on their own.
    public func waveforms(for track: Track, stream: PlayableStream) async -> FlowWaveforms? {
        let key = Self.key(for: track, stream: stream)
        if let hit = WaveformCache.shared.get(key) { return hit }
        let rate = Self.rate
        let result: FlowWaveforms? = await Task.detached(priority: .userInitiated) { () -> FlowWaveforms? in
            do {
                if stream.url.isFileURL {
                    let samples = try await Self.decode(stream.url)
                    let length = Double(samples.count) / rate
                    let introCount = min(samples.count, Int(Self.introPiece * rate))
                    let tailCount = min(samples.count, Int(Self.tailPiece * rate))
                    return FlowWaveforms(
                        intro: FlowWaveform.make(samples[0..<introCount], rate: rate, start: 0),
                        tail: FlowWaveform.make(samples[(samples.count - tailCount)...], rate: rate, start: length - Double(tailCount) / rate))
                }
                guard let source = stream.silenceSource else { return nil }
                let pieces = try await StreamPieces.fetch(source, intro: Self.introPiece, tail: Self.tailPiece)
                self.lasts(key, pieces.length)
                let folder = FileManager.default.temporaryDirectory.appendingPathComponent("wave-\(UUID().uuidString)", isDirectory: true)
                try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
                defer { try? FileManager.default.removeItem(at: folder) }
                let introFile = folder.appendingPathComponent("intro.mp4")
                try pieces.intro.write(to: introFile)
                let introSamples = try await Self.decode(introFile)
                var waves = FlowWaveforms(intro: FlowWaveform.make(introSamples[...], rate: rate, start: 0), tail: nil)
                if let data = pieces.tail, let start = pieces.tailStart {
                    let tailFile = folder.appendingPathComponent("tail.mp4")
                    try data.write(to: tailFile)
                    waves.tail = FlowWaveform.make(try await Self.decode(tailFile)[...], rate: rate, start: start)
                } else {
                    waves.tail = waves.intro
                }
                return waves
            } catch {
                diag("flow", "waveform of \(track.title) failed: \(error.localizedDescription)")
                return nil
            }
        }.value
        if let result { WaveformCache.shared.set(result, for: key) }
        return result
    }
}

private final class WaveformCache: @unchecked Sendable {
    static let shared = WaveformCache()
    private let lock = NSLock()
    private var items: [(key: String, value: FlowWaveforms)] = []

    func get(_ key: String) -> FlowWaveforms? { lock.withLock { items.first { $0.key == key }?.value } }

    func set(_ value: FlowWaveforms, for key: String) {
        lock.withLock {
            items.removeAll { $0.key == key }
            items.append((key, value))
            if items.count > 12 { items.removeFirst() }
        }
    }
}
