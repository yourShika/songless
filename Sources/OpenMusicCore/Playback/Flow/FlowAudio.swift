import AVFoundation
import Foundation
import MediaToolbox
import Synchronization

// MARK: - Analysis

/// Measures the beat at a song's start and end for Flow. A downloaded song is decoded from the file; a stream from
/// two pieces fetched on their own (its first 45 s and last 60 s, as Skip Silence does). Kept by the recording that plays
/// in Application Support, so a song is measured once.
public final class FlowAnalyzer: @unchecked Sendable {
    public static let shared = FlowAnalyzer()

    static let introPiece: TimeInterval = 45
    static let tailPiece: TimeInterval = 60
    /// Decoded at this rate, mono: enough for beats, a twentieth of the work of 44.1 kHz stereo.
    static let rate: Double = 11025

    private let lock = NSLock()
    private var results: [String: FlowInfo] = [:]
    private var running: [String: Task<(info: FlowInfo?, reached: Bool), Never>] = [:]
    /// How long songs really are (`lasts`).
    private var lengths: [String: TimeInterval] = [:]
    /// Songs that couldn't be measured, and when: not tried again for `failedFor`.
    private var failed: [String: Date] = [:]
    static let failedFor: TimeInterval = 30 * 60
    /// Those of them whose audio couldn't be fetched because the connection failed: measured when asked again.
    private var unreached: Set<String> = []
    private let file: URL?
    private var saveScheduled = false
    /// What was measured around places chosen in the middle of a song.
    let stretches: FlowStretches
    private var hooks: MeasurementHooks<FlowInfo>?

    /// Other devices' measurements count where this one has none, and get this one's.
    public func share(_ hooks: MeasurementHooks<FlowInfo>) {
        lock.withLock { self.hooks = hooks }
    }

    init(file: URL? = FlowAnalyzer.defaultURL) {
        self.file = file
        stretches = FlowStretches(file: file?.deletingLastPathComponent().appendingPathComponent("flow-places.json"))
        if let file, let data = try? Data(contentsOf: file), let saved = try? JSONDecoder().decode([String: FlowInfo].self, from: data) {
            results = saved
        }
    }

