import AVFoundation
import Foundation
import MediaToolbox
import Observation
import Synchronization

/// Karaoke's experimental "Reduce Vocals": lowers what sits in the middle of the stereo picture between about
/// 200 Hz and 6 kHz, where lead vocals live, and keeps the bass, the highs and everything panned to the sides.
///
/// Runs in an `MTAudioProcessingTap` on the `AVPlayerItem`'s audio mix, so only songs `AVPlaybackEngine` plays
/// (YouTube Music, SoundCloud, downloads). Taps don't see HLS audio: a YouTube Music song is switched to the same
/// audio as a plain file when the filter turns on (`StreamResolver.processableStream`); SoundCloud streams only HLS,
/// so only its downloaded songs can be filtered. Off (amount 0) the items carry no tap at all.
///
/// The math, checked offline on a real track with a Python prototype (same biquads): M = (L+R)/2, S = (L-R)/2;
/// Linkwitz-Riley crossovers (two Butterworth biquads each) at 200 Hz and 6 kHz split M into low, mid and high,
/// and the low band passes the 6 kHz LR4 allpass, so the three sum to an allpass (flat within 0.001 dB);
/// M' = low + g·mid + high with g = (1 − amount)², L' = M' + S, R' = M' − S. At full amount M drops about 30 dB
/// at 500 Hz and 50 dB at 1 kHz, −6 dB at the crossovers, under 1 dB below 100 Hz and above 10 kHz. A soft knee at
/// 0.9 keeps the allpass's higher peaks of a loud master from clipping.
@MainActor
@Observable
public final class VocalReduction {
    public static let shared = VocalReduction()

    public enum Status: Sendable, Equatable {
        /// No tap on the song.
        case off
        /// Getting a stream the tap can reach (YouTube Music's file instead of HLS).
        case switching
        case filtering
        /// The song's stream can't be filtered (HLS only).
        case unavailable
    }

    /// 0...1. Changing it moves the running taps at once; crossing 0 adds or removes them.
    public var amount: Double = 0 {
        didSet {
            let clamped = max(0, min(1, amount))
            VocalTap.setAmount(Float(clamped))
            guard (oldValue > 0) != (clamped > 0) || clamped > 0 else { return }
            for engine in engines.compactMap(\.engine) { engine.vocalAmountChanged() }
        }
    }

    public private(set) var statuses: [String: Status] = [:]

    public func status(for trackID: String) -> Status { statuses[trackID] ?? .off }

    func set(_ status: Status, for trackID: String) {
        if statuses[trackID] != status { statuses[trackID] = status }
        if statuses.count > 30 { statuses = statuses.filter { $0.value != .off } }
    }

    private struct WeakEngine { weak var engine: AVPlaybackEngine? }
    @ObservationIgnored private var engines: [WeakEngine] = []

    func register(_ engine: AVPlaybackEngine) {
        engines.removeAll { $0.engine == nil }
        engines.append(WeakEngine(engine: engine))
    }

    /// A stream a tap can process: not HLS.
    public nonisolated static func canTap(_ stream: PlayableStream) -> Bool {
        let mime = stream.mimeType?.lowercased() ?? ""
        return !mime.contains("mpegurl") && stream.url.pathExtension.lowercased() != "m3u8"
    }
}

/// The tap itself. Its callbacks run on the audio render thread: no locks, no allocation, no Swift concurrency.
enum VocalTap {
    private static let amountBits = Atomic<UInt32>(0)

    static func setAmount(_ value: Float) { amountBits.store(value.bitPattern, ordering: .relaxed) }
    static var amount: Float { Float(bitPattern: amountBits.load(ordering: .relaxed)) }

    /// An audio mix whose tap filters `track`, or nil if the tap couldn't be made.
    static func audioMix(for track: AVAssetTrack) -> AVAudioMix? {
        var callbacks = MTAudioProcessingTapCallbacks(
            version: kMTAudioProcessingTapCallbacksVersion_0,
            clientInfo: nil,
            init: { _, _, storageOut in
                storageOut.pointee = Unmanaged.passRetained(VocalTapState()).toOpaque()
            },
            finalize: { tap in
                Unmanaged<VocalTapState>.fromOpaque(MTAudioProcessingTapGetStorage(tap)).release()
            },
            prepare: { tap, _, format in
                Unmanaged<VocalTapState>.fromOpaque(MTAudioProcessingTapGetStorage(tap)).takeUnretainedValue().prepare(format.pointee)
            },
            unprepare: nil,
            process: { tap, frames, _, buffers, framesOut, flagsOut in
                guard MTAudioProcessingTapGetSourceAudio(tap, frames, buffers, flagsOut, nil, framesOut) == noErr else { return }
                let state = Unmanaged<VocalTapState>.fromOpaque(MTAudioProcessingTapGetStorage(tap)).takeUnretainedValue()
                state.process(UnsafeMutableAudioBufferListPointer(buffers), frames: Int(framesOut.pointee))
            })
        var tap: MTAudioProcessingTap?
        guard MTAudioProcessingTapCreate(kCFAllocatorDefault, &callbacks, kMTAudioProcessingTapCreationFlag_PostEffects, &tap) == noErr,
              let tap else { return nil }
        let parameters = AVMutableAudioMixInputParameters(track: track)
        parameters.audioTapProcessor = tap
        let mix = AVMutableAudioMix()
        mix.inputParameters = [parameters]
        return mix
    }
}

