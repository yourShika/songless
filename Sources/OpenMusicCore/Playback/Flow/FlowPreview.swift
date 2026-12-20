import AVFoundation
import Foundation

/// Plays one transition on its own, for the editor: the ending song from a few seconds before the transition, the
/// next one starting on the planned beat at the planned tempo, with the same volume curves and effects as in
/// playback, until a few seconds after it. Two players of its own; the normal player is left alone (pause it first).
@MainActor
@Observable
public final class FlowPreview {
    /// Seconds from the transition's start (negative before it), while it plays.
    public private(set) var position: TimeInterval?
    public var isPlaying: Bool { position != nil || isStarting }
    public private(set) var isStarting = false

    @ObservationIgnored private var a: AVPlayer?
    @ObservationIgnored private var b: AVPlayer?
    @ObservationIgnored private var fxA: FlowFXControl?
    @ObservationIgnored private var fxB: FlowFXControl?
    @ObservationIgnored private var timer: Timer?
    @ObservationIgnored private var task: Task<Void, Never>?
    @ObservationIgnored private var plan: FlowPlan?
    @ObservationIgnored private var after: TimeInterval = 8

    public init() {}

    /// Starts `plan` from A (`streamA`) into B (`streamB`), `before` seconds ahead of it and on for `after` seconds.
    public func play(_ plan: FlowPlan, a streamA: PlayableStream, b streamB: PlayableStream, before: TimeInterval = 8,
                     after: TimeInterval = 8, volume: Float = 1) {
        stop()
        isStarting = true
        self.plan = plan
        self.after = after
        task = Task { [weak self] in
            guard let self else { return }
            let (itemA, controlA) = await Self.item(streamA)
            let (itemB, controlB) = await Self.item(streamB)
            guard !Task.isCancelled else { return }
            itemB.audioTimePitchAlgorithm = .spectral
            let pa = AVPlayer(playerItem: itemA), pb = AVPlayer(playerItem: itemB)
            for p in [pa, pb] { p.automaticallyWaitsToMinimizeStalling = false }
            self.a = pa; self.b = pb; self.fxA = controlA; self.fxB = controlB
            controlA?.mix = { plan.atA($0) }
            controlB?.mix = { plan.atB($0) }
            pa.volume = volume
            pb.volume = 0
            let ready = await Self.ready(itemA)
            let bothReady = await Self.ready(itemB) && ready
            // Stopped meanwhile, or started over: the newer preview isn't this one's to stop.
            guard !Task.isCancelled else { return }
            guard bothReady else { return self.stop() }
            let startA = max(0, plan.outStart - before)
            await pa.seek(to: CMTime(seconds: startA, preferredTimescale: 600), toleranceBefore: .zero, toleranceAfter: .zero)
            await pb.seek(to: CMTime(seconds: plan.inStart, preferredTimescale: 600), toleranceBefore: .zero, toleranceAfter: .zero)
            _ = await pa.preroll(atRate: 1)
            _ = await pb.preroll(atRate: Float(plan.rate))
            guard !Task.isCancelled else { return }
            let host = CMClockGetTime(CMClockGetHostTimeClock())
            let start = CMTimeAdd(host, CMTime(seconds: 0.15, preferredTimescale: 1_000_000_000))
            let bStart = CMTimeAdd(start, CMTime(seconds: plan.outStart - startA, preferredTimescale: 1_000_000_000))
            pa.setRate(1, time: CMTime(seconds: startA, preferredTimescale: 600), atHostTime: start)
            pb.setRate(Float(plan.rate), time: CMTime(seconds: plan.inStart, preferredTimescale: 600), atHostTime: bStart)
            self.isStarting = false
            self.volume = volume
            self.step()
            self.timer = Timer.whileTouched(every: 1.0 / 60) { [weak self] in self?.step() }
        }
    }

    @ObservationIgnored private var volume: Float = 1

    public func stop() {
        task?.cancel()
        task = nil
        timer?.invalidate()
        timer = nil
        a?.pause(); b?.pause()
        a?.replaceCurrentItem(with: nil); b?.replaceCurrentItem(with: nil)
        a = nil; b = nil; fxA = nil; fxB = nil
        position = nil
        isStarting = false
    }

    private func step() {
        guard let plan, let a, let b else { return stop() }
        let ta = a.currentTime().seconds
        // A has ended (or stopped): its time no longer moves, B's does.
        let t: TimeInterval
        if a.rate > 0, ta.isFinite {
            t = ta - plan.outStart
        } else {
            let tb = b.currentTime().seconds
            t = plan.length + max(0, tb - plan.inStart - plan.length * plan.rate)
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
            a.volume = fxA?.shapes(ta) == true ? volume : volume * fx.a.gain
            b.volume = fxB?.shapes(b.currentTime().seconds) == true ? volume : volume * fx.b.gain
            fxA?.set(fx.a)
            fxB?.set(fx.b)
        } else {
            if a.rate > 0 { a.pause() }
            b.volume = volume
            fxB?.set(.neutral)
            // B keeps the transition's tempo for the few seconds left: a new rate on a playing player can drop its sound
            // for a moment (the app itself goes over to a second player, `AVPlaybackEngine.returnToOwnTempo`).
        }
        if t > plan.length + after { stop() }
    }

    private static func item(_ stream: PlayableStream) async -> (AVPlayerItem, FlowFXControl?) {
        var options: [String: Any] = [:]
        if !stream.httpHeaders.isEmpty { options["AVURLAssetHTTPHeaderFieldsKey"] = stream.httpHeaders }
        let asset = AVURLAsset(url: stream.url, options: options)
        let item = AVPlayerItem(asset: asset)
        guard stream.url.isFileURL || !stream.url.pathExtension.lowercased().hasPrefix("m3u"),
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
