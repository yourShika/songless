import Foundation

// The sound of Flow Experimental. Port: windows/src/OpenMusic.Core/Playback/Flow/FlowShaper.cs, same corners and numbers.
// It lies here and not beside the tap so that it can be tested without a Mac; the tap calls it once per piece of a few ms
// (`FlowShaper.process`), never per sample. Its memory is raw: nothing here allocates or counts references while it plays.

/// One song's sound of Flow Experimental: five bands by four high shelves in a row (`corners`), the stereo width, and a short
/// room the song may leave in. The shelves are minimum phase: with all bands alike they are no filter at all, so there is
/// nothing to switch in or out and nothing left behind. Settings move sample by sample from one call to the next. Flat, the
/// sound isn't touched, bit for bit.
public final class FlowShaper {
    public static let bands = 5
    private static let shelves = 4
    /// Between the bands (Hz).
    static func corner(_ shelf: Int) -> Double {
        switch shelf {
        case 0: 150
        case 1: 500
        case 2: 2000
        default: 6000
        }
    }
    /// The least a band is turned down to (−36 dB): under that it isn't heard anyway.
    static let floor = 0.016

    private let rate: Double
    private let channels: Int
    private let turns: UnsafeMutablePointer<(cos: Double, sin: Double)>
    /// Per shelf b0 b1 b2 a1 a2: now, where they go, and the step per sample.
    private let now: UnsafeMutablePointer<Double>, to: UnsafeMutablePointer<Double>, step: UnsafeMutablePointer<Double>
    private let z: UnsafeMutablePointer<Double>
    private var room: FlowRoom
    private var scale = 1.0
    private var width: Float = 1, body: Float = 1, send: Float = 0
    private var left = 0

    public init(sampleRate: Double, channels: Int) {
        let coefficients = Self.shelves * 5
        rate = sampleRate > 0 ? sampleRate : 44100
        self.channels = max(1, channels)
        turns = .allocate(capacity: Self.shelves)
        now = .allocate(capacity: coefficients)
        to = .allocate(capacity: coefficients)
        step = .allocate(capacity: coefficients)
        z = .allocate(capacity: self.channels * Self.shelves * 2)
        for s in 0..<Self.shelves {
            let w = 2 * Double.pi * min(Self.corner(s), rate * 0.45) / rate
            (turns + s).initialize(to: (cos(w), sin(w)))
        }
        now.initialize(repeating: 0, count: coefficients)
        to.initialize(repeating: 0, count: coefficients)
        step.initialize(repeating: 0, count: coefficients)
        z.initialize(repeating: 0, count: self.channels * Self.shelves * 2)
        room = FlowRoom(sampleRate: rate)
        rest()
    }

    deinit {
        turns.deallocate()
        now.deallocate()
        to.deallocate()
        step.deallocate()
        z.deallocate()
        room.free()
    }

    /// Still going back to the song as it is, or its room still rings.
    public var isRinging: Bool { left > 0 }

    /// Runs on `frames` samples of each channel in place, from the last settings to these. `data`: where each channel's first
    /// sample is, `stride` samples apart from its next (interleaved: the number of channels). False: left untouched.
    @discardableResult
    public func process(_ data: UnsafePointer<UnsafeMutablePointer<Float>>, stride: Int, frames: Int, fx: FlowFX) -> Bool {
        let flat = fx.isFlat
        if flat, left <= 0 { return false }
        guard frames > 0 else { return true }
        if !flat { left = max(left, Int(rate * (fx.room > 0 ? FlowRoom.length + 0.2 : 0.1))) }

        let scaleTo = aim(fx.tone)
        let per = 1 / Double(frames), shelves = Self.shelves, coefficients = shelves * 5, channels = channels
        let now = now, to = to, step = step, z = z
        for i in 0..<coefficients { step[i] = (to[i] - now[i]) * per }
        var scale = scale, width = width, body = body, send = send, room = room
        let scaleStep = (scaleTo - scale) * per
        let widthStep = Float(Double(fx.width - width) * per), bodyStep = Float(Double(fx.body - body) * per), sendStep = Float(Double(fx.room - send) * per)
        let hasRoom = send > 0 || fx.room > 0 || room.rings
        let first = data[0], second = data[channels > 1 ? 1 : 0]
        for f in 0..<frames {
            for i in 0..<coefficients { now[i] += step[i] }
            scale += scaleStep
            let at = f * stride
            for c in 0..<channels {
                let samples = data[c]
                var y = Double(samples[at]) * scale
                for s in 0..<shelves {
                    let k = s * 5, m = (c * shelves + s) * 2
                    let x = y
                    y = now[k] * x + z[m]
                    z[m] = now[k + 1] * x - now[k + 3] * y + z[m + 1]
                    z[m + 1] = now[k + 2] * x - now[k + 4] * y
                }
                samples[at] = Float(y)
            }
            width += widthStep
            body += bodyStep
            send += sendStep
            if channels == 2, width < 1 {
                let mid = (first[at] + second[at]) * 0.5, side = (first[at] - second[at]) * 0.5 * width
                first[at] = mid + side
                second[at] = mid - side
            }
            if !hasRoom {
                for c in 0..<channels { data[c][at] *= body }
                continue
            }
            let l = first[at], r = second[at]
            let wet = room.run(l * send, r * send)
            first[at] = l * body + wet.left
            if channels > 1 { second[at] = r * body + wet.right }
            if channels > 2 { for c in 2..<channels { data[c][at] *= body } }
        }
        now.update(from: to, count: coefficients)
        for i in 0..<channels * shelves * 2 where abs(z[i]) < 1e-20 { z[i] = 0 }
        if hasRoom { room.flush() }
        self.room = room
        (self.scale, self.width, self.body, self.send) = (scaleTo, fx.width, fx.body, fx.room)
        if flat {
            left -= frames
            if left <= 0 { rest() }
        }
        return true
    }

