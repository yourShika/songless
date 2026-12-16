import Foundation

/// A song's key and its energy, from what Flow measured of its start and its end (the beat grids): for smart playlists
/// ("Running, 160 to 175 BPM", "Calm", "8A and what goes with it"). Port: windows/src/OpenMusic.Core/Playback/Flow/SongTraits.cs.
public enum SongTraits {
    /// How much each note belongs to a major and a minor key, tonic first (Krumhansl and Kessler).
    static let major: [Double] = [6.35, 2.23, 3.48, 2.33, 4.38, 4.09, 2.52, 5.19, 2.39, 3.66, 2.29, 2.88]
    static let minor: [Double] = [6.33, 2.68, 3.52, 5.38, 2.60, 3.53, 2.54, 4.75, 3.98, 2.69, 3.34, 3.17]
    /// Below this the notes fit no key well enough to name one.
    static let sure = 0.5

    /// The key as its place on the Camelot wheel: 0...11 are 1A...12A (minor), 12...23 are 1B...12B (major). Nil when no
    /// key stands out. `chroma`: how much each note sounds, C to B.
    public static func key(chroma: [Double]) -> Int? {
        guard chroma.count == 12, chroma.contains(where: { $0 > 0 }) else { return nil }
        var best = (score: -Double.infinity, key: 0)
        for tonic in 0..<12 {
            for (minor, profile) in [(false, major), (true, minor)] {
                let score = correlation((0..<12).map { chroma[(tonic + $0) % 12] }, profile)
                if score > best.score { best = (score, wheel(tonic: tonic, minor: minor)) }
            }
        }
        return best.score >= sure ? best.key : nil
    }

    /// The key of what Flow measured: the notes of the start and the end together.
    public static func key(of info: FlowInfo?) -> Int? {
        let grids = [info?.intro, info?.tail].compactMap { $0?.chroma }.filter { $0.count == 12 }
        guard !grids.isEmpty else { return nil }
        var sum = [Double](repeating: 0, count: 12)
        for chroma in grids { for (i, byte) in chroma.enumerated() { sum[i] += Double(byte) / 255 } }
        return key(chroma: sum)
    }

    /// Its place on the wheel: the major key's number, the minor key's that of its relative major.
    static func wheel(tonic: Int, minor: Bool) -> Int {
        let major = minor ? (tonic + 3) % 12 : tonic
        let number = (major * 7 % 12 + 7) % 12
        return minor ? number : 12 + number
    }

    /// The key's tonic, 0 for C to 11 for B, and whether it is minor.
    public static func tonic(_ key: Int) -> (note: Int, minor: Bool) {
        let major = (key % 12 + 5) % 12 * 7 % 12
        return key < 12 ? ((major + 9) % 12, true) : (major, false)
    }

    /// "8A".
    public static func camelot(_ key: Int) -> String { "\(key % 12 + 1)\(key < 12 ? "A" : "B")" }

    /// "8A", "8a" or " 8 A " as a key; nil for anything else.
    public static func key(camelot text: String) -> Int? {
        let s = text.filter { !$0.isWhitespace }.uppercased()
        guard let letter = s.last, letter == "A" || letter == "B", let number = Int(s.dropLast()), (1...12).contains(number) else { return nil }
        return (letter == "A" ? 0 : 12) + number - 1
    }

    /// Whether two keys go together in a mix: the same, a step around the wheel, or its relative major or minor.
    public static func fits(_ a: Int, _ b: Int) -> Bool {
        if a == b || a % 12 == b % 12 { return true }
        guard (a < 12) == (b < 12) else { return false }
        let step = abs(a % 12 - b % 12)
        return step == 1 || step == 11
    }

    /// How much drive a song has, 0 (calm) to 100 (energetic): its tempo most, then how loud and how bright it is. A rough
    /// guess from the start and the end only; nil when nothing was measured.
    public static func energy(of info: FlowInfo?) -> Double? {
        let grids = [info?.intro, info?.tail].compactMap { $0 }.filter { !$0.energy.isEmpty }
        guard !grids.isEmpty else { return nil }
        func clamp(_ x: Double) -> Double { max(0, min(1, x)) }
        let tempo = SmartLibrary.tempo(of: info).map { clamp(($0 - 70) / 100) } ?? 0.5
        let loud: Double
        if let loudness = info?.loudness {
            loud = clamp((loudness + 10) / 16)
        } else {
            let rms = grids.flatMap(\.energy).reduce(0.0) { $0 + Double($1) } / Double(grids.reduce(0) { $0 + $1.energy.count })
            loud = clamp((20 * log10(max(rms, 1e-6)) + 30) / 20)
        }
        // The top's share (above 2 kHz) of the whole; around 0.4 is bright.
        var top = 0.0, all = 0.0
        for grid in grids {
            guard let bands = grid.bands, bands.count == grid.energy.count * 3 else { continue }
            for (beat, level) in grid.energy.enumerated() {
                let byte = Double(bands[bands.startIndex + beat * 3 + 2]) / 255
                top += byte * byte
                all += Double(level)
            }
        }
        let bright = all > 0 ? clamp(top / all / 0.4) : 0.5
        return ((0.45 * tempo + 0.3 * loud + 0.25 * bright) * 100).rounded()
    }

    private static func correlation(_ x: [Double], _ y: [Double]) -> Double {
        let mx = x.reduce(0, +) / 12, my = y.reduce(0, +) / 12
        var sxy = 0.0, sxx = 0.0, syy = 0.0
        for i in 0..<12 { sxy += (x[i] - mx) * (y[i] - my); sxx += (x[i] - mx) * (x[i] - mx); syy += (y[i] - my) * (y[i] - my) }
        return sxx > 0 && syy > 0 ? sxy / (sxx * syy).squareRoot() : 0
    }
}
