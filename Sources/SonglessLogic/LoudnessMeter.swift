import Foundation

/// How loud a song is as a whole (ITU-R BS.1770: K-weighting, 400 ms blocks, the two gates), from its decoded samples. For a
/// file that came without the value its service gives: a song another of the listener's devices sent.
/// Windows: LoudnessMeter.cs, with the same cases (LoudnessMeterTests).
public struct LoudnessMeter: Sendable {
    /// YouTube's `loudnessDb` is relative to this many LUFS.
    public static let reference = -14.0

    private struct Filter: Sendable {
        var b0, b1, b2, a1, a2: Double
        var z1 = 0.0, z2 = 0.0

        mutating func run(_ x: Double) -> Double {
            let y = b0 * x + z1
            z1 = b1 * x - a1 * y + z2
            z2 = b2 * x - a2 * y
            return y
        }
    }

    private let channels: Int
    private let stepFrames: Int
    private var filters: [(shelf: Filter, highPass: Filter)]
    private var sum = 0.0
    private var frames = 0
    /// The mean square of each 100 ms, the channels added up.
    private var steps: [Double] = []

    /// `channels`: 1 counts as the same sound on both speakers.
    public init(rate: Double, channels: Int) {
        self.channels = max(1, channels)
        stepFrames = max(1, Int((rate / 10).rounded()))
        // The two filters for any sample rate.
        let shelf: Filter = {
            let k = tan(.pi * 1681.974450955533 / rate), q = 0.7071752369554196
            let vh = pow(10, 3.999843853973347 / 20), vb = pow(vh, 0.4996667741545416), a0 = 1 + k / q + k * k
            return Filter(b0: (vh + vb * k / q + k * k) / a0, b1: 2 * (k * k - vh) / a0, b2: (vh - vb * k / q + k * k) / a0,
                          a1: 2 * (k * k - 1) / a0, a2: (1 - k / q + k * k) / a0)
        }()
        let highPass: Filter = {
            let k = tan(.pi * 38.13547087602444 / rate), q = 0.5003270373238773, a0 = 1 + k / q + k * k
            return Filter(b0: 1, b1: -2, b2: 1, a1: 2 * (k * k - 1) / a0, a2: (1 - k / q + k * k) / a0)
        }()
        filters = Array(repeating: (shelf, highPass), count: self.channels)
    }

    /// The next samples, the channels one after the other in each frame.
    public mutating func add(_ samples: UnsafeBufferPointer<Float>) {
        var i = 0
        while i + channels <= samples.count {
            for c in 0..<channels {
                let y = filters[c].highPass.run(filters[c].shelf.run(Double(samples[i + c])))
                sum += y * y
            }
            i += channels
            frames += 1
            if frames == stepFrames {
                steps.append(sum / Double(frames) * (channels == 1 ? 2 : 1))
                sum = 0
                frames = 0
            }
        }
    }

    /// LUFS; nil for silence or less than 400 ms.
    public var integrated: Double? {
        guard steps.count >= 4 else { return nil }
        let blocks = (0...(steps.count - 4)).map { (steps[$0] + steps[$0 + 1] + steps[$0 + 2] + steps[$0 + 3]) / 4 }
        func loudness(_ power: Double) -> Double { -0.691 + 10 * log10(power) }
        func mean(_ loud: [Double]) -> Double { loud.reduce(0, +) / Double(loud.count) }
        let heard = blocks.filter { $0 > 0 && loudness($0) > -70 }
        guard !heard.isEmpty else { return nil }
        let gate = loudness(mean(heard)) - 10
        let loud = heard.filter { loudness($0) > gate }
        return loud.isEmpty ? nil : loudness(mean(loud))
    }

    /// As YouTube says it (`PlayableStream.loudnessDB`): dB above -14 LUFS.
    public var relativeDB: Double? { integrated.map { $0 - Self.reference } }
}
