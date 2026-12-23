import AVFoundation
import Foundation

/// Plays one transition on its own, for the editor: the ending song from a few seconds before the transition, the
/// next one starting on the planned beat at the planned tempo, with the same volume curves and effects as in
/// playback (its listener too), until a few seconds after it. Two players of its own; the normal player is left alone
/// (pause it first).
@MainActor
@Observable
public final class FlowPreview {
    /// Seconds from the transition's start (negative before it), while it plays.
    public private(set) var position: TimeInterval?
    /// (Not from `position`: that changes 60 times a second, and whoever asks this would be drawn as often.)
    public var isPlaying: Bool { isRunning || isStarting }
    /// Both players were told to go.
    private var isRunning = false
    public private(set) var isStarting = false
    /// The last one never began: a song didn't load.
    public private(set) var hasFailed = false

    /// Told when one that was heard ended by itself, or was silenced from outside (a call, the headphones unplugged).
    @ObservationIgnored public var onEnd: (@MainActor () -> Void)?
    /// The first song was seen moving.
    @ObservationIgnored private var wasHeard = false

    @ObservationIgnored private var a: AVPlayer?
    @ObservationIgnored private var b: AVPlayer?
    @ObservationIgnored private var fxA: FlowFXControl?
    @ObservationIgnored private var fxB: FlowFXControl?
    @ObservationIgnored private var timer: Timer?
    @ObservationIgnored private var task: Task<Void, Never>?
    @ObservationIgnored private var plan: FlowPlan?
    @ObservationIgnored private var after: TimeInterval = 8

    public init() {}

    /// Starts `plan` from A (`streamA`) into B (`streamB`), `before` seconds ahead of it and on for `after` seconds (of A).
    /// `tempoA`, `tempoB`: each song's own tempo, the ones `plan` was made with (`FlowPlanner.plan`'s `rateA` and `rateB`).
    public func play(_ plan: FlowPlan, a streamA: PlayableStream, b streamB: PlayableStream, before: TimeInterval = 8,
                     after: TimeInterval = 8, volume: Float = 1, tempoA: SongTempo = .normal, tempoB: SongTempo = .normal) {
        stop()
        isStarting = true
        hasFailed = false
        self.plan = plan
        self.after = after
        let rateA = tempoA.rate
        self.rateA = rateA
        task = Task { [weak self] in
            guard let self else { return }
            let (itemA, controlA) = await Self.item(streamA)
            let (itemB, controlB) = await Self.item(streamB)
            guard !Task.isCancelled else { return }
            itemA.audioTimePitchAlgorithm = Self.algorithm(tempoA)
            itemB.audioTimePitchAlgorithm = Self.algorithm(tempoB)
            let pa = AVPlayer(playerItem: itemA), pb = AVPlayer(playerItem: itemB)
            for p in [pa, pb] { p.automaticallyWaitsToMinimizeStalling = false }
            self.a = pa; self.b = pb; self.fxA = controlA; self.fxB = controlB
            controlA?.mix = { plan.atA($0) }
            controlB?.mix = { plan.atB($0, rateA: rateA) }
            // As in the player: the next song is turned up a little where the two would leave a hole.
            let listener = FlowListener(plan: plan, rateA: rateA)
            controlA?.hearing = FlowHearing(listener: listener, incoming: false)
            controlB?.hearing = FlowHearing(listener: listener, incoming: true)
            pa.volume = volume
            pb.volume = 0
            let ready = await Self.ready(itemA)
            let bothReady = await Self.ready(itemB) && ready
            // Stopped meanwhile, or started over: the newer preview isn't this one's to stop.
            guard !Task.isCancelled else { return }
            guard bothReady else {
                self.hasFailed = true
                return self.stop()
            }
            let startA = max(0, plan.outStart - before)
            await pa.seek(to: CMTime(seconds: startA, preferredTimescale: 600), toleranceBefore: .zero, toleranceAfter: .zero)
            await pb.seek(to: CMTime(seconds: plan.inStart, preferredTimescale: 600), toleranceBefore: .zero, toleranceAfter: .zero)
            _ = await pa.preroll(atRate: Float(rateA))
            _ = await pb.preroll(atRate: Float(plan.rate))
            guard !Task.isCancelled else { return }
            let host = CMClockGetTime(CMClockGetHostTimeClock())
            let start = CMTimeAdd(host, CMTime(seconds: 0.15, preferredTimescale: 1_000_000_000))
            let bStart = CMTimeAdd(start, CMTime(seconds: (plan.outStart - startA) / rateA, preferredTimescale: 1_000_000_000))
            pa.setRate(Float(rateA), time: CMTime(seconds: startA, preferredTimescale: 600), atHostTime: start)
            pb.setRate(Float(plan.rate), time: CMTime(seconds: plan.inStart, preferredTimescale: 600), atHostTime: bStart)
            self.wasHeard = false
            self.isRunning = true
            self.isStarting = false
            self.volume = volume
            self.step()
            self.timer = Timer.whileTouched(every: 1.0 / 60) { [weak self] in self?.step() }
        }
    }