    static var defaultURL: URL? {
        FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask).first?
            .appendingPathComponent("flow-beats.json")
    }

    /// By the recording that plays (C#: `FlowAnalyzer.Key`): a stand-in from another service has its own timing, and a
    /// download may hold another recording than the one that streams. `stream`: the one that is open, which may be from before
    /// a download came; nil, what plays when the song is opened now.
    public static func key(for track: Track, stream: PlayableStream? = nil) -> String {
        if let stream { return stream.audioID ?? track.id }
        return DownloadStore.shared.audioID(of: track) ?? track.id
    }

    /// What is known of the song: the better one of this device's and the others' (its own first).
    public func cached(_ track: Track, stream: PlayableStream? = nil) -> FlowInfo? { cached(id: Self.key(for: track, stream: stream)) }

    private func cached(id: String) -> FlowInfo? {
        let (own, hooks) = lock.withLock { (results[id], self.hooks) }
        if let own, own.isCurrent { return own }
        let other = hooks?.others(id)
        guard let own else { return other }
        return own.or(other)
    }

    /// What is known by the id of the audio (`key(for:)`), also from another device, for lists.
    public func shown(id: String) -> FlowInfo? {
        let (own, hooks) = lock.withLock { (results[id], self.hooks) }
        return own ?? hooks?.othersToShow(id)
    }

    /// How long the audio really is, by `key(for:)`, once its player opened it or its pieces were fetched. A measurement made
    /// before that was kept holds the service's length, up to 2 s off: planned back from that end, the editor's transition
    /// lies a bar from where the player puts it. (C#: `FlowAnalyzer.Lasts`.)
    public func lasts(_ id: String, _ seconds: TimeInterval) {
        guard seconds.isFinite, seconds > 0 else { return }
        let isNew: Bool = lock.withLock {
            if lengths.count > 3000 { lengths.removeAll() }
            lengths[id] = seconds
            guard let own = results[id], own.length.map({ abs($0 - seconds) >= 0.05 }) ?? true else { return false }
            results[id]?.length = seconds
            return true
        }
        if isNew { scheduleSave() }
    }

    /// The measurement with the song's real length, as far as it is known.
    public func sized(_ info: FlowInfo, id: String) -> FlowInfo {
        guard let real = lock.withLock({ lengths[id] }) else { return info }
        var info = info
        info.length = real
        return info
    }

    /// How many songs are measured.
    public var count: Int { lock.withLock { results.count } }

    /// What is known of the song's tempo, for a list.
    public func shown(_ track: Track) -> FlowInfo? {
        if let known = cached(track) { return known }
        return lock.withLock { hooks }?.othersToShow(Self.key(for: track))
    }

    /// What was measured on this device itself, by `key(for:)`.
    public func own(_ key: String) -> FlowInfo? { lock.withLock { results[key] } }

    /// How loud the song is as measured on this device (`FlowInfo.loudness`): nil when it wasn't.
    public func loudness(_ track: Track, stream: PlayableStream? = nil) -> Double? { own(Self.key(for: track, stream: stream))?.loudness }

    /// The song couldn't be measured a little while ago (it isn't tried again for half an hour): Flow plans without its
    /// beat instead of waiting for one.
    public func hasFailed(_ track: Track, stream: PlayableStream? = nil) -> Bool {
        let key = Self.key(for: track, stream: stream)
        return lock.withLock { failed[key].map { Date().timeIntervalSince($0) < Self.failedFor } ?? false }
    }

    /// The last try failed at the connection, not at the song: it says nothing about its beat.
    public func wasUnreached(_ track: Track, stream: PlayableStream? = nil) -> Bool {
        let key = Self.key(for: track, stream: stream)
        return lock.withLock { unreached.contains(key) }
    }

    /// Whether the song can be measured at all (a file, or a stream with pieces to fetch).
    public static func canMeasure(_ stream: PlayableStream) -> Bool { stream.isLocal || stream.silenceSource != nil }

    /// `detailed`: for a transition, a measurement by an older version (`FlowInfo.isCurrent`) is made again (lists are
    /// content with it: their songs would all be fetched again). What is known is kept if that fails.
    /// `loudness`: one measured here before its loudness was is made again (Sound Check for a song whose service doesn't
    /// say how loud it is).
    public func info(for track: Track, stream: PlayableStream, detailed: Bool = false, loudness: Bool = false) async -> FlowInfo? {
        let key = Self.key(for: track, stream: stream)
        let known = cached(id: key)
        if let known, !detailed || known.isCurrent, !loudness || own(key)?.loudness != nil { return known }
        let title = track.title
        // `withLock`: plain lock()/unlock() aren't allowed in async code.
        let found: (hit: FlowInfo?, task: Task<(info: FlowInfo?, reached: Bool), Never>?) = lock.withLock {
            if let hit = results[key], !detailed || hit.isCurrent, !loudness || hit.loudness != nil { return (hit, nil) }
            if let existing = running[key] { return (nil, existing) }
            if let at = failed[key], !unreached.contains(key), Date().timeIntervalSince(at) < Self.failedFor { return (nil, nil) }
            let task = Task.detached(priority: .utility) { () -> (info: FlowInfo?, reached: Bool) in
                do {
                    if stream.isMeasuredByPieces { return (try await Self.measureEnds(stream), true) }
                    if stream.isLocal { return (try await Self.measureFile(stream.url), true) }
                    guard let source = stream.silenceSource else { return (nil, true) }
                    return (try await Self.measure(source), true)
                } catch {
                    diag("flow", "couldn't measure \(title): \(stream.logged(error))")
                    return (nil, !ConnectionErrors.isConnection(error))
                }
            }
            running[key] = task
            return (nil, task)
        }
        if let hit = found.hit { return hit }
        guard let task = found.task else { return known }
        let (measured, reached) = await task.value
        // (several may wait for one measurement: what is there by then counts, the first one's or the old one)
        let info = measured?.remembering(cached(id: key))
        lock.withLock {
            running[key] = nil
            if reached { unreached.remove(key) } else { unreached.insert(key) }
            if let info {
                results[key] = info
                lengths[key] = info.length
                failed[key] = nil
            } else {
                failed[key] = Date()
                if failed.count > 500 { failed.removeAll() }
            }
            if results.count > 3000 { results.removeAll() }
        }
        if let info {
            let tempo = { (g: BeatGrid?) in g.map { String(format: "%.1f BPM (%.0f %%)", $0.bpm, $0.confidence * 100) } ?? "no beat" }
            diag("flow", "\(track.title): start \(tempo(info.intro)), end \(tempo(info.tail))")
            scheduleSave()
            lock.withLock { hooks }?.onMeasured(key, info)
        }
        return info ?? known
    }

    // MARK: Around a chosen place

    /// What is known around a place chosen in a song (`FlowStretches.at`). Nothing is measured by asking. `info`: as measured.
    public func at(_ info: FlowInfo, audioID: String, place: TimeInterval?, leaving: Bool, length: TimeInterval?, stream: PlayableStream? = nil) -> FlowPlace {
        stretches.at(info, audioID: audioID, place: place, leaving: leaving, length: length, link: stream?.url)
    }

    public func isMeasuringStretch(_ audioID: String, start: TimeInterval) -> Bool { stretches.isMeasuring(audioID, start: start) }

    /// Measures the piece of a song that begins at `start` (`FlowPlace.stretch`), from the file or the link there is already:
    /// nothing is looked up for it, and only that piece is fetched.
    @discardableResult
    public func stretch(_ audioID: String, stream: PlayableStream, start: TimeInterval) async -> BeatGrid? {
        await stretches.stretch(audioID, link: stream.url, expiresAt: stream.expiresAt, start: start) {
            // Where the song ends in a file that holds it several times.
            let pass = LoopedUploads.shared.pass(of: audioID).flatMap { $0 > start ? $0 : nil }
            let end = min(start + TransitionPlaces.stretch, pass ?? .infinity)
            guard let samples = try await Self.decode(stream, from: start, to: end) else { return nil }
            return FlowStretches.Piece(grid: BeatAnalyzer.analyze(samples, sampleRate: Self.rate, startTime: start),
                                       wave: FlowWaveform.make(samples[...], rate: Self.rate, start: start))
        }
    }

    /// The song from `from` to `to` (s), the first sample exactly there. Nil: it can't be read that way.
    static func decode(_ stream: PlayableStream, from: TimeInterval, to: TimeInterval) async throws -> [Float]? {
        if stream.isLocal { return try await decode(stream.url, from: from, to: to) }
        guard let source = stream.silenceSource else { return nil }
        let piece = try await StreamPieces.fetch(source, from: max(0, from - warmUp), to: to)
        return try await withFile(piece.data) { try await decode($0, from: from, to: to, begins: piece.start) }
    }

    private func scheduleSave() {
        guard let file else { return }
        let first: Bool = lock.withLock {
            defer { saveScheduled = true }
            return !saveScheduled
        }
        guard first else { return }
        Task.detached(priority: .background) { [self] in
            try? await Task.sleep(for: .seconds(3))
            let snapshot: [String: FlowInfo] = lock.withLock {
                saveScheduled = false
                return results
            }
            guard let data = try? JSONEncoder().encode(snapshot) else { return }
            try? FileManager.default.createDirectory(at: file.deletingLastPathComponent(), withIntermediateDirectories: true)
            try? data.write(to: file, options: .atomic)
        }
    }

    static func measureFile(_ url: URL) async throws -> FlowInfo? {
        let samples = try await decode(url)
        let length = Double(samples.count) / rate
        let introCount = min(samples.count, Int(introPiece * rate))
        let tailCount = min(samples.count, Int(tailPiece * rate))
        let intro = BeatAnalyzer.measure(Array(samples[0..<introCount]), sampleRate: rate)
        let tailStart = length - Double(tailCount) / rate
        let tail = BeatAnalyzer.measure(Array(samples[(samples.count - tailCount)...]), sampleRate: rate, startTime: tailStart)
        return FlowInfo(intro: intro.grid, tail: tail.grid, lead: lead(samples), length: length, loudness: loudnessOf([samples]), analyzer: BeatAnalyzer.version,
                        introBefore: intro.before, tailBefore: tail.before)
    }

    /// A long file: the same two pieces of it as of a stream.
    static func measureEnds(_ stream: PlayableStream) async throws -> FlowInfo? {
        let length = try await stream.measuredLength(stream.makeAsset())
        let tailStart = max(0, length - tailPiece)
        let introSamples = try await decode(stream.url, from: 0, to: introPiece)
        let tailSamples = try await decode(stream.url, from: tailStart, to: length)
        let intro = BeatAnalyzer.measure(introSamples, sampleRate: rate)
        let tail = BeatAnalyzer.measure(tailSamples, sampleRate: rate, startTime: tailStart)
        return FlowInfo(intro: intro.grid, tail: tail.grid, lead: lead(introSamples), length: length, loudness: loudnessOf([introSamples, tailSamples]),
                        analyzer: BeatAnalyzer.version, introBefore: intro.before, tailBefore: tail.before)
    }

    /// The pieces' loudness together (`LoudnessMeter` at `rate`, mono). What lies above half the rate isn't in them, so
    /// it reads a little low; near enough to even out services.
    static func loudnessOf(_ pieces: [[Float]]) -> Double? {
        var meter = LoudnessMeter(rate: rate, channels: 1)
        for piece in pieces { piece.withUnsafeBufferPointer { meter.add($0) } }
        return meter.relativeDB
    }

    static func measure(_ source: SilenceSource) async throws -> FlowInfo? {
        let pieces = try await StreamPieces.fetch(source, intro: introPiece, tail: tailPiece)
        let introSamples = try await decode(pieces.intro)
        let intro = BeatAnalyzer.measure(introSamples, sampleRate: rate)
        var tail: (grid: BeatGrid?, before: BeatGrid?)
        var tailSamples: [Float] = []
        if let data = pieces.tail, let start = pieces.tailStart {
            tailSamples = try await decode(data)
            tail = BeatAnalyzer.measure(tailSamples, sampleRate: rate, startTime: start)
        } else if pieces.length <= introPiece + 1 {
            // A short song: the intro piece is all of it.
            tail = intro
        }
        return FlowInfo(intro: intro.grid, tail: tail.grid, lead: lead(introSamples), length: pieces.length, loudness: loudnessOf([introSamples, tailSamples]),
                        analyzer: BeatAnalyzer.version, introBefore: intro.before, tailBefore: tail.before)
    }

    /// Seconds before the first sample above −45 dBFS.
    static func lead(_ x: [Float]) -> TimeInterval {
        let limit: Float = 0.0056
        return Double(x.firstIndex { abs($0) > limit } ?? 0) / rate
    }

    /// A fetched piece, which AVFoundation reads from a file.
    private static func withFile<T>(_ data: Data, _ read: (URL) async throws -> T) async throws -> T {
        let file = FileManager.default.temporaryDirectory.appendingPathComponent("flow-\(UUID().uuidString).mp4")
        defer { try? FileManager.default.removeItem(at: file) }
        try data.write(to: file)
        return try await read(file)
    }

    static func decode(_ data: Data) async throws -> [Float] { try await withFile(data) { try await decode($0) } }

    /// The file as mono float samples at `rate`.
    static func decode(_ url: URL) async throws -> [Float] {
        var samples: [Float] = []
        samples.reserveCapacity(Int(rate * 70))
        try await read(AVURLAsset(url: url), nil) { next, _ in
            samples.append(contentsOf: next)
            return true
        }
        return samples
    }

    /// Decoded before a piece and left out (s): a decoder begins in the middle of a song without what came before.
    private static let warmUp = 0.25

    /// A piece of the file as mono float samples at `rate`, the first one exactly at `from`. `begins`: where in the song the file
    /// begins; `from` and `to` are the song's.
    static func decode(_ url: URL, from: TimeInterval, to: TimeInterval, begins: TimeInterval = 0) async throws -> [Float] {
        var piece = SoundPiece(from: from, to: to, rate: rate)
        let start = max(0, from - begins - warmUp)
        // (an MP3's places are guessed otherwise)
        let asset = AVURLAsset(url: url, options: [AVURLAssetPreferPreciseDurationAndTimingKey: true])
        let range = CMTimeRange(start: CMTime(seconds: start, preferredTimescale: 48_000), end: CMTime(seconds: max(start, to - begins), preferredTimescale: 48_000))
        try await read(asset, range) { next, at in
            piece.add(next, at: begins + at)
            return !piece.isFull
        }
        return piece.samples
    }

    /// Reads mono float samples at `rate`, all or a range of the file, until `next` returns false: the samples, and where the
    /// first of them is in the file (s).
    private static func read(_ asset: AVURLAsset, _ range: CMTimeRange?, _ next: ([Float], TimeInterval) -> Bool) async throws {
        guard let track = try await asset.loadTracks(withMediaType: .audio).first else { throw FragmentedMP4.Failure("no audio track") }
        let reader = try AVAssetReader(asset: asset)
        let output = AVAssetReaderTrackOutput(track: track, outputSettings: [
            AVFormatIDKey: kAudioFormatLinearPCM,
            AVLinearPCMBitDepthKey: 32,
            AVLinearPCMIsFloatKey: true,
            AVLinearPCMIsBigEndianKey: false,
            AVLinearPCMIsNonInterleaved: false,
            AVSampleRateKey: rate,
            AVNumberOfChannelsKey: 1,
        ])
        output.alwaysCopiesSampleData = false
        guard reader.canAdd(output) else { throw FragmentedMP4.Failure("can't read audio") }
        reader.add(output)
        if let range { reader.timeRange = range }
        guard reader.startReading() else { throw reader.error ?? FragmentedMP4.Failure("can't read audio") }
        while let buffer = output.copyNextSampleBuffer() {
            try Task.checkCancellation()
            guard let block = CMSampleBufferGetDataBuffer(buffer) else { continue }
            let count = CMBlockBufferGetDataLength(block) / MemoryLayout<Float>.size
            guard count > 0 else { continue }
            var samples = [Float](repeating: 0, count: count)
            let status = samples.withUnsafeMutableBytes { raw in
                CMBlockBufferCopyDataBytes(block, atOffset: 0, dataLength: count * MemoryLayout<Float>.size, destination: raw.baseAddress!)
            }
            guard status == kCMBlockBufferNoErr else { continue }
            let at = CMSampleBufferGetPresentationTimeStamp(buffer).seconds
            if !next(samples, at.isFinite ? at : range?.start.seconds ?? 0) {
                reader.cancelReading()
                return
            }
        }
        if reader.status == .failed { throw reader.error ?? FragmentedMP4.Failure("decoding failed") }
    }
}