/// One RBJ-cookbook biquad in transposed direct form II, in double (a 200 Hz filter at 48 kHz needs the precision).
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

    @inline(__always)
    mutating func run(_ x: Double) -> Double {
        let y = b0 * x + z1
        z1 = b1 * x - a1 * y + z2
        z2 = b2 * x - a2 * y
        return y
    }

    /// Denormals in a decaying state cost a lot of CPU on silence.
    mutating func flush() {
        if abs(z1) < 1e-20 { z1 = 0 }
        if abs(z2) < 1e-20 { z2 = 0 }
    }
}

/// The crossover's nine biquads.
struct VocalCrossover {
    var low1 = Biquad(), low2 = Biquad(), lowAllPass = Biquad()
    var rest1 = Biquad(), rest2 = Biquad()
    var mid1 = Biquad(), mid2 = Biquad()
    var high1 = Biquad(), high2 = Biquad()

    static let lowEdge = 200.0
    static let highEdge = 6000.0

    init() {}

    init(sampleRate: Double) {
        low1 = Biquad(.lowPass, frequency: Self.lowEdge, sampleRate: sampleRate)
        low2 = low1
        lowAllPass = Biquad(.allPass, frequency: Self.highEdge, sampleRate: sampleRate)
        rest1 = Biquad(.highPass, frequency: Self.lowEdge, sampleRate: sampleRate)
        rest2 = rest1
        mid1 = Biquad(.lowPass, frequency: Self.highEdge, sampleRate: sampleRate)
        mid2 = mid1
        high1 = Biquad(.highPass, frequency: Self.highEdge, sampleRate: sampleRate)
        high2 = high1
    }

    /// M' for one sample of M, with the mid band at `gain`.
    @inline(__always)
    mutating func run(_ m: Double, gain: Double) -> Double {
        let low = lowAllPass.run(low2.run(low1.run(m)))
        let rest = rest2.run(rest1.run(m))
        let mid = mid2.run(mid1.run(rest))
        let high = high2.run(high1.run(rest))
        return low + gain * mid + high
    }

    mutating func flush() {
        low1.flush(); low2.flush(); lowAllPass.flush(); rest1.flush(); rest2.flush()
        mid1.flush(); mid2.flush(); high1.flush(); high2.flush()
    }
}

/// One tap's state. Touched only by the tap's callbacks (render thread), one at a time.
final class VocalTapState {
    private var crossover = VocalCrossover()
    private var gain: Double = 1
    /// Float32, two channels, interleaved or not; anything else passes through.
    private var usable = false
    private var interleaved = false

    func prepare(_ format: AudioStreamBasicDescription) {
        let isFloat = format.mFormatFlags & kAudioFormatFlagIsFloat != 0 && format.mBitsPerChannel == 32
        usable = isFloat && format.mChannelsPerFrame == 2
        interleaved = format.mFormatFlags & kAudioFormatFlagIsNonInterleaved == 0
        crossover = VocalCrossover(sampleRate: format.mSampleRate > 0 ? format.mSampleRate : 44100)
        gain = Double(Self.gain(VocalTap.amount))
    }

    /// The mid band's gain for an amount: (1 − amount)², so the slider's middle is already clearly quieter.
    static func gain(_ amount: Float) -> Float {
        let keep = 1 - max(0, min(1, amount))
        return keep * keep
    }

    func process(_ buffers: UnsafeMutableAudioBufferListPointer, frames: Int) {
        guard usable, frames > 0 else { return }
        let left: UnsafeMutablePointer<Float>, right: UnsafeMutablePointer<Float>, stride: Int
        if interleaved {
            guard buffers.count >= 1, let data = buffers[0].mData else { return }
            let samples = data.assumingMemoryBound(to: Float.self)
            (left, right, stride) = (samples, samples + 1, 2)
        } else {
            guard buffers.count >= 2, let l = buffers[0].mData, let r = buffers[1].mData else { return }
            (left, right, stride) = (l.assumingMemoryBound(to: Float.self), r.assumingMemoryBound(to: Float.self), 1)
        }
        // The amount moves in a straight line across the block: no zipper noise when the slider moves.
        let target = Double(Self.gain(VocalTap.amount))
        let start = gain
        let step = (target - start) / Double(frames)
        var x = crossover
        for i in 0..<frames {
            let l = Double(left[i * stride]), r = Double(right[i * stride])
            let mid = x.run((l + r) * 0.5, gain: start + step * Double(i + 1))
            let side = (l - r) * 0.5
            left[i * stride] = Self.limit(Float(mid + side))
            right[i * stride] = Self.limit(Float(mid - side))
        }
        x.flush()
        crossover = x
        gain = target
    }

    /// Untouched below 0.9; above, a tanh curve toward 1.
    @inline(__always)
    static func limit(_ v: Float) -> Float {
        let a = abs(v)
        guard a > 0.9 else { return v }
        return (v < 0 ? -1 : 1) * (0.9 + 0.1 * tanh((a - 0.9) / 0.1))
    }
}