    /// The shelves for these bands: each one lifts or lowers all above its corner by the difference of its two bands. Returns
    /// the level of the lowest.
    private func aim(_ tone: FlowTone) -> Double {
        var below = Self.level(tone, 0)
        let scale = below
        for s in 0..<Self.shelves {
            let above = Self.level(tone, s + 1)
            // RBJ's high shelf, slope 1: a² is its gain.
            let a = (above / below).squareRoot()
            below = above
            let cw = turns[s].cos, beta = a.squareRoot() * turns[s].sin * 2.0.squareRoot()
            let a0 = (a + 1) - (a - 1) * cw + beta
            let k = s * 5
            to[k] = a * ((a + 1) + (a - 1) * cw + beta) / a0
            to[k + 1] = -2 * a * ((a - 1) + (a + 1) * cw) / a0
            to[k + 2] = a * ((a + 1) + (a - 1) * cw - beta) / a0
            to[k + 3] = 2 * ((a - 1) - (a + 1) * cw) / a0
            to[k + 4] = ((a + 1) - (a - 1) * cw - beta) / a0
        }
        return scale
    }

    private static func level(_ tone: FlowTone, _ band: Int) -> Double { max(floor, min(1, Double(tone[band]))) }

    /// What the bands let through at a frequency (power, 1: all of it).
    public static func power(_ tone: FlowTone, at frequency: Double, sampleRate: Double = 44100) -> Double {
        var below = level(tone, 0)
        var power = below * below
        let w = 2 * Double.pi * frequency / sampleRate
        let c1 = cos(w), c2 = cos(2 * w)
        for s in 0..<shelves {
            let above = level(tone, s + 1)
            let a = (above / below).squareRoot()
            below = above
            let w0 = 2 * Double.pi * corner(s) / sampleRate
            let cw = cos(w0), beta = a.squareRoot() * sin(w0) * 2.0.squareRoot()
            let b0 = a * ((a + 1) + (a - 1) * cw + beta), b1 = -2 * a * ((a - 1) + (a + 1) * cw), b2 = a * ((a + 1) + (a - 1) * cw - beta)
            let a0 = (a + 1) - (a - 1) * cw + beta, a1 = 2 * ((a - 1) - (a + 1) * cw), a2 = (a + 1) - (a - 1) * cw - beta
            let over = b0 * b0 + b1 * b1 + b2 * b2 + 2 * (b0 * b1 + b1 * b2) * c1 + 2 * b0 * b2 * c2
            let under = a0 * a0 + a1 * a1 + a2 * a2 + 2 * (a0 * a1 + a1 * a2) * c1 + 2 * a0 * a2 * c2
            power *= over / under
        }
        return power
    }

    private func rest() {
        _ = aim(.flat)
        now.update(from: to, count: Self.shelves * 5)
        z.update(repeating: 0, count: channels * Self.shelves * 2)
        (scale, width, body, send, left) = (1, 1, 1, 0, 0)
    }

