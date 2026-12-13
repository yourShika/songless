import Foundation
import Observation
import Synchronization

/// The equalizer: ten bands from 32 Hz to 16 kHz, ±12 dB, with presets.
///
/// Runs inside the taps that already sit on songs `AVPlaybackEngine` plays (Reduce Vocals' tap, or Flow's effects
/// tap), so it reaches YouTube Music, SoundCloud and downloads, not Spotify (its audio is protected). The settings
/// reach the render thread as one atomic word: ten gains in half-dB steps (6 bits each) and the on bit.
@MainActor
@Observable
public final class Equalizer {
    public static let shared = Equalizer()

    public nonisolated static let frequencies: [Double] = [32, 64, 125, 250, 500, 1000, 2000, 4000, 8000, 16000]
    public nonisolated static let range: ClosedRange<Double> = -12...12

    public enum Preset: String, CaseIterable, Identifiable, Sendable {
        case flat, bassBoost, bassReducer, trebleBoost, trebleReducer, vocal, loudness, rock, pop, electronic, hipHop,
             acoustic, classical, jazz, lateNight, smallSpeakers
        public var id: String { rawValue }

        public var gains: [Double] {
            switch self {
            case .flat: [0, 0, 0, 0, 0, 0, 0, 0, 0, 0]
            case .bassBoost: [6, 5.5, 4.5, 2.5, 1, 0, 0, 0, 0, 0]
            case .bassReducer: [-6, -5.5, -4.5, -2.5, -1, 0, 0, 0, 0, 0]
            case .trebleBoost: [0, 0, 0, 0, 0, 1, 2.5, 4, 5, 6]
            case .trebleReducer: [0, 0, 0, 0, 0, -1, -2.5, -4, -5, -6]
            case .vocal: [-2, -2, -1, 0.5, 2, 3.5, 3.5, 2, 0.5, -1]
            case .loudness: [5, 4, 2, 0, -1, -1, 0, 1.5, 3.5, 4.5]
            case .rock: [4.5, 3.5, 2, 0.5, -1, -1, 0.5, 2, 3.5, 4]
            case .pop: [-1, 0, 1.5, 3, 3.5, 2.5, 1, 0, -0.5, -1]
            case .electronic: [5, 4.5, 2, 0, -1.5, 1, 0.5, 1.5, 4, 4.5]
            case .hipHop: [5, 4.5, 2, 3, -1, -1, 1, -0.5, 2, 3]
            case .acoustic: [3.5, 3, 2.5, 1, 1.5, 1.5, 3, 3.5, 3, 2]
            case .classical: [4, 3, 2.5, 2, -1, -1, 0, 2, 3, 3.5]
            case .jazz: [3, 2, 1, 2, -1.5, -1.5, 0, 1, 2.5, 3]
            case .lateNight: [-3, -2, 0, 1.5, 2, 2, 1.5, 0.5, -1, -2]
            case .smallSpeakers: [-6, -4, 2, 4, 2.5, 1, 1, 2, 1, 0]
            }
        }
    }

    public var isOn: Bool {
        didSet {
            guard isOn != oldValue else { return }
            save()
            VocalReduction.shared.refreshTaps()
        }
    }

    /// dB per band, `frequencies` in order.
    public private(set) var gains: [Double]
    /// The preset the gains came from; nil once a band moves by hand.
    public private(set) var preset: Preset?

    private let defaults: UserDefaults
    /// Any of it changed, by the listener or by a restored backup ("Same Equalizer on All Devices").
    @ObservationIgnored public var onChange: (@MainActor () -> Void)?

    init(defaults: UserDefaults = .standard) {
        self.defaults = defaults
        isOn = defaults.bool(forKey: "eq.on")
        let stored = defaults.array(forKey: "eq.gains") as? [Double] ?? []
        gains = stored.count == Self.frequencies.count ? stored : Preset.flat.gains
        preset = defaults.string(forKey: "eq.preset").flatMap(Preset.init(rawValue:))
        EQTap.publish(on: isOn, gains: gains)
    }

    /// Reads the settings again from UserDefaults (a restored backup wrote them there) and applies them at once.
    public func reload() {
        let stored = defaults.array(forKey: "eq.gains") as? [Double] ?? []
        gains = stored.count == Self.frequencies.count ? stored : Preset.flat.gains
        preset = defaults.string(forKey: "eq.preset").flatMap(Preset.init(rawValue:))
        // Turning it on or off saves and refreshes the taps; either way the render thread gets the new word.
        isOn = defaults.bool(forKey: "eq.on")
        EQTap.publish(on: isOn, gains: gains)
        onChange?()
    }

    /// Another device's equalizer: the gains within range and in half-dB steps, a preset this version doesn't know as the one
    /// the gains match. False (and nothing changed) without ten gains.
    @discardableResult
    public func take(isOn: Bool, gains: [Double], preset: String?) -> Bool {
        guard gains.count == Self.frequencies.count, gains.allSatisfy(\.isFinite) else { return false }
        self.gains = gains.map(Self.stepped)
        self.preset = preset.flatMap { name in Preset(rawValue: name) ?? Preset.allCases.first { $0.gains == self.gains } }
        self.isOn = isOn
        save()
        return true
    }

    private static func stepped(_ gain: Double) -> Double { min(range.upperBound, max(range.lowerBound, (gain * 2).rounded() / 2)) }

    public func apply(_ preset: Preset) {
        gains = preset.gains
        self.preset = preset
        save()
    }