// MARK: - Effects

/// Where the song that leaves in a crossfade by place begins to go (its place, written from the main thread when the new
/// one is heard, read by its tap), and over how much of it.
final class LeavingPlace: Sendable {
    private let start = Atomic<UInt64>(Double.infinity.bitPattern)
    let length: TimeInterval

    init(length: TimeInterval) { self.length = max(0.01, length) }

    var from: TimeInterval {
        get { Double(bitPattern: start.load(ordering: .relaxed)) }
        set { start.store(newValue.bitPattern, ordering: .relaxed) }
    }

    /// How far it has gone at `seconds` of it, 0...1.
    func part(at seconds: TimeInterval) -> Double { max(0, min(1, (seconds - from) / length)) }
}

/// The effect settings a transition writes from the main thread and the audio thread reads, one per player.
final class FlowFXControl: Sendable {
    private let highPass = Atomic<UInt32>(0)
    private let lowPass = Atomic<UInt32>(0)
    private let echoSend = Atomic<UInt32>(0)
    private let echoFeedback = Atomic<UInt32>(0)
    private let echoDelay = Atomic<UInt32>(0)
    private let dry = Atomic<UInt32>(Float(1).bitPattern)
    private let rendered = Atomic<UInt64>(0)
    private let place = Atomic<UInt64>(0)
    private struct Planned: Sendable {
        var mix: (@Sendable (TimeInterval) -> FlowFX)?
        var shaped = ShapedRange()
        /// `settle`'s glide (seconds of the song): over once the tap works past it, or somewhere before it (the song was put
        /// there: it would hear the glide again).
        var settling: ClosedRange<TimeInterval>?
    }
    private let planned = Mutex(Planned())
    private let listening = Mutex<FlowHearing?>(nil)

