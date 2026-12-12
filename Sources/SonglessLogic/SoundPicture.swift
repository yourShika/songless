import Foundation

// The Sound Picture: what moves behind a song without a Canvas. Only numbers here, from the beats Flow measured already
// (BeatGrid); no sound is listened to. Port: windows/src/OpenMusic.Core/Support/SoundPicture.cs, the same rules; both run
// Fixtures/sound-picture.json.

/// How the picture stands at one moment of the song. Each 0...1 unless it says otherwise.
public struct SoundPictureFrame: Equatable, Sendable {
    /// 1 on a beat, fading until the next one; a bar's first beat is stronger than the others.
    public var pulse: Double
    /// How loud this part of the song is against its loudest.
    public var level: Double
    /// How far the colors have wandered, in turns: grows evenly with time, a little faster in a fast song.
    public var drift: Double

    public init(pulse: Double, level: Double, drift: Double) {
        self.pulse = pulse
        self.level = level
        self.drift = drift
    }
}

/// The beats of a whole song from the two pieces Flow measures (its first 45 and last 60 seconds).
public struct SoundPicture: Equatable, Sendable {
    /// Beats between two song times.
    struct Stretch: Equatable, Sendable {
        var from: TimeInterval
        var to: TimeInterval
        var first: TimeInterval
        var period: TimeInterval
        var barPhase: Int
        /// The measured loudness per beat from `first` on, against the song's loudest; empty between the two pieces.
        var levels: [Double]
        /// How much of the pulse shows: less where the beat is counted on rather than measured.
        var strength: Double
    }

    let stretches: [Stretch]
    /// Turns per second.
    let pace: Double

    /// Nothing measured: the colors wander slowly and nothing pulses.
    public static let calm = SoundPicture(stretches: [], pace: 1 / 40)

    /// How loud a part nobody measured counts.
    static let unknownLevel = 0.6

    /// - Parameters:
    ///   - head: the beats of the song's start, and how many seconds were measured.
    ///   - tail: the beats of its end.
    public static func make(head: BeatGrid?, tail: BeatGrid?, duration: TimeInterval) -> SoundPicture {
        let head = head.flatMap { usable($0) ? $0 : nil }, tail = tail.flatMap { usable($0) ? $0 : nil }
        guard duration > 0, duration.isFinite, let main = head ?? tail else { return calm }
        let loudest = max(0.0001, Double(max(head?.energy.max() ?? 0, tail?.energy.max() ?? 0)))
        func levels(_ grid: BeatGrid) -> [Double] { grid.energy.map { min(1, max(0, Double($0) / loudest)) } }
        func end(_ grid: BeatGrid) -> TimeInterval { grid.firstBeat + Double(max(1, grid.energy.count)) * grid.period }

        var stretches: [Stretch] = []
        let headEnd = head.map { min(duration, end($0)) } ?? 0
        let tailStart = tail.map { max(headEnd, $0.firstBeat) } ?? duration
        if let head {
            stretches.append(Stretch(from: 0, to: headEnd, first: head.firstBeat, period: head.period, barPhase: head.barPhase,
                                     levels: levels(head), strength: 1))
        }
        if tailStart > headEnd {
            // Between the pieces the start's beat goes on. When the end has the same tempo, the tiny error of the
            // measured tempo is taken out so both meet.
            var period = main.period
            if let head, let tail {
                let beats = ((tail.firstBeat - head.firstBeat) / period).rounded()
                if beats > 0 {
                    let fitted = (tail.firstBeat - head.firstBeat) / beats
                    if abs(fitted - period) / period < 0.004 { period = fitted }
                }
            }
            stretches.append(Stretch(from: headEnd, to: tailStart, first: main.firstBeat, period: period, barPhase: main.barPhase,
                                     levels: [], strength: 0.7))
        }
        if let tail, tailStart < duration {
            stretches.append(Stretch(from: tailStart, to: duration, first: tail.firstBeat, period: tail.period, barPhase: tail.barPhase,
                                     levels: levels(tail), strength: 1))
        }
        return SoundPicture(stretches: stretches, pace: min(1.5, max(0.6, main.bpm / 120)) / 40)
    }

    private static func usable(_ grid: BeatGrid) -> Bool {
        grid.isTrusted && grid.bpm.isFinite && (40...240).contains(grid.bpm) && grid.firstBeat.isFinite
    }

    /// Something pulses: there is a measured beat.
    public var hasBeat: Bool { !stretches.isEmpty }

    public func frame(at time: TimeInterval) -> SoundPictureFrame {
        let drift = (time * pace).truncatingRemainder(dividingBy: 1)
        guard let s = stretches.first(where: { time < $0.to }) ?? stretches.last else {
            return SoundPictureFrame(pulse: 0, level: Self.unknownLevel, drift: drift)
        }
        let place = (time - s.first) / s.period
        let beat = Int(place.rounded(.down))
        // A fast attack would flicker at 30 pictures a second; the fall is what is seen.
        let since = place - Double(beat)
        let fall = pow(1 - since, 2.2)
        let accent = ((beat - s.barPhase) % 4 + 4) % 4 == 0 ? 1.0 : 0.62
        let level: Double
        if s.levels.isEmpty {
            level = Self.unknownLevel
        } else {
            // From beat to beat without a step.
            let a = s.levels[min(s.levels.count - 1, max(0, beat))], b = s.levels[min(s.levels.count - 1, max(0, beat + 1))]
            level = a + (b - a) * since
        }
        return SoundPictureFrame(pulse: fall * accent * s.strength * (0.35 + 0.65 * level), level: level, drift: drift)
    }
}