    public func set(band: Int, to gain: Double) {
        guard gains.indices.contains(band) else { return }
        gains[band] = Self.stepped(gain)
        preset = Preset.allCases.first { $0.gains == gains }
        save()
    }

    private func save() {
        defaults.set(isOn, forKey: "eq.on")
        defaults.set(gains, forKey: "eq.gains")
        defaults.set(preset?.rawValue, forKey: "eq.preset")
        EQTap.publish(on: isOn, gains: gains)
        onChange?()
    }
}

/// What the render thread reads: one word, ten 6-bit gains (half-dB steps, offset by 32) and the on bit (63).
enum EQTap {
    private static let word = Atomic<UInt64>(0)

    static func publish(on: Bool, gains: [Double]) {
        var bits: UInt64 = on ? 1 << 63 : 0
        for (i, gain) in gains.prefix(10).enumerated() {
            let step = UInt64(max(0, min(63, Int((gain * 2).rounded()) + 32)))
            bits |= step << UInt64(i * 6)
        }
        word.store(bits, ordering: .relaxed)
    }

    static var current: UInt64 { word.load(ordering: .relaxed) }

    static func isOn(_ bits: UInt64) -> Bool { bits & (1 << 63) != 0 }

    static func gain(_ bits: UInt64, band: Int) -> Double {
        Double(Int((bits >> UInt64(band * 6)) & 63) - 32) / 2
    }
}

/// One tap's equalizer: ten filters a channel, retuned (state kept) when the settings change.
struct EQState {
    private var filters: [[Biquad]] = []
    private var tunedBits: UInt64 = 0
    private var rate = 44100.0
    private(set) var isOn = false
    /// Takes down the whole signal by most of the highest boost, so boosts don't clip.
    private var preamp: Double = 1

    mutating func prepare(sampleRate: Double, channels: Int) {
        rate = sampleRate > 0 ? sampleRate : 44100
        filters = Array(repeating: Array(repeating: Biquad(), count: Equalizer.frequencies.count), count: max(1, channels))
        tunedBits = 0
        isOn = false
    }

    /// Called once a block: picks up new settings.
    mutating func update() {
        let bits = EQTap.current
        isOn = EQTap.isOn(bits) && !filters.isEmpty
        guard isOn, bits != tunedBits else { return }
        tunedBits = bits
        var highest = 0.0
        for band in 0..<Equalizer.frequencies.count {
            let gain = EQTap.gain(bits, band: band)
            highest = max(highest, gain)
            let shape: Biquad.Shape = band == 0 ? .lowShelf : band == Equalizer.frequencies.count - 1 ? .highShelf : .peak
            for c in filters.indices {
                filters[c][band].retune(shape, frequency: Equalizer.frequencies[band], gain: gain, sampleRate: rate)
            }
        }
        preamp = pow(10, -highest * 0.7 / 20)
    }

    @inline(__always)
    mutating func run(_ x: Double, channel: Int) -> Double {
        guard isOn, channel < filters.count else { return x }
        var y = x * preamp
        for band in 0..<filters[channel].count { y = filters[channel][band].run(y) }
        return y
    }

    mutating func flush() {
        for c in filters.indices { for b in filters[c].indices { filters[c][b].flush() } }
    }
}

extension Biquad {
    enum Shape { case peak, lowShelf, highShelf }

    /// RBJ cookbook peaking and shelving filters (shelves with slope 1).
    init(_ shape: Shape, frequency: Double, gain: Double, sampleRate: Double, q: Double = 1.1) {
        self.init()
        guard abs(gain) >= 0.01 else { return }
        let a = pow(10, gain / 40)
        let w0 = 2 * Double.pi * min(frequency, sampleRate * 0.45) / sampleRate
        let cw = cos(w0), sw = sin(w0)
        var (b0, b1, b2, a0, a1, a2): (Double, Double, Double, Double, Double, Double)
        switch shape {
        case .peak:
            let alpha = sw / (2 * q)
            (b0, b1, b2) = (1 + alpha * a, -2 * cw, 1 - alpha * a)
            (a0, a1, a2) = (1 + alpha / a, -2 * cw, 1 - alpha / a)
        case .lowShelf:
            let beta = 2 * a.squareRoot() * (sw / 2 * 2.0.squareRoot())
            (b0, b1, b2) = (a * ((a + 1) - (a - 1) * cw + beta), 2 * a * ((a - 1) - (a + 1) * cw), a * ((a + 1) - (a - 1) * cw - beta))
            (a0, a1, a2) = ((a + 1) + (a - 1) * cw + beta, -2 * ((a - 1) + (a + 1) * cw), (a + 1) + (a - 1) * cw - beta)
        case .highShelf:
            let beta = 2 * a.squareRoot() * (sw / 2 * 2.0.squareRoot())
            (b0, b1, b2) = (a * ((a + 1) + (a - 1) * cw + beta), -2 * a * ((a - 1) + (a + 1) * cw), a * ((a + 1) + (a - 1) * cw - beta))
            (a0, a1, a2) = ((a + 1) - (a - 1) * cw + beta, 2 * ((a - 1) - (a + 1) * cw), (a + 1) - (a - 1) * cw - beta)
        }
        self.b0 = b0 / a0; self.b1 = b1 / a0; self.b2 = b2 / a0
        self.a1 = a1 / a0; self.a2 = a2 / a0
    }

    mutating func retune(_ shape: Shape, frequency: Double, gain: Double, sampleRate: Double) {
        let (z1, z2) = (self.z1, self.z2)
        self = Biquad(shape, frequency: frequency, gain: gain, sampleRate: sampleRate)
        self.z1 = z1
        self.z2 = z2
    }
}