    /// The transition's `FlowListener` for this song while it is mixed by place: the tap tells it the sound, and turns the
    /// next song up by what it says. Nil: nobody listens.
    var hearing: FlowHearing? {
        get { listening.withLock { $0 } }
        set { listening.withLock { $0 = newValue } }
    }

    /// What to do to the sound by its place in the song (seconds), its volume too, instead of `set`'s settings (there the
    /// volume is the player's). AVPlayer hands the tap its sound ahead of time: set by the clock, a filter comes that much
    /// off, and a volume set from the main thread stands still whenever the app is busy.
    var mix: (@Sendable (TimeInterval) -> FlowFX)? {
        get { planned.withLock { $0.mix } }
        set { planned.withLock { $0 = Planned(mix: newValue) } }
    }

    /// For the tap, which works on the sound at `seconds` now.
    func mixing(at seconds: TimeInterval) -> (@Sendable (TimeInterval) -> FlowFX)? {
        planned.withLock {
            if let glide = $0.settling, seconds > glide.upperBound + 1 || seconds < glide.lowerBound - 0.05 { $0 = Planned() }
            if $0.mix != nil { $0.shaped.reach(seconds) }
            return $0.mix
        }
    }

    /// Whether what is heard at `seconds` has `mix` in it already, its volume included. If not (handed over before `mix` was
    /// set, or a format the tap can't work on), the player's volume does it.
    func shapes(_ seconds: TimeInterval) -> Bool { planned.withLock { $0.mix != nil && $0.shaped.holds(seconds) } }