    /// Another place in the song, or another song: nothing of before is left.
    public func reset() {
        rest()
        room.reset()
    }
}

/// A short, dark room (four delay lines that feed each other): under a second, without bass. A song may fade into it; it is
/// never loud enough to be heard as an effect. Whoever makes one frees it (`free`): a plain value over raw memory, so that
/// running it takes no lock and no reference count.
struct FlowRoom {
    /// Seconds until it has died away by 60 dB.
    static let length = 0.8
    /// A steady sound sent in whole comes back about as loud as it went in.
    private static let level: Float = 0.34

    private struct Line {
        let samples: UnsafeMutablePointer<Float>
        let count: Int
        var at = 0
        /// How much comes back, and what the last one read was (the walls take the top).
        let back: Float
        var dull: Float = 0

        init(seconds: Double, sampleRate: Double) {
            count = max(1, Int(seconds * sampleRate))
            samples = .allocate(capacity: count)
            samples.initialize(repeating: 0, count: count)
            // Half: the four lines' sum and differences are twice as loud.
            back = Float(pow(10, -3 * seconds / FlowRoom.length) * 0.5)
        }

        mutating func read(_ dampen: Float) -> Float {
            dull += (samples[at] - dull) * dampen
            return dull
        }

        mutating func write(_ x: Float) {
            samples[at] = x
            at = at + 1 == count ? 0 : at + 1
        }

        mutating func clear() {
            samples.update(repeating: 0, count: count)
            dull = 0
        }
    }

    private var a: Line, b: Line, c: Line, d: Line
    private var spread: Line
    private let dampen: Float, thin: Float
    private var lowL: Float = 0, lowR: Float = 0
    private var loudest: Float = 0

    init(sampleRate: Double) {
        a = Line(seconds: 0.0297, sampleRate: sampleRate)
        b = Line(seconds: 0.0371, sampleRate: sampleRate)
        c = Line(seconds: 0.0411, sampleRate: sampleRate)
        d = Line(seconds: 0.0437, sampleRate: sampleRate)
        spread = Line(seconds: 0.0051, sampleRate: sampleRate)
        dampen = Float(1 - exp(-2 * Double.pi * 4000 / sampleRate))
        thin = Float(1 - exp(-2 * Double.pi * 300 / sampleRate))
    }

    func free() {
        a.samples.deallocate()
        b.samples.deallocate()
        c.samples.deallocate()
        d.samples.deallocate()
        spread.samples.deallocate()
    }

    /// Something is still in it.
    var rings: Bool { loudest > 1e-5 }

    mutating func run(_ left: Float, _ right: Float) -> (left: Float, right: Float) {
        // Without its bass: that would only blur the next song's.
        lowL += (left - lowL) * thin
        lowR += (right - lowR) * thin
        let left = left - lowL, right = right - lowR
        // One all-pass on the middle spreads the attacks.
        let old = spread.samples[spread.at]
        let into = (left + right) * 0.5 + old * 0.6
        spread.write(into)
        let mid = old - into * 0.6, side = (left - right) * 0.5

        let ra = a.read(dampen), rb = b.read(dampen), rc = c.read(dampen), rd = d.read(dampen)
        let ab = ra + rb, cd = rc + rd, ba = ra - rb, dc = rc - rd
        a.write((ab + cd) * a.back + mid + side)
        b.write((ba + dc) * b.back + mid - side)
        c.write((ab - cd) * c.back + mid + side)
        d.write((ba - dc) * d.back + mid - side)
        let outL = (ra + rc) * Self.level, outR = (rb + rd) * Self.level
        loudest = max(loudest * 0.9998, max(abs(outL), abs(outR)))
        return (outL, outR)
    }

    /// What is too quiet to hear is nothing (very small numbers are slow).
    mutating func flush() {
        if abs(a.dull) < 1e-15 { a.dull = 0 }
        if abs(b.dull) < 1e-15 { b.dull = 0 }
        if abs(c.dull) < 1e-15 { c.dull = 0 }
        if abs(d.dull) < 1e-15 { d.dull = 0 }
        if abs(lowL) < 1e-15 { lowL = 0 }
        if abs(lowR) < 1e-15 { lowR = 0 }
        if loudest > 0, loudest <= 1e-5 { reset() }
    }

    mutating func reset() {
        a.clear()
        b.clear()
        c.clear()
        d.clear()
        spread.clear()
        (lowL, lowR, loudest) = (0, 0, 0)
    }
}
