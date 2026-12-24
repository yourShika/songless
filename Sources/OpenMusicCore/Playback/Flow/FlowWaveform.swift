import Foundation

extension FlowWaveform {
    /// Splits `samples` (mono, `rate` Hz, starting at song time `start`) into bass (< 200 Hz), highs (> 2 kHz) and the
    /// rest, and keeps each one's peak per `bin` seconds, as loud as it is.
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
        return FlowWaveform(start: start, bin: Double(size) / rate, full: full, low: low, mid: mid, high: high)
    }
}

extension FlowAnalyzer {
    /// The song's waveform as far as it is known.
    public func wave(of audioID: String) -> SongWaveform { stretches.wave(of: audioID) }

    /// For the editor, once the places are measured: one more piece of a downloaded song's waveform, the one nearest to
    /// `place`. Piece by piece, so that a long song is never in memory whole. Nil: nothing is missing, or no more can be had.
    public func nextWave(of audioID: String, stream: PlayableStream, length: TimeInterval, near place: TimeInterval) async -> SongWaveform? {
        guard stream.url.isFileURL, let start = wave(of: audioID).next(near: place, length: length) else { return nil }
        let rate = Self.rate, url = stream.url
        let reading = Task.detached(priority: .utility) { () -> FlowWaveform? in
            do {
                let samples = try await Self.decode(url, from: start, to: min(start + SongWaveform.piece, length))
                return FlowWaveform.make(samples[...], rate: rate, start: start, bin: SongWaveform.bin(of: length, at: start))
            } catch {
                if !Task.isCancelled { diag("flow", "waveform failed: \(error.localizedDescription)") }
                return nil
            }
        }
        // (The editor closed, or a beat is waited for: that one goes first.)
        guard let piece = await withTaskCancellationHandler(operation: { await reading.value }, onCancel: { reading.cancel() }), !Task.isCancelled else { return nil }
        let known = stretches.add([piece], of: audioID)
        // Shorter than it says it is: asked again, the same piece would be read for ever.
        return known.next(near: place, length: length) == start ? nil : known
    }

    /// The waveform of a streamed song for the editor: its first 45 s and last 60 s, fetched on their own (it isn't fetched
    /// whole for a picture), and what was measured around places chosen in it.
    public func waveform(for track: Track, stream: PlayableStream) async -> SongWaveform {
        let key = Self.key(for: track, stream: stream)
        let known = wave(of: key), length = stream.duration ?? track.duration
        // Its end, or the start of a song so short that this is all there is.
        if known.covers(0, min(length ?? 30, 30)), length.map({ known.covers(max(0, $0 - 20), $0 - 3) }) ?? true { return known }
        let rate = Self.rate
        let pieces: [FlowWaveform?] = await Task.detached(priority: .userInitiated) { () -> [FlowWaveform?] in
            do {
                guard let source = stream.silenceSource else { return [] }
                let pieces = try await StreamPieces.fetch(source, intro: Self.introPiece, tail: Self.tailPiece)
                self.lasts(key, pieces.length)
                var waves = [FlowWaveform.make(try await Self.decode(pieces.intro)[...], rate: rate, start: 0)]
                if let data = pieces.tail, let start = pieces.tailStart {
                    waves.append(FlowWaveform.make(try await Self.decode(data)[...], rate: rate, start: start))
                }
                return waves
            } catch {
                diag("flow", "waveform of \(track.title) failed: \(error.localizedDescription)")
                return []
            }
        }.value
        return pieces.isEmpty ? known : stretches.add(pieces, of: key)
    }
}
