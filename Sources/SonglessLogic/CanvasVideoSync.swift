import Foundation

/// The whole music video as Canvas (instead of the short loop): where in the video the song is, and keeping it there
/// (Windows: `CanvasVideoSync.cs`, same rules and numbers). The picture comes from YouTube and plays muted; the sound
/// stays the song's. Never while the sound comes from Spotify: its Developer Policy doesn't allow syncing its music with
/// a video (`allowed`).
public enum CanvasVideo {
    /// Whether the whole video may play along with `playing` (the song whose sound is heard, a stand-in included).
    public static func allowed(_ playing: Track?) -> Bool {
        guard let playing else { return false }
        return playing.provider != .spotify
    }

    /// The listener's fine-tuning steps, in seconds (the picture earlier or later).
    public static let smallStep = 0.1
    public static let largeStep = 1.0
    /// The fine-tuning goes no further than this either way.
    public static let mostNudge = 10.0

    public static func nudged(_ nudge: Double, by step: Double) -> Double {
        ((min(max(nudge + step, -mostNudge), mostNudge)) * 100).rounded() / 100
    }
}

/// Lines the video's sound up with the song's: both as onset strength (how much louder each 20 ms got), compared by
/// normalized cross-correlation. The offset is where the song's start is in the video (positive: the video has an intro).
public enum CanvasVideoAlign {
    public static let hop = 0.02
    /// The video's sound fetched for the comparison: its first and its last 90 s.
    public static let videoPiece = 90.0
    public static let minOffset = -15.0
    public static let maxOffset = 60.0
    public static let minOverlap = 15.0
    public static let minScore = 0.35
    public static let minMargin = 0.06
    /// Start and end must agree this closely, else the video has a break the song hasn't (or the other way).
    public static let agreement = 0.25
    /// The song's pieces as Flow measures a stream: its first 45 s and its last 60 s.
    public static let songIntro = 45.0
    public static let songTail = 60.0

    public struct Match: Equatable, Sendable {
        public var offset: Double, score: Double, margin: Double
        public var isSure: Bool { score >= CanvasVideoAlign.minScore && margin >= CanvasVideoAlign.minMargin }
    }

    /// What the comparison says: the offset, or why the video isn't shown.
    public struct Result: Equatable, Sendable {
        public var offset: Double?
        public var why: String
    }

    /// The song's sound: all of it, or its first 45 s and its last 60 s from `tailStart`.
    public enum Song: Sendable {
        case whole([Float])
        case pieces(intro: [Float], tail: [Float]?, tailStart: Double)
    }

    /// Onset strength of mono samples at `rate`: the rise of the log energy per 20 ms.
    public static func envelope(_ samples: ArraySlice<Float>, rate: Double) -> [Float] {
        let hopSamples = max(1, Int((rate * hop).rounded()))
        let count = samples.count / hopSamples
        guard count >= 2 else { return [] }
        var energy = [Double](repeating: 0, count: count)
        let base = samples.startIndex
        for k in 0..<count {
            var sum = 0.0
            for i in 0..<hopSamples {
                let v = Double(samples[base + k * hopSamples + i])
                sum += v * v
            }
            energy[k] = log(1e-9 + sum / Double(hopSamples))
        }
        var onset = [Float](repeating: 0, count: count)
        for k in 1..<count { onset[k] = Float(max(0, energy[k] - energy[k - 1])) }
        return onset
    }

    public static func envelope(_ samples: [Float], rate: Double) -> [Float] { envelope(samples[...], rate: rate) }

    /// The offset (video time = song time + offset) at which `video`, starting at `videoStart` s of the video, best
    /// matches `song`, starting at `songStart` s of the song. Nil when they hardly overlap.
    public static func compare(_ song: [Float], songStart: Double, _ video: [Float], videoStart: Double,
                               minOffset: Double = minOffset, maxOffset: Double = maxOffset) -> Match? {
        let overlap = Int(minOverlap / hop)
        guard song.count >= overlap, video.count >= overlap else { return nil }
        var from = Int(((minOffset - videoStart + songStart) / hop).rounded(.up))
        var to = Int(((maxOffset - videoStart + songStart) / hop).rounded(.down))
        from = max(from, overlap - song.count)
        to = min(to, video.count - overlap)
        guard to >= from else { return nil }
        var scores = [Double](repeating: 0, count: to - from + 1)
        song.withUnsafeBufferPointer { s in
            video.withUnsafeBufferPointer { v in
                for lag in from...to { scores[lag - from] = correlation(s, v, lag) }
            }
        }
        var best = 0
        for i in 1..<scores.count where scores[i] > scores[best] { best = i }
        let away = Int((0.3 / hop).rounded())
        var second = -Double.infinity
        for i in scores.indices where abs(i - best) > away && scores[i] > second { second = scores[i] }
        var shift = 0.0
        if best > 0, best < scores.count - 1 {
            let a = scores[best - 1], b = scores[best], c = scores[best + 1]
            let bend = a - 2 * b + c
            if bend < 0 { shift = min(max(0.5 * (a - c) / bend, -0.5), 0.5) }
        }
        let offset = (Double(from + best) + shift) * hop + videoStart - songStart
        return Match(offset: offset, score: scores[best], margin: second == -.infinity ? scores[best] : scores[best] - second)
    }

