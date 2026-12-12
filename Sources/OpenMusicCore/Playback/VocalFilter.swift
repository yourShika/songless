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

    /// The equalizer turned on or off: taps on (or off) every item, as for the slider crossing zero.
    func refreshTaps() {
        for engine in engines.compactMap(\.engine) { engine.vocalAmountChanged() }
    }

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

    /// An audio mix whose tap filters `track` and turns it up by `gain`, or nil if the tap couldn't be made.
    static func audioMix(for track: AVAssetTrack, gain: TapGain) -> AVAudioMix? {
        var callbacks = MTAudioProcessingTapCallbacks(
            version: kMTAudioProcessingTapCallbacksVersion_0,
            clientInfo: Unmanaged.passRetained(gain).toOpaque(),
            init: { _, clientInfo, storageOut in
                let gain = Unmanaged<TapGain>.fromOpaque(clientInfo!).takeRetainedValue()
                storageOut.pointee = Unmanaged.passRetained(VocalTapState(turnUp: gain)).toOpaque()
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

/// What a song's tap turns it up by: Sound Check's share above AVPlayer's full volume (1...2). Written on the main
/// thread, read by the audio thread.
final class TapGain: Sendable {
    private let bits = Atomic<UInt32>(Float(1).bitPattern)

    var value: Float {
        get { Float(bitPattern: bits.load(ordering: .relaxed)) }
        set { bits.store(newValue.bitPattern, ordering: .relaxed) }
    }
}

/// The tap's last step: the song turned up, its peaks held below clipping (`PeakLimiter`). Mono and stereo; anything
/// else passes through.
struct TapBooster {
    private var limiter = PeakLimiter()

    mutating func prepare(sampleRate: Double, gain: Float) {
        limiter = PeakLimiter(sampleRate: sampleRate, gain: Double(gain))
    }

    mutating func run(_ buffers: UnsafeMutableAudioBufferListPointer, frames: Int, interleaved: Bool, channels: Int, gain: Float) {
        guard limiter.begin(gain: Double(gain), frames: frames) else { return }
        let left: UnsafeMutablePointer<Float>, right: UnsafeMutablePointer<Float>?, stride: Int
        guard channels == 1 || channels == 2, buffers.count >= 1, let data = buffers[0].mData else { return }
        left = data.assumingMemoryBound(to: Float.self)
        if channels == 1 {
            (right, stride) = (nil, 1)
        } else if interleaved {
            (right, stride) = (left + 1, 2)
        } else {
            guard buffers.count >= 2, let second = buffers[1].mData else { return }
            (right, stride) = (second.assumingMemoryBound(to: Float.self), 1)
        }
        var x = limiter
        for i in 0..<frames {
            let l = Double(left[i * stride]), r = right.map { Double($0[i * stride]) } ?? 0
            let m = x.next(peak: max(abs(l), abs(r)))
            left[i * stride] = Float(l * m)
            if let right { right[i * stride] = Float(r * m) }
        }
        limiter = x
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
    private var eq = EQState()
    private var gain: Double = 1
    /// Float32, two channels, interleaved or not; anything else passes through.
    private var usable = false
    private var interleaved = false
    private let turnUp: TapGain
    private var booster = TapBooster()

    init(turnUp: TapGain = TapGain()) { self.turnUp = turnUp }

    func prepare(_ format: AudioStreamBasicDescription) {
        let isFloat = format.mFormatFlags & kAudioFormatFlagIsFloat != 0 && format.mBitsPerChannel == 32
        usable = isFloat && format.mChannelsPerFrame == 2
        interleaved = format.mFormatFlags & kAudioFormatFlagIsNonInterleaved == 0
        crossover = VocalCrossover(sampleRate: format.mSampleRate > 0 ? format.mSampleRate : 44100)
        eq.prepare(sampleRate: format.mSampleRate, channels: 2)
        booster.prepare(sampleRate: format.mSampleRate, gain: turnUp.value)
        gain = Double(Self.gain(VocalTap.amount))
    }

    /// The mid band's gain for an amount: (1 − amount)², so the slider's middle is already clearly quieter.
    static func gain(_ amount: Float) -> Float {
        let keep = 1 - max(0, min(1, amount))
        return keep * keep
    }

    func process(_ buffers: UnsafeMutableAudioBufferListPointer, frames: Int) {
        guard usable, frames > 0 else { return }
        filter(buffers, frames: frames)
        booster.run(buffers, frames: frames, interleaved: interleaved, channels: 2, gain: turnUp.value)
    }

    private func filter(_ buffers: UnsafeMutableAudioBufferListPointer, frames: Int) {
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
        eq.update()
        // Only the equalizer (Reduce Vocals at 0): the crossover, an allpass then, stays out of the way.
        let vocals = target < 0.9999 || start < 0.9999
        guard vocals || eq.isOn else { return }
        let step = (target - start) / Double(frames)
        var x = crossover
        var e = eq
        for i in 0..<frames {
            var l = Double(left[i * stride]), r = Double(right[i * stride])
            if vocals {
                let mid = x.run((l + r) * 0.5, gain: start + step * Double(i + 1))
                let side = (l - r) * 0.5
                (l, r) = (mid + side, mid - side)
            }
            l = e.run(l, channel: 0)
            r = e.run(r, channel: 1)
            left[i * stride] = Self.limit(Float(l))
            right[i * stride] = Self.limit(Float(r))
        }
        x.flush()
        e.flush()
        crossover = x
        eq = e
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