    @ObservationIgnored private var volume: Float = 1
    @ObservationIgnored private var rateA = 1.0

    /// As the player has it (`applyTempo`).
    private static func algorithm(_ tempo: SongTempo) -> AVAudioTimePitchAlgorithm {
        tempo.keepPitch || tempo.isNormal ? .spectral : .varispeed
    }

    public func stop() {
        task?.cancel()
        task = nil
        timer?.invalidate()
        timer = nil
        a?.pause(); b?.pause()
        a?.replaceCurrentItem(with: nil); b?.replaceCurrentItem(with: nil)
        a = nil; b = nil; fxA = nil; fxB = nil
        position = nil
        if isRunning { isRunning = false }
        if isStarting { isStarting = false }
    }

    private func step() {
        guard let plan, let a, let b else { return stop() }
        if a.rate > 0 { wasHeard = true }
        // Neither moves any more: paused by iOS, or both songs are over.
        if wasHeard, a.rate == 0, b.rate == 0 { return end() }
        let ta = a.currentTime().seconds
        // A has ended (or stopped): its time no longer moves, B's does.
        let t: TimeInterval
        if a.rate > 0, ta.isFinite {
            t = ta - plan.outStart
        } else {
            let tb = b.currentTime().seconds
            t = max(plan.length, (tb - plan.inStart) * rateA / plan.rate)
        }
        position = t
        if t < 0 {
            a.volume = volume
            b.volume = fxB?.shapes(plan.inStart) == true ? volume : 0
            fxA?.set(plan.before(t))
            fxB?.set(.neutral)
        } else if t <= plan.length {
            let fx = plan.fx(at: t)
            // (In the sound already, as in the player: `FlowFXControl.mix`.)
            a.volume = fxA?.shapes(ta) == true ? volume : volume * fx.a.gain * fx.a.body
            b.volume = fxB?.shapes(b.currentTime().seconds) == true ? volume : volume * fx.b.gain * fx.b.body
            fxA?.set(fx.a)
            fxB?.set(fx.b)
        } else {
            if a.rate > 0 { a.pause() }
            b.volume = volume
            fxB?.set(.neutral)
            // What it was turned up by goes back slowly, as in the player.
            fxB?.hearing = nil
            // B keeps the transition's tempo for the few seconds left: a new rate on a playing player can drop its sound
            // for a moment (the app itself goes over to a second player, `AVPlaybackEngine.returnToOwnTempo`).
        }
        if t > plan.length + after { end() }
    }

    private func end() {
        stop()
        onEnd?()
    }

    private static func item(_ stream: PlayableStream) async -> (AVPlayerItem, FlowFXControl?) {
        var options: [String: Any] = [:]
        if !stream.httpHeaders.isEmpty { options["AVURLAssetHTTPHeaderFieldsKey"] = stream.httpHeaders }
        let asset = AVURLAsset(url: stream.url, options: options)
        let item = AVPlayerItem(asset: asset)
        guard VocalReduction.canTap(stream),
              let track = try? await asset.loadTracks(withMediaType: .audio).first else { return (item, nil) }
        let control = FlowFXControl()
        guard let mix = FlowFXControl.audioMix(for: track, control: control) else { return (item, nil) }
        item.audioMix = mix
        return (item, control)
    }

    private static func ready(_ item: AVPlayerItem) async -> Bool {
        for _ in 0..<150 {
            switch item.status {
            case .readyToPlay: return true
            case .failed: return false
            default: try? await Task.sleep(for: .milliseconds(100))
            }
        }
        return false
    }
}
