import Foundation

/// A biquad filter (RBJ cookbook), one channel.
struct Biquad {
    var b0 = 1.0, b1 = 0.0, b2 = 0.0, a1 = 0.0, a2 = 0.0
    var z1 = 0.0, z2 = 0.0

    enum Kind { case lowPass, highPass, allPass }

    init() {}

    init(_ kind: Kind, frequency: Double, sampleRate: Double, q: Double = 1 / 2.0.squareRoot()) {
        let w0 = 2 * Double.pi * min(frequency, sampleRate * 0.45) / sampleRate
        let cw = cos(w0), alpha = sin(w0) / (2 * q)
        let a0 = 1 + alpha
        switch kind {
        case .lowPass: (b0, b1, b2) = ((1 - cw) / 2, 1 - cw, (1 - cw) / 2)
        case .highPass: (b0, b1, b2) = ((1 + cw) / 2, -(1 + cw), (1 + cw) / 2)
        case .allPass: (b0, b1, b2) = (1 - alpha, -2 * cw, 1 + alpha)
        }
        b0 /= a0; b1 /= a0; b2 /= a0
        a1 = -2 * cw / a0
        a2 = (1 - alpha) / a0
    }

    /// New coefficients, the state kept (a sweep without clicks).
    mutating func retune(_ kind: Kind, frequency: Double, sampleRate: Double) {
        let (z1, z2) = (self.z1, self.z2)
        self = Biquad(kind, frequency: frequency, sampleRate: sampleRate)
        self.z1 = z1
        self.z2 = z2
    }

    @inline(__always)
    mutating func run(_ x: Double) -> Double {
        let y = b0 * x + z1
        z1 = b1 * x - a1 * y + z2
        z2 = b2 * x - a2 * y
        return y
    }

    mutating func flush() {
        if abs(z1) < 1e-20 { z1 = 0 }
        if abs(z2) < 1e-20 { z2 = 0 }
    }
}