    /// Back to nothing.
    func clear() {
        mix = nil
        hearing = nil
        set(.neutral)
    }

    /// Back to nothing from where the tap has worked: what it has worked already stays as it is, and from there the sound,
    /// `from` at that place, glides back to untouched over `seconds` (FRAGE-02: instead of the song being worked again, which
    /// a seek does with a gap in it).
    func settle(from: FlowFX, over seconds: TimeInterval = 0.5) {
        let start = reached
        hearing = nil
        set(.neutral)
        let glide: @Sendable (TimeInterval) -> FlowFX = { at in at <= start ? .neutral : from.glide(toNeutral: (at - start) / seconds) }
        planned.withLock { $0 = Planned(mix: glide, settling: start...(start + max(0, seconds))) }
    }

    /// The tap has worked up to here (seconds of the song).
    var reached: TimeInterval { Double(bitPattern: place.load(ordering: .relaxed)) }
    func reach(_ seconds: TimeInterval) { place.store(seconds.bitPattern, ordering: .relaxed) }

    /// What the tap turns the song up by, for Sound Check.
    let gain = TapGain()

    /// Frames the tap has seen: it stops counting when AVPlayer stops sending the song's sound.
    var renderedFrames: UInt64 { rendered.load(ordering: .relaxed) }
    func countFrames(_ n: Int) { rendered.add(UInt64(max(0, n)), ordering: .relaxed) }

    func set(_ fx: FlowFX) {
        highPass.store(fx.highPass.bitPattern, ordering: .relaxed)
        lowPass.store(fx.lowPass.bitPattern, ordering: .relaxed)
        echoSend.store(fx.echoSend.bitPattern, ordering: .relaxed)
        echoFeedback.store(fx.echoFeedback.bitPattern, ordering: .relaxed)
        echoDelay.store(fx.echoDelay.bitPattern, ordering: .relaxed)
        dry.store(fx.dry.bitPattern, ordering: .relaxed)
    }

    var current: FlowFX {
        var fx = FlowFX()
        fx.highPass = Float(bitPattern: highPass.load(ordering: .relaxed))
        fx.lowPass = Float(bitPattern: lowPass.load(ordering: .relaxed))
        fx.echoSend = Float(bitPattern: echoSend.load(ordering: .relaxed))
        fx.echoFeedback = Float(bitPattern: echoFeedback.load(ordering: .relaxed))
        fx.echoDelay = Float(bitPattern: echoDelay.load(ordering: .relaxed))
        fx.dry = Float(bitPattern: dry.load(ordering: .relaxed))
        return fx
    }