    private static func correlation(_ song: UnsafeBufferPointer<Float>, _ video: UnsafeBufferPointer<Float>, _ lag: Int) -> Double {
        let start = max(0, -lag)
        let end = min(song.count, video.count - lag)
        let n = end - start
        guard n > 1 else { return 0 }
        var ss = 0.0, sv = 0.0
        for i in start..<end {
            ss += Double(song[i])
            sv += Double(video[i + lag])
        }
        let ms = ss / Double(n), mv = sv / Double(n)
        var cross = 0.0, es = 0.0, ev = 0.0
        for i in start..<end {
            let a = Double(song[i]) - ms, b = Double(video[i + lag]) - mv
            cross += a * b
            es += a * a
            ev += b * b
        }
        return es <= 0 || ev <= 0 ? 0 : cross / (es * ev).squareRoot()
    }

    /// Lines up the song with the video's first 90 s and its last 90 s from `videoTailStart`, all mono at `rate`. The
    /// video is shown only when both ends are sure and agree.
    public static func align(_ song: Song, videoIntro: [Float], videoTail: [Float]?, videoTailStart: Double, rate: Double) -> Result {
        let intro: [Float], tail: [Float]?, tailStart: Double
        switch song {
        case .whole(let samples):
            let length = Double(samples.count) / rate
            intro = envelope(samples[0..<min(samples.count, Int(songIntro * rate))], rate: rate)
            tailStart = max(0, length - songTail)
            tail = length > songIntro + 1 ? envelope(samples[Int(tailStart * rate)...], rate: rate) : nil
        case .pieces(let i, let t, let s):
            intro = envelope(i, rate: rate)
            tail = t.map { envelope($0, rate: rate) }
            tailStart = s
        }
        guard let start = compare(intro, songStart: 0, envelope(videoIntro, rate: rate), videoStart: 0) else {
            return Result(offset: nil, why: "too short to compare")
        }
        guard start.isSure else { return Result(offset: nil, why: describe("the start doesn't match", start)) }
        guard let tail, let videoTail else { return Result(offset: nil, why: describe("only the start could be compared", start)) }
        guard let end = compare(tail, songStart: tailStart, envelope(videoTail, rate: rate), videoStart: videoTailStart) else {
            return Result(offset: nil, why: "the end is too short to compare")
        }
        guard end.isSure else { return Result(offset: nil, why: describe("the end doesn't match", end)) }
        guard abs(end.offset - start.offset) <= agreement else {
            return Result(offset: nil, why: "start (\(format(start.offset)) s) and end (\(format(end.offset)) s) differ: a break in the middle")
        }
        return Result(offset: start.offset, why: "offset \(format(start.offset)) s (score \(format(start.score))/\(format(end.score)))")
    }

    private static func describe(_ what: String, _ m: Match) -> String {
        "\(what) (offset \(format(m.offset)) s, score \(format(m.score)), margin \(format(m.margin)))"
    }

    private static func format(_ v: Double) -> String { String(format: "%.2f", locale: Locale(identifier: "en_US_POSIX"), v) }
}

/// Keeps the video within `tolerance` of the song: asked whenever the song's time moves (a tick, a seek, a pause), it
/// says whether to seek the video, hold it at a picture (before its start, after its end), or leave it. A seek takes a
/// moment to land, so it aims a little ahead (`lead`, learned), and nothing is checked until it has landed. A video
/// that can't keep up (five seeks in 20 s) is given up for the loop.
public final class CanvasVideoSync {
    public static let tolerance = 0.15
    public static let settle = 0.7
    public static let mostSeeks = 5
    public static let seekWindow = 20.0

    public enum Step: Equatable, Sendable {
        case keep
        case seek(to: Double)
        case hold(at: Double)
        case giveUp
    }

    /// Video time = song time + offset (the listener's fine-tuning included).
    public var offset: Double
    public let length: Double
    public private(set) var lead = 0.08

    private var settleUntil = -Double.infinity
    private var seekedTo: Double?
    private var seeks: [Double] = []
    private var jumped = false

    public init(offset: Double, length: Double) {
        self.offset = offset
        self.length = length
    }

    public func target(_ songTime: Double) -> Double { songTime + offset }

    public func next(songTime: Double, videoTime: Double, playing: Bool, now: Double) -> Step {
        let target = target(songTime)
        if target < 0 { return .hold(at: 0) }
        if target >= length - 0.1 { return .hold(at: max(0, length - 0.1)) }
        if playing, now < settleUntil { return .keep }
        let drift = videoTime - target
        if abs(drift) <= Self.tolerance {
            if seekedTo != nil, playing, !jumped { lead = min(max(lead - drift * 0.5, 0), 0.5) }
            seekedTo = nil
            jumped = false
            return .keep
        }
        if !playing {
            seekedTo = nil
            return .seek(to: target)
        }
        if seekedTo != nil, !jumped { lead = min(max(lead - drift * 0.5, 0), 0.5) }
        seeks.removeAll { now - $0 > Self.seekWindow }
        if !jumped {
            if seeks.count >= Self.mostSeeks { return .giveUp }
            seeks.append(now)
        }
        jumped = false
        settleUntil = now + Self.settle
        let to = min(length - 0.1, target + lead)
        seekedTo = to
        return .seek(to: to)
    }

    /// The song jumped (a seek of its own, a new start): a seek for that isn't the video's fault.
    public func songJumped() {
        settleUntil = -.infinity
        seekedTo = nil
        jumped = true
    }
}