    /// An audio mix with a tap that runs the filters and the echo `control` asks for (all off = the sound untouched).
    static func audioMix(for track: AVAssetTrack, control: FlowFXControl) -> AVAudioMix? {
        var callbacks = MTAudioProcessingTapCallbacks(
            version: kMTAudioProcessingTapCallbacksVersion_0,
            clientInfo: Unmanaged.passRetained(control).toOpaque(),
            init: { _, clientInfo, storageOut in
                let control = Unmanaged<FlowFXControl>.fromOpaque(clientInfo!).takeRetainedValue()
                storageOut.pointee = Unmanaged.passRetained(FlowTapState(control: control)).toOpaque()
            },
            finalize: { tap in
                Unmanaged<FlowTapState>.fromOpaque(MTAudioProcessingTapGetStorage(tap)).release()
            },
            prepare: { tap, _, format in
                Unmanaged<FlowTapState>.fromOpaque(MTAudioProcessingTapGetStorage(tap)).takeUnretainedValue().prepare(format.pointee)
            },
            unprepare: nil,
            process: { tap, frames, _, buffers, framesOut, flagsOut in
                var range = CMTimeRange.invalid
                guard MTAudioProcessingTapGetSourceAudio(tap, frames, buffers, flagsOut, &range, framesOut) == noErr else { return }
                let state = Unmanaged<FlowTapState>.fromOpaque(MTAudioProcessingTapGetStorage(tap)).takeUnretainedValue()
                state.process(UnsafeMutableAudioBufferListPointer(buffers), frames: Int(framesOut.pointee), range: range)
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

/// Who listens to a song of a transition (`FlowFXControl.hearing`): the listener, and whether this is the next song
/// (turned up by it) or the last one (only heard).
struct FlowHearing: Sendable {
    let listener: FlowListener
    let incoming: Bool

    /// Who still listens at `seconds` of the song once its transition's mix is gone.
    func after(_ seconds: TimeInterval) -> FlowHearing? { incoming && listener.carries(seconds) ? self : nil }
}

/// The audio thread's side: per channel two high-pass and two low-pass stages (24 dB/octave) and an echo line.
final class FlowTapState {
    private let control: FlowFXControl
    private var rate = 44100.0
    private var usable = false
    private var interleaved = false
    private var channels = 2
    private var hp: [[Biquad]] = [], lp: [[Biquad]] = []
    private var tuned = (hp: Float(0), lp: Float(0))
    private var delay: [[Float]] = []
    private var writeIndex = 0
    private var eq = EQState()
    private var booster = TapBooster()
    private var ramp = GainRamp()
    /// Flow Experimental's bands, width and room, and where each channel's piece of sound is for it.
    private var shaper: FlowShaper?
    private var pieces: UnsafeMutablePointer<UnsafeMutablePointer<Float>>?
    /// Where the next sound should begin (seconds of the song): elsewhere, the song was put there.
    private var expected = TimeInterval.nan

    init(control: FlowFXControl) { self.control = control }

    deinit { pieces?.deallocate() }

    func prepare(_ format: AudioStreamBasicDescription) {
        rate = format.mSampleRate
        usable = format.mFormatFlags & kAudioFormatFlagIsFloat != 0 && format.mBitsPerChannel == 32
        interleaved = format.mFormatFlags & kAudioFormatFlagIsNonInterleaved == 0
        channels = max(1, Int(format.mChannelsPerFrame))
        hp = Array(repeating: [Biquad(), Biquad()], count: channels)
        lp = hp
        tuned = (0, 0)
        delay = Array(repeating: [Float](repeating: 0, count: Int(rate * 2.2)), count: channels)
        writeIndex = 0
        soft = Soft()
        held = .neutral
        echoed = false
        ramp = GainRamp()
        eq.prepare(sampleRate: rate, channels: channels)
        booster.prepare(sampleRate: rate, gain: control.gain.value)
        lift = 1
        mono = [Float](repeating: 0, count: max(1, Int(rate * 0.006)))
        shaper = FlowShaper(sampleRate: rate, channels: channels)
        pieces?.deallocate()
        pieces = .allocate(capacity: channels)
        expected = .nan
    }

    func process(_ buffers: UnsafeMutableAudioBufferListPointer, frames: Int, range: CMTimeRange) {
        control.countFrames(frames)
        guard usable, frames > 0 else { return }
        eq.update()
        let at = range.start.seconds, span = range.duration.seconds
        if at.isFinite { control.reach(at + (span.isFinite ? span : 0)) }
        ramp.begin(at: at, duration: span)
        // A room or a band of the place before would be heard at this one.
        if at.isFinite, abs(at - expected) > 0.01, shaper?.isRinging == true { shaper?.reset() }
        expected = at + span
        if at.isFinite, span.isFinite, span > 0, let mix = control.mixing(at: at) {
            let hearing = control.hearing
            // Set anew about every 5 ms.
            let part = max(1, Int(rate * 0.005))
            var from = 0
            while from < frames {
                let count = min(part, frames - from)
                let place = at + span * (Double(from) + Double(count) / 2) / Double(frames)
                let fx = mix(place)
                shapeBands(buffers, from: from, frames: count, fx: fx)
                shape(buffers, from: from, frames: count, fx: fx)
                let gain = ramp.next(fx.gain)
                fade(buffers, from: from, frames: count, start: gain.from, end: gain.to)
                listen(buffers, from: from, frames: count, at: place, hearing)
                from += count
            }
        } else {
            // Its bands and its room still on their way back.
            if shaper?.isRinging == true { shapeBands(buffers, from: 0, frames: frames, fx: .neutral) }
            shape(buffers, from: 0, frames: frames, fx: control.current)
            // Cut short: up to full over 30 ms instead of a jump.
            if let back = ramp.release(frames: frames, over: Int(rate * 0.03)) {
                fade(buffers, from: 0, frames: back.frames, start: back.from, end: back.to)
            }
            // Turned up by a transition's listener: back to its own level (Flow Experimental listens on for two seconds).
            if lift != 1 {
                let part = max(1, Int(rate * 0.005))
                let hearing = at.isFinite && span.isFinite ? control.hearing : nil
                var from = 0
                while from < frames {
                    let count = min(part, frames - from)
                    let place = hearing == nil ? 0 : at + span * (Double(from) + Double(count) / 2) / Double(frames)
                    listen(buffers, from: from, frames: count, at: place, hearing?.after(place))
                    from += count
                }
            }
        }
        booster.run(buffers, frames: frames, interleaved: interleaved, channels: channels, gain: control.gain.value)
    }

    /// Flow Experimental's part (`FlowShaper`), before the filters: one call per piece of sound. Flow Classic's settings are
    /// flat there, and the sound isn't touched.
    private func shapeBands(_ buffers: UnsafeMutableAudioBufferListPointer, from: Int, frames: Int, fx: FlowFX) {
        guard let shaper, let pieces, !fx.isFlat || shaper.isRinging else { return }
        if interleaved {
            guard let data = buffers.first?.mData?.assumingMemoryBound(to: Float.self) else { return }
            for c in 0..<channels { pieces[c] = data + from * channels + c }
        } else {
            guard buffers.count >= channels else { return }
            for c in 0..<channels {
                guard let data = buffers[c].mData?.assumingMemoryBound(to: Float.self) else { return }
                pieces[c] = data + from
            }
        }
        shaper.process(pieces, stride: interleaved ? channels : 1, frames: frames, fx: fx)
    }

    /// How much a transition's listener has the song turned up.
    private var lift: Float = 1
    private var mono: [Float] = []
    /// Back to its own level as the listener lets it go: 3 dB a second, per 5 ms.
    private static let liftRelease = Float(pow(10, -0.015 / 20))

    /// Tells the transition's listener (`FlowListener`) this piece of the song (at `seconds` of it), after its effects; the
    /// next song is turned up by what it says. Without a listener a song still turned up goes back to its own level.
    private func listen(_ buffers: UnsafeMutableAudioBufferListPointer, from: Int, frames: Int, at seconds: TimeInterval, _ hearing: FlowHearing?) {
        guard frames > 0, hearing != nil || lift != 1 else { return }
        let target: Float
        if let hearing {
            if mono.count < frames { mono = [Float](repeating: 0, count: frames) }
            // One channel for it: their mean.
            let scale = 1 / Float(channels)
            if interleaved, let data = buffers.first?.mData?.assumingMemoryBound(to: Float.self) {
                for f in 0..<frames {
                    var sum: Float = 0
                    for c in 0..<channels { sum += data[(from + f) * channels + c] }
                    mono[f] = sum * scale
                }
            } else {
                for f in 0..<frames { mono[f] = 0 }
                for (c, buffer) in buffers.enumerated() where c < channels {
                    guard let data = buffer.mData?.assumingMemoryBound(to: Float.self) else { continue }
                    for f in 0..<frames { mono[f] += data[from + f] * scale }
                }
            }
            let rate = self.rate
            mono.withUnsafeBufferPointer { all in
                let piece = UnsafeBufferPointer(rebasing: all[0..<frames])
                if hearing.incoming { hearing.listener.heardB(seconds, mono: piece, sampleRate: rate) }
                else { hearing.listener.heardA(seconds, mono: piece, sampleRate: rate) }
            }
            guard hearing.incoming else { return }
            target = hearing.listener.liftB(seconds)
        } else {
            target = max(1, lift * Self.liftRelease)
        }
        guard lift != 1 || target != 1 else { return }
        fade(buffers, from: from, frames: frames, start: lift, end: target)
        lift = target
    }

    /// The volume from `start` to `end`, in a straight line.
    private func fade(_ buffers: UnsafeMutableAudioBufferListPointer, from: Int, frames: Int, start: Float, end: Float) {
        guard start != 1 || end != 1, frames > 0 else { return }
        let step = (end - start) / Float(frames)
        if interleaved, let data = buffers.first?.mData?.assumingMemoryBound(to: Float.self) {
            for i in 0..<frames {
                let level = start + step * Float(i + 1)
                for c in 0..<channels { data[(from + i) * channels + c] *= level }
            }
        } else {
            for buffer in buffers {
                guard let data = buffer.mData?.assumingMemoryBound(to: Float.self) else { continue }
                for i in 0..<frames { data[from + i] *= start + step * Float(i + 1) }
            }
        }
    }

    /// Filters and echo come in and go out over 15 ms (the filtered sound against the song as it is), and the echo's send
    /// and the dry part move over 8 ms: a filter switched on or off in one step clicks, even at 20 Hz.
    private struct Soft {
        var on: Float = 0, send: Float = 0, dry: Float = 1, hp: Float = 0, lp: Float = 0
    }
    private var soft = Soft()
    private var held = FlowFX.neutral
    private var echoed = false
    private static let switchTime = 0.015, slewTime = 0.008

    /// One sample's step from `value` to `target`.
    private static func toward(_ value: Float, _ target: Float, _ step: Float) -> Float {
        value < target ? min(target, value + step) : value > target ? max(target, value - step) : value
    }

    /// The transition's filters and echo, and the equalizer.
    private func shape(_ buffers: UnsafeMutableAudioBufferListPointer, from: Int, frames: Int, fx: FlowFX) {
        let neutral = fx.highPass < 20 && (fx.lowPass < 20 || fx.lowPass > 19000) && !(fx.echoSend > 0 || fx.echoFeedback > 0.01) && fx.dry >= 0.999
        if neutral, soft.on <= 0 {
            // Untouched; the filters' memory is cleared so the next sweep starts clean.
            if tuned != (0, 0) { hp = Array(repeating: [Biquad(), Biquad()], count: channels); lp = hp; tuned = (0, 0) }
            if echoed {
                for c in 0..<delay.count { for i in 0..<delay[c].count { delay[c][i] = 0 } }
                echoed = false
            }
            soft = Soft()
            if eq.isOn { equalizeOnly(buffers, from: from, frames: frames) }
            return
        }
        // Going out: the last settings ring on under the song until it is back as it is.
        let shaping = neutral ? held : fx
        if !neutral { held = fx }
        // Each filter comes in and goes out by itself too (one may go on while the other is on already); going out at
        // the corner it had.
        let hpTo = shaping.highPass >= 20, lpTo = shaping.lowPass >= 20 && shaping.lowPass <= 19000
        if hpTo, abs(shaping.highPass - tuned.hp) > 0.5 {
            for c in 0..<channels { for s in 0..<2 { hp[c][s].retune(.highPass, frequency: Double(shaping.highPass), sampleRate: rate) } }
            tuned.hp = shaping.highPass
        }
        if lpTo, abs(shaping.lowPass - tuned.lp) > 0.5 {
            for c in 0..<channels { for s in 0..<2 { lp[c][s].retune(.lowPass, frequency: Double(shaping.lowPass), sampleRate: rate) } }
            tuned.lp = shaping.lowPass
        }
        let useHP = hpTo || soft.hp > 0, useLP = lpTo || soft.lp > 0
        // Once on, the echo line is heard until the song is back as it is: what is in it rings out.
        if shaping.echoSend > 0 || shaping.echoFeedback > 0.01 || soft.send > 0 { echoed = true }
        let echoOn = echoed
        let lineLength = delay.first?.count ?? 1
        let delayFrames = max(1, min(lineLength - 1, Int(Double(shaping.echoDelay) * rate)))
        let feedback = min(0.85, shaping.echoFeedback)
        let onTo: Float = neutral ? 0 : 1, sendTo: Float = neutral ? 0 : fx.echoSend, dryTo: Float = neutral ? 1 : fx.dry
        let onStep = Float(1 / (Self.switchTime * rate)), slew = Float(1 / (Self.slewTime * rate))

        func step(_ s: inout Soft) {
            s.on = Self.toward(s.on, onTo, onStep)
            s.send = Self.toward(s.send, sendTo, slew)
            s.dry = Self.toward(s.dry, dryTo, slew)
            s.hp = Self.toward(s.hp, hpTo ? 1 : 0, onStep)
            s.lp = Self.toward(s.lp, lpTo ? 1 : 0, onStep)
        }
        func run(_ x: Float, _ c: Int, _ w: Int, _ s: Soft) -> Float {
            var y = eq.run(Double(x), channel: c)
            let plain = Float(y)
            if useHP {
                let high = hp[c][1].run(hp[c][0].run(y))
                y = s.hp >= 1 ? high : y + (high - y) * Double(s.hp)
            }
            if useLP {
                let low = lp[c][1].run(lp[c][0].run(y))
                y = s.lp >= 1 ? low : y + (low - y) * Double(s.lp)
            }
            let wet = Float(y)
            var out = wet * s.dry
            if echoOn {
                let r = (w - delayFrames + lineLength) % lineLength
                let echo = delay[c][r]
                delay[c][w] = wet * s.send + echo * feedback
                out += echo
            }
            return s.on >= 1 ? out : out * s.on + plain * (1 - s.on)
        }

        if interleaved, let data = buffers.first?.mData?.assumingMemoryBound(to: Float.self) {
            var w = writeIndex
            for f in from..<from + frames {
                step(&soft)
                for c in 0..<channels { data[f * channels + c] = run(data[f * channels + c], c, w, soft) }
                w = (w + 1) % lineLength
            }
            writeIndex = w
        } else {
            // Each channel on its own buffer, all from the same start.
            var end = writeIndex, last = soft
            for (c, buffer) in buffers.enumerated() where c < channels {
                guard let data = buffer.mData?.assumingMemoryBound(to: Float.self) else { continue }
                var w = writeIndex, s = soft
                for f in from..<from + frames {
                    step(&s)
                    data[f] = run(data[f], c, w, s)
                    w = (w + 1) % lineLength
                }
                end = w
                last = s
            }
            writeIndex = end
            soft = last
        }
        for c in 0..<channels { for s in 0..<2 { hp[c][s].flush(); lp[c][s].flush() } }
        // A filter gone out starts clean when it comes again.
        if !hpTo, soft.hp <= 0, tuned.hp != 0 {
            for c in 0..<channels { hp[c] = [Biquad(), Biquad()] }
            tuned.hp = 0
        }
        if !lpTo, soft.lp <= 0, tuned.lp != 0 {
            for c in 0..<channels { lp[c] = [Biquad(), Biquad()] }
            tuned.lp = 0
        }
        eq.flush()
    }

    /// No transition running, only the equalizer.
    private func equalizeOnly(_ buffers: UnsafeMutableAudioBufferListPointer, from: Int, frames: Int) {
        if interleaved, let data = buffers.first?.mData?.assumingMemoryBound(to: Float.self) {
            for f in from..<from + frames {
                for c in 0..<channels { data[f * channels + c] = VocalTapState.limit(Float(eq.run(Double(data[f * channels + c]), channel: c))) }
            }
        } else {
            for (c, buffer) in buffers.enumerated() where c < channels {
                guard let data = buffer.mData?.assumingMemoryBound(to: Float.self) else { continue }
                for f in from..<from + frames { data[f] = VocalTapState.limit(Float(eq.run(Double(data[f]), channel: c))) }
            }
        }
        eq.flush()
    }
}
