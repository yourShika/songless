import AVFoundation
import Foundation
#if canImport(UIKit)
import UIKit
#endif

/// One AVPlayer plus what the engine knows about the item in it.
@MainActor
private final class Slot {
    let player = AVPlayer()
    var track: Track?
    var stream: PlayableStream?
    /// Linear loudness-normalization gain for this item.
    var gain: Float = 1
    /// Crossfade multiplier, 0...1.
    var fade: Float = 1
    /// What the item's tap turns the song up by (Sound Check). Nil without a tap: AVPlayer only turns down.
    var tapGain: TapGain?
    /// The item's tap is only there for that, so a tap that does more may replace it.
    var tapOnlyForGain = false
    /// Re-resolves spent on the current track.
    var recoveries = 0
    /// Last position known to have played, used to resume after a re-resolve.
    var lastGoodTime: TimeInterval = 0
    /// Where it was known to be and when: a song at its end sooner than it can have played there only jumped (`EndJump`).
    var heard: EndJump.Place?
    /// How often it was opened again for that.
    var jumps = 0
    /// A seek still under way (its number, since when and where to): the player may go on telling the old place until it
    /// lands.
    var seeking: (number: Int, since: Date, place: TimeInterval)?
    var isSeeking: Bool { seeking.map { Date().timeIntervalSince($0.since) < 10 } ?? false }
    /// Where it waits for a transition (`cue`), maybe still on its way there: until then its player tells the old place.
    var cuedAt: TimeInterval?
    /// Paused during a transition: what the player has ready still has the old volume and filters in it.
    var staleSound = false
    var itemObservers: [NSObjectProtocol] = []
    var statusObservation: NSKeyValueObservation?
    var timeControlObservation: NSKeyValueObservation?
    /// Silence at the item's start and end, once measured (Skip Silence).
    var silence: SilenceInfo?
    var silenceTask: Task<Void, Never>?
    /// The item carries the Reduce Vocals tap (or one is being attached).
    var vocalTap = false
    var vocalTask: Task<Void, Never>?
    /// Flow: the song's beats (once measured) and its effects (when the stream can carry them).
    var flowInfo: FlowInfo?
    var fx: FlowFXControl?
    /// Its effects tap is being attached (`prepareFlow`): a plan counts on it, instead of picking a transition without
    /// effects for the seconds that takes and going back once it is there.
    var fxPending = false
    var flowTask: Task<Void, Never>?
    /// `prepareFlow` ran for this item while Flow was wanted (otherwise it runs once Flow is: `ensureFlowPrepared`).
    var flowPrepared = false
    /// The song's own tempo, start and end (`SongAdjustingEngine`).
    var adjustment = SongAdjustment.none
    /// This time it plays on past its own end: the listener went there, or set the end behind the place it was at.
    var pastOwnEnd = false
    /// The item ends where the listener set it (`applyOwnEnd`).
    var endsAtOwn = false
    /// The tempo its player runs at when nothing bends it.
    var tempo: Double { adjustment.tempo.rate }
    /// It goes on at the tempo a transition left it at (`keepTempo`), until it is given its own.
    var keepsBend = false
    /// How fast it goes on.
    var pace: Double { keepsBend && player.rate > 0 ? Double(player.rate) : tempo }

    var item: AVPlayerItem? { player.currentItem }
    /// It isn't at `start`, or won't be when its seek lands.
    func isAway(from start: TimeInterval) -> Bool {
        let at = player.currentTime().seconds
        return at.isFinite && abs(at - start) > 0.25 || cuedAt.map { abs($0 - start) > 0.25 } ?? false
    }
    var isUsable: Bool { track != nil && item != nil && item?.status != .failed }

    init() {
        player.automaticallyWaitsToMinimizeStalling = true
        player.actionAtItemEnd = .pause
    }

    func detachItemObservers() {
        for observer in itemObservers { NotificationCenter.default.removeObserver(observer) }
        itemObservers = []
        statusObservation?.invalidate()
        statusObservation = nil
    }

    func clear() {
        detachItemObservers()
        player.pause()
        player.replaceCurrentItem(with: nil)
        track = nil
        stream = nil
        gain = 1
        fade = 1
        recoveries = 0
        lastGoodTime = 0
        heard = nil
        jumps = 0
        seeking = nil
        cuedAt = nil
        staleSound = false
        silenceTask?.cancel()
        silenceTask = nil
        silence = nil
        vocalTask?.cancel()
        vocalTask = nil
        vocalTap = false
        tapGain = nil
        tapOnlyForGain = false
        flowTask?.cancel()
        flowTask = nil
        flowInfo = nil
        fx = nil
        fxPending = false
        flowPrepared = false
        adjustment = .none
        keepsBend = false
        pastOwnEnd = false
        endsAtOwn = false
        if player.defaultRate != 1 { player.defaultRate = 1 }
        player.automaticallyWaitsToMinimizeStalling = true
    }
}

/// Plays direct stream URLs with AVPlayer. Used by providers that implement `StreamResolver`.
///
/// - Two players: the active one, and a standby that holds the next track (resolved by `prepareNext`
///   and buffered in the last `preloadLead` seconds), so the handoff at the end of a track is near-gapless.
///   With `crossfadeDuration > 0` the standby starts early and the two overlap.
/// - When a stream fails (item failure, HTTP 403/410 in the error log, a stall that doesn't clear, or an
///   `expiresAt` in the past on resume), the track is re-resolved and resumed at the last good position.
/// - The periodic time observer is attached only while the active player is playing or buffering,
///   so a paused or idle engine schedules no work at all.
@MainActor
public final class AVPlaybackEngine: PlaybackEngine, RestartingEngine, ConfigurableAudioEngine, DurationReportingEngine, SongAdjustingEngine, TimedPlaybackEngine, PrepareReportingEngine {
    /// Curve, gapless albums and play/pause fades. One for the app; `PlaybackSystem` keeps it in step with settings.
    public static var style = CrossfadeStyle()
    /// Flow: the transition after a song (nil: the crossfade setting as before). Set by `PlaybackSystem`.
    public static var transition: (String, String?) -> TransitionChoice? = { _, _ in nil }
    /// What Flow Experimental is to do with a transition picked like this; nil: Flow Classic plans it. Asked for each plan: a
    /// change in Settings counts from the next plan, a transition that runs keeps its own.
    public static var taste: (TransitionChoice) -> FlowTaste? = { _ in nil }
    /// Whether any song may get a Flow transition: songs are then measured, and played from streams the effects reach.
    public static var flowWanted: Bool { flowWantedCheck() }
    /// Asked each time: Flow can be on for the playlist that plays, or for one pair of songs.
    public static var flowWantedCheck: () -> Bool = { false }

    /// Reduce Vocals is up, or the equalizer is on and Flow's effects tap (which equalizes too) isn't wanted.
    static var soundTapWanted: Bool {
        VocalReduction.shared.amount > 0 || (Equalizer.shared.isOn && !flowWanted)
    }
    /// Whether the song has a transition of its own (one picked for it plays even within an album).
    public static var hasOwnTransition: (String, String?) -> Bool = { _, _ in false }
    /// Whether the transition was made for exactly these two songs: it is shown as the listener's own (`FlowMark.isOwn`).
    public static var isPairTransition: (String, String) -> Bool = { _, _ in false }
    /// A pair moved by beats came to these places (`TransitionChoice.withPlaces`): from, into, what it was, with them. Nil: they
    /// aren't written down here.
    public static var settlesTransition: ((String, String, TransitionChoice, TransitionChoice) -> Void)?
    /// When the song is sung, when its lyrics are here already: two voices are kept apart.
    public static var sung: (Track) -> [SungLine]? = { _ in nil }
    /// Flow is on for the playlist (or album) that plays: its songs blend even where Gapless Albums would keep two
    /// songs of one album together.
    public static var flowOnForContext: () -> Bool = { false }
    /// An album plays, not shuffled: its songs may belong together. `GaplessAlbum` leaves out the step from its end to its
    /// front, which waits there when it was started further down.
    public static var albumInOrder: () -> Bool = { false }
    /// The transition planned for the current and the next song (made again on every tick until it starts, so it
    /// follows what is measured, a seek and the songs), the pair it is for, and whether the next song's beat is known
    /// (or known not to be measurable), so it may start.
    private var flowPlan: FlowPlan?
    /// It goes by a place someone chose in one of the songs.
    private var flowPlaced = false
    /// The start (`outStart`) this song's filter is closing towards already (`leadIn`).
    private var flowLeads: TimeInterval?
    private var flowPlanFor: String?
    private var flowPlanFinal = false
    /// It was planned with what is kept for the two songs.
    private var flowPlanOwn = false
    /// A planned start that was missed (a seek past it, getting the next song ready took too long, the playing song
    /// stalled): the transition starts no sooner than this, on a later bar or as a short fade.
    private var flowEarliest: TimeInterval?
    /// When the short fade begins that is left when nothing else can be planned.
    private var flowFallback = FlowFallback()
    /// Where the standby was put for the plan (its `inStart`), so the start itself doesn't have to seek.
    private var flowCuedAt: TimeInterval?
    /// The next song measured ahead (as soon as its stream is resolved), and the one resolved again for Flow.
    private var flowMeasuringNext: String?
    private var flowReresolved: String?
    /// Starts of this pair called off for timing (ready too late, the playing song off its clock): after two, the
    /// transition is a plain fade (it needs no beat).
    private var flowRetries = 0
    /// A song followed by itself (Repeat One, or twice in the queue): the transition it goes into itself with, the same
    /// each time round.
    private var repeatPlan = RepeatPlan()
    /// The places someone chose for this pair, as far as they count now.
    private var places: PlaceWatch = {
        var watch = PlaceWatch()
        watch.passed = { diag("flow", "the chosen place was passed, Flow's own ending instead") }
        return watch
    }()
    /// The beats around the places of this pair are being measured; another pair cancels that.
    private var placeTasks: [Task<Void, Never>] = []
    private var flowStarting: Task<Void, Never>?
    /// Bumped by every start and every call-off: a start task only cleans up after itself while it is still current.
    private var flowStartGeneration = 0
    private var flowRunning: FlowPlan?
    /// After a transition that bent the new song's tempo: the song opened once more, at its own tempo, on the player the
    /// last song left (no standby meanwhile), and the task that moves the sound over to it (`returnToOwnTempo`).
    private var tempoSlot: Slot?
    private var tempoReturn: Task<Void, Never>?
    /// The next try waits: until then the free player is kept for it (no next song is opened on it).
    private var tempoAgain: Task<Void, Never>?
    /// How often this song's way back failed.
    private var tempoFailed = 0
    /// The last song's time during a transition and since when it hasn't moved (`flowStep`).
    private var flowLastA: TimeInterval = -1
    private var flowAStill = Date()
    /// The next song whose standby failed: resolved again without the cached URL (`local`: its downloaded file may be
    /// used, it wasn't the one that failed).
    private var refreshNext: (id: String, local: Bool)?
    /// How often the next song's standby failed while waiting. The first failure resolves it again without the cached
    /// URL, the second (a fresh file URL failed too) as HLS; after that (`givenUp`) it isn't prepared again and loads
    /// when its turn comes, instead of resolving it over and over until the end (every time a request to the service).
    private var standbyFailures: (id: String, count: Int, givenUp: Bool)?
    /// Songs whose file URL failed even fresh (a format the service keeps refusing, a seek's range request refused):
    /// they play from HLS for this session. Flow then plans them without their beat, which beats a skip.
    private var hlsOnly: Set<String> = []
    /// The id transitions are kept under: the song as listed (a stand-in plays under its original's id).
    static func flowID(_ track: Track) -> String { track.extra["substituteFor"] ?? track.id }
    /// Watches the new song's sound for a while after a transition (`watchSoundAfterFlow`).
    private var soundWatch: Task<Void, Never>?
    /// The short fade on play and pause while `style.fadeOnPause` is on.
    private var pauseRamp: Task<Void, Never>?
    /// `pause()` fades the song out: it still plays for that moment, and that is as it should be.
    private var pausing = false
    public var onEvent: (@MainActor (PlaybackEvent) -> Void)?
    public var onDurationResolved: (@MainActor (_ trackID: String, _ seconds: TimeInterval) -> Void)?
    public var onPrepareFailed: (@MainActor (_ trackID: String, _ error: any Error) -> Void)?

    /// A command a caller gave the engine, as opposed to AVPlayer pausing on its own (an interruption, a stall).
    enum TransportCommand: Equatable { case play, pause, stop, cue }
    /// Called before the engine acts on `play()`, `pause()`, `stop()` and `load` (play or cue: put there paused).
    /// `AudioSessionController` uses it to activate the session before audio starts and to tell an explicit pause from an
    /// interruption.
    var onTransportCommand: (@MainActor (TransportCommand) -> Void)?

    /// 0...1
    public var volume: Float {
        get { userVolume }
        set { userVolume = max(0, min(1, newValue)); applyVolumes() }
    }

    public var normalizationEnabled = true { didSet { applyVolumes() } }

    /// Overlap between tracks, 0...12 s. 0 disables crossfade (tracks still hand off without a reload gap).
    public var crossfadeDuration: TimeInterval {
        get { crossfadeSeconds }
        set {
            crossfadeSeconds = max(0, min(12, newValue))
            // Set to none while Repeat One's copy waits: let go of it now.
            releaseRepeatCopy()
        }
    }

    /// macOS only. iOS routes audio through `AVAudioSession` (AirPlay, Bluetooth), so this is ignored there.
    public var outputDeviceUID: String? {
        didSet {
            guard outputDeviceUID != oldValue else { return }
            #if os(macOS)
            for slot in slots { slot.player.audioOutputDeviceUniqueID = outputDeviceUID }
            #endif
        }
    }

    /// Loudness target. YouTube's `loudnessDb` is relative to this reference, so gain = -loudnessDB.
    public static let targetLUFS: Double = -14
    /// Gain limits for normalization, in dB.
    public static let maxCutDB: Double = 12
    public static let maxBoostDB: Double = 6

    // Tunables (internal so tests can shorten them).
    var maxRecoveryAttempts = 3
    var stallTimeout: TimeInterval = 12
    var preloadLead: TimeInterval = 30
    var timeInterval: TimeInterval = 0.5

    private let resolver: any StreamResolver
    private var userVolume: Float = 1
    private var crossfadeSeconds: TimeInterval = 0

    private var active: Slot
    /// Free player for the next track. nil while a crossfade is using it.
    private var standby: Slot?
    /// The outgoing player during a crossfade.
    private var fading: Slot?
    private var slots: [Slot] { [active, standby, fading, tempoSlot].compactMap { $0 } }

    /// Playing in sync (the extension at the end of this file): songs start when they are told to.
    public var inTime = false { didSet { if inTime != oldValue { inTimeChanged() } } }
    private var timedStart: Task<Void, Never>?
    private var cueCount = 0
    /// What holds for this engine: nothing of it while it plays in sync.
    private var ownStyle: CrossfadeStyle { inTime ? CrossfadeStyle(fadeOnPause: false, skipSilence: false) : Self.style }

    private var wantsToPlay = false { didSet { pausedItself = false } }
    /// `wantsToPlay` is off only because the player paused by itself (`timeControlChanged`), not because someone paused.
    private var pausedItself = false
    /// The player paused on its own (an interruption, a route change), nobody asked: `AudioSessionController` still
    /// resumes it after a call or Siri.
    public var pausedByItself: Bool { pausedItself }
    private var seekCount = 0
    private var loadGeneration = 0
    private var isLoading = false
    /// A seek asked for while the song loads: it starts there.
    private var seekWhileLoading: TimeInterval?
    private var failureDuringLoad: (message: String, connection: Bool)?
    /// Why the engine last gave up (`fail`).
    public private(set) var failedForConnection = false
    private var isRecovering = false
    /// Set once the engine gave up on the current item, so late AVPlayer callbacks don't overwrite `.failed`.
    private var hasFailed = false
    private var recoveryTask: Task<Void, Never>?
    /// Set when the engine started the next track by itself (end-of-track handoff or crossfade);
    /// the controller's following `load` of that track adopts it instead of reloading.
    public private(set) var handedOffTrackID: String? { didSet { if handedOffTrackID == nil { handedOffItself = false } } }
    /// That track is the one that played before it, gone into its own start (Repeat One with a transition): the
    /// controller's `restart` adopts it.
    private var handedOffItself = false

    private var nextTrack: Track?
    /// `nextTrack` is the playing song again because of Repeat One (`prepareNext(_:repeating:)`), not a next queue entry
    /// that happens to be the same song.
    private var nextRepeats = false
    private var preparedStream: (trackID: String, stream: PlayableStream)?
    private var prepareTask: Task<Void, Never>?

    /// Swapping the playing song's HLS item for its file (Reduce Vocals).
    private var vocalSwitch: Task<Void, Never>?

    private var timeObserver: Any?
    private var timeObserverPlayer: AVPlayer?
    private var stallTask: Task<Void, Never>?
    /// Checks a song that stopped at its end without AVPlayer saying so (see `watchStuckEnd`).
    private var endWatchTask: Task<Void, Never>?
    private var fadeTimer: Timer?
    private var fadeStart = Date()
    private var fadeLength: TimeInterval = 0
    /// The soft Next: the new song's place before its first sound; the fade begins once it moves (a second at most).
    private var fadeWaitsFrom: TimeInterval?
    /// The soft Next between two songs of Flow: through a filter (`TransitionMix.softNext`).
    private var fadeFilters = false
    /// The crossfade is worked out by the place in each song, its volumes inside their sound (`FlowFXControl.mix`), not
    /// by the 30 Hz timer: where the leaving song begins to go and how long it takes (its places).
    private var fadeByPlace: LeavingPlace?
    /// Both songs' parts of it over 0...1, and where and how fast the new one comes in.
    private var fadeCurve: (@Sendable (Double) -> (a: FlowFX, b: FlowFX))?
    private var fadeComes = (from: 0.0, length: 1.0)

    public var adjustment: (@MainActor (Track) -> SongAdjustment)?
    public var keepsNextReady = false
    /// The item playing now and since when (`keepsNextReady`: the next song isn't made ready for every song skipped through).
    private var settling: (item: ObjectIdentifier, since: Date)?

    // Diagnostics for tests and the probe.
    private(set) var resolveCount = 0
    private(set) var recoveryCount = 0
    private(set) var mediaResetCount = 0
    var activePlayer: AVPlayer { active.player }
    var isTimeObserverAttached: Bool { timeObserver != nil }
    var standbyTrackID: String? { standby?.track?.id }
    /// Where the next song waits.
    var standbyTime: TimeInterval? { standby.map { $0.player.currentTime().seconds } }
    var isCrossfading: Bool { fading != nil }
    var activeGain: Float { active.gain }
    /// What the playing song's tap turns it up by, nil without a tap.
    var activeTapGain: Float? { active.tapGain?.value }
    /// What plays, for Stream Info.
    var activeStream: PlayableStream? { active.stream }
    var activeTrack: Track? { active.track }
    var activeSilence: SilenceInfo? { active.silence }

    public init(resolver: any StreamResolver) {
        self.resolver = resolver
        active = Slot()
        standby = Slot()
        observeTimeControl(of: active)
        if let standby { observeTimeControl(of: standby) }
        VocalReduction.shared.register(self)
    }

    // MARK: PlaybackEngine

    public var currentTime: TimeInterval {
        if isRecovering { return active.lastGoodTime }
        // Until a seek lands it is where it was asked to go: the player may go on telling the old place.
        if active.isSeeking, let place = active.seeking?.place { return place }
        let t = active.player.currentTime().seconds
        return t.isFinite ? max(0, t) : 0
    }

    public var duration: TimeInterval? { duration(of: active) }

    /// The rate of the player that sounds, when it isn't the song's own: the next song's bend while a transition plays it,
    /// and until the second player took over in the return to its own tempo (as the Windows and Android engines). Not in
    /// sync, where the group's clock keeps the place; nil while it doesn't play.
    public var heardRate: Double? {
        let rate = Double(active.player.rate)
        guard !inTime, rate > 0, abs(rate - active.tempo) > 0.0005 else { return nil }
        return rate
    }

    /// Throws `CancellationError` when the caller was cancelled or a later `load`/`stop` superseded it,
    /// so a stale load never starts audio. A cancelled caller doesn't bump the generation either, which
    /// would cancel the load that replaced it.
    public func load(_ track: Track, startAt: TimeInterval, autoplay: Bool) async throws {
        try Task.checkCancellation()
        onTransportCommand?(autoplay ? .play : .cue)
        loadGeneration += 1
        timedStart?.cancel()
        let generation = loadGeneration
        func ensureCurrent() throws {
            guard generation == loadGeneration, !Task.isCancelled else {
                if generation == loadGeneration { isLoading = false }
                throw CancellationError()
            }
        }
        cancelStallWatch()
        recoveryTask?.cancel()
        isRecovering = false
        // Its turn came: failures of its standby count no more (as a next song again later, it is prepared as usual).
        if standbyFailures?.id == track.id { standbyFailures = nil }

        // The engine already started this track at the end of the previous one.
        if let handed = handedOffTrackID, handed == track.id, active.track?.id == track.id, startAt == 0 {
            handedOffTrackID = nil
            wantsToPlay = autoplay
            if autoplay {
                if active.player.timeControlStatus == .paused {
                    // Mid-transition the new song keeps the tempo it was bent to (play() would set 1).
                    if let running = flowRunning { active.player.rate = Float(running.rate) } else { active.player.play() }
                }
                emitCurrentState()
            } else {
                finishFade()
                active.player.pause()
                renewSound(active)
                emit(.state(.paused))
            }
            return
        }

        handedOffTrackID = nil
        hasFailed = false
        pausing = false
        finishFade()
        dropFlowPlan()
        repeatPlan.clear()
        isLoading = true
        seekWhileLoading = nil
        failureDuringLoad = nil
        wantsToPlay = autoplay
        emit(.state(.loading))
        active.player.pause()
        updateTimeObserver()

        if let standby, standby.track?.id == track.id, standby.isUsable, !Self.isExpired(standby.stream) {
            let old = active
            active = standby
            self.standby = old
            old.clear()
            if nextTrack?.id == track.id { nextTrack = nil }
            // Nothing of a transition that didn't happen stays on it (`seek` below puts it back at its start).
            active.fx?.clear()
            active.fade = 1
            active.player.automaticallyWaitsToMinimizeStalling = true
        } else {
            let stream: PlayableStream
            if let prepared = preparedStream, prepared.trackID == track.id, !Self.isExpired(prepared.stream) {
                stream = prepared.stream
                preparedStream = nil
            } else {
                do {
                    stream = try await resolve(track)
                } catch {
                    if generation == loadGeneration { isLoading = false }
                    throw error
                }
            }
            try ensureCurrent()
            install(stream, for: track, into: active)
        }
        active.recoveries = 0
        active.jumps = 0
        // Skip Silence: a song played from its start begins where its sound does.
        var start = startAt
        if startAt == 0 { start = introStart(of: active) }
        if let asked = seekWhileLoading { start = asked }
        active.lastGoodTime = start
        noteOwnEnd(active, at: start)

        // A standby set ready for a transition waits where the next song comes in, not at its start.
        let isAway = active.isAway(from: start)
        (active.cuedAt, active.seeking) = (nil, nil)
        if start > 0 || isAway {
            await active.player.seek(to: Self.cmTime(start), toleranceBefore: .zero, toleranceAfter: .zero)
            try ensureCurrent()
        }
        if active.tapOnlyForGain, active.stream?.url.isFileURL == true, let attaching = active.vocalTask {
            // A quiet download turned up by its tap: on before the first sound, so its volume doesn't jump.
            await attaching.value
            try ensureCurrent()
        }
        while let asked = seekWhileLoading, asked != start {
            start = asked
            active.lastGoodTime = start
            noteOwnEnd(active, at: start)
            await active.player.seek(to: Self.cmTime(start), toleranceBefore: .zero, toleranceAfter: .zero)
            try ensureCurrent()
        }
        isLoading = false
        noteHeard(active, at: start)
        applyVolumes()

        if let failure = failureDuringLoad {
            failureDuringLoad = nil
            recover(reason: failure.message, connection: failure.connection)
        } else if wantsToPlay {
            active.player.play()
            emitCurrentState()
        } else {
            emit(.state(.paused))
        }
    }

    public func play() {
        onTransportCommand?(.play)
        wantsToPlay = true
        pausing = false
        active.staleSound = false
        guard active.item != nil, !isLoading, !isRecovering else { return }
        if active.item?.status == .failed {
            let error = active.item?.error
            recover(reason: error?.localizedDescription ?? "Playback failed", connection: error.map(ConnectionErrors.isConnection) == true)
        } else if Self.isExpired(active.stream) {
            // Resuming after a long pause: the URL is stale, fetch a fresh one before AVPlayer hits a 403.
            recover(reason: "Stream expired", countsAsFailure: false)
        } else if active.player.rate > 0, flowRunning != nil || tempoSlot != nil {
            // Asked to play while it does, in a transition or on the way back from one: `play()` would set the song's own
            // tempo at once, off the other song's beat.
            return
        } else if ownStyle.fadeOnPause {
            pauseRamp?.cancel()
            if active.player.rate == 0 { active.fade = 0; applyVolumes() }
            // (Still fading out at a transition's tempo, it goes on at that.)
            let stillBent = active.keepsBend && active.player.rate > 0
            if !stillBent { active.player.play() }
            ramp(active, to: 1, over: 0.4)
            if stillBent, heardRate != nil, tempoAgain == nil {
                // It never stood, so nothing hid the way back to its own tempo.
                tempoFailed = 0
                keepTempo("played on within the pause's fade", tryAgain: standby?.track == nil)
            }
        } else if !active.keepsBend || active.player.rate == 0 {
            active.player.play()
        }
    }

    public func pause() {
        onTransportCommand?(.pause)
        timedStart?.cancel()
        wantsToPlay = false
        finishFade()
        cancelStallWatch()
        if ownStyle.fadeOnPause, active.player.rate > 0, !isLoading, !isRecovering {
            let slot = active
            pausing = true
            ramp(slot, to: 0, over: 0.3) { [weak self] in
                guard let self, !self.wantsToPlay else { return }
                self.pausing = false
                slot.player.pause()
                slot.fade = 1
                self.applyVolumes()
                self.renewSound(slot)
            }
        } else {
            pausing = false
            pauseRamp?.cancel()
            active.player.pause()
            renewSound(active)
            if active.fade < 1, fading == nil { active.fade = 1; applyVolumes() }
        }
        if isLoading || isRecovering { emit(.state(.paused)) }
    }

    /// Moves one player's fade to `target` in small steps, then runs `then`.
    private func ramp(_ slot: Slot, to target: Float, over seconds: Double, then: (@MainActor () -> Void)? = nil) {
        pauseRamp?.cancel()
        let start = slot.fade
        pauseRamp = Task { @MainActor [weak self] in
            let steps = 15
            for i in 1...steps {
                try? await Task.sleep(for: .seconds(seconds / Double(steps)))
                guard !Task.isCancelled, let self else { return }
                slot.fade = start + (target - start) * Float(i) / Float(steps)
                self.applyVolumes()
            }
            then?()
        }
    }

    public func stop() {
        onTransportCommand?(.stop)
        timedStart?.cancel()
        loadGeneration += 1
        hasFailed = false
        wantsToPlay = false
        pausing = false
        isLoading = false
        isRecovering = false
        recoveryTask?.cancel()
        prepareTask?.cancel()
        prepareTask = nil
        cancelStallWatch()
        finishFade()
        dropFlowPlan()
        repeatPlan.clear()
        active.clear()
        standby?.clear()
        nextTrack = nil
        preparedStream = nil
        handedOffTrackID = nil
        updateTimeObserver()
        emit(.state(.idle))
    }

    public func seek(to seconds: TimeInterval) {
        finishFade()
        // A start missed before the seek may be on time again (seeking back); one seeked past is re-planned.
        flowEarliest = nil
        flowFallback.reset()
        let target = max(0, seconds)
        active.lastGoodTime = target
        active.staleSound = false
        noteHeard(active, at: target)
        if isLoading { seekWhileLoading = target }
        guard !isLoading, !isRecovering else { return }
        noteOwnEnd(active, at: target)
        // (In a pause no tick plans: the mark isn't left behind the place.)
        put(active, at: target) { [weak self] in self?.flowChanged() }
    }

    /// Seeks, and takes no place the player tells for true until it is there (`tick`).
    private func put(_ slot: Slot, at seconds: TimeInterval, then: (@MainActor () -> Void)? = nil) {
        seekCount += 1
        let number = seekCount
        slot.seeking = (number, Date(), seconds)
        noteHeard(slot, at: seconds)
        slot.player.seek(to: Self.cmTime(seconds), toleranceBefore: .zero, toleranceAfter: .zero) { [weak self, weak slot] _ in
            Task { @MainActor in
                if let self, let slot, slot.seeking?.number == number {
                    slot.seeking = nil
                    self.noteHeard(slot, at: seconds)
                }
                then?()
            }
        }
    }

    /// After a pause during a transition: what the player has ready is made anew, or it would go on with a moment of it.
    private func renewSound(_ slot: Slot) {
        guard slot.staleSound, slot.player.rate == 0 else { return }
        slot.staleSound = false
        let at = slot.player.currentTime().seconds
        if at.isFinite { put(slot, at: at) }
    }

    /// Repeat One: from the song's start again, which Skip Silence puts at its first sound. Gone into its own start by
    /// itself already (with a crossfade or Flow, `preparesItself`): the copy plays on from where it is.
    public func restart() -> TimeInterval {
        if handedOffItself, let handed = handedOffTrackID, active.track?.id == handed {
            handedOffTrackID = nil
            if wantsToPlay { emitCurrentState() } else { play() }
            return currentTime
        }
        // Its turn came again: failures of its copy count no more (as a load does). Only while a transition goes into
        // it: without one nothing of it is prepared.
        if let id = active.track?.id, standbyFailures?.id == id, let next = nextTrack, isItself(next), mayGoInto(next) {
            standbyFailures = nil
        }
        let start = introStart(of: active)
        active.jumps = 0
        seek(to: start)
        // The last round ended without its transition: what was missed then doesn't count for this one.
        flowRetries = 0
        play()
        return start
    }

    /// Repeat One may hand the playing song over as its own next one (`RestartingEngine.preparesItself`).
    public var preparesItself: Bool { true }

    /// Repeat One doesn't start the song over after all (it ended again at once): a copy the engine went into by itself
    /// stops, as the song had stopped at its end, and nothing waits to be adopted. The next song then loads as usual.
    public func dropRepeat() {
        guard handedOffItself, let handed = handedOffTrackID, let song = active.track, song.id == handed else { return }
        diag("flow", "\(song.title) (repeat) ended again at once: its copy stops, the next song follows")
        handedOffTrackID = nil
        // A crossfade or Flow into it ends here (the song that ended goes), then the copy itself.
        finishFade()
        soundWatch?.cancel()
        soundWatch = nil
        active.clear()
        updateTimeObserver()
    }

    /// `next` is the playing song itself (Repeat One). The same song queued twice in a row is not: it is a next song.
    private func isItself(_ next: Track) -> Bool {
        nextRepeats && nextTrack?.id == next.id && (active.track.map { RepeatTransition.isRepeat($0.id, next.id) } ?? false)
    }

    /// Whether the engine may go into `next` by itself. The playing song as its own next one only while a transition
    /// goes into it (Flow, or a crossfade, as Settings › Transitions says): without one it starts over at its end
    /// (`restart`), as always.
    private func mayGoInto(_ next: Track) -> Bool {
        guard isItself(next), let a = active.track else { return true }
        let flow = Self.transition(Self.flowID(a), Self.flowID(next)) != nil
        return RepeatTransition.goesIntoItself(flowForPair: flow, crossfadeSeconds: crossfadeSeconds)
    }

    /// How the log names the song coming in: "Song → Song (repeat)" for Repeat One.
    private func incoming(_ next: Track) -> String {
        RepeatTransition.incoming(next.title, repeat: isItself(next))
    }

    /// The engine started `next` by itself (end-of-track handoff, crossfade, Flow) after `previous`: the controller's
    /// `load` of it adopts it, or its `restart` when it is the same song again (Repeat One).
    private func handOff(to next: Track, after previous: Track?) {
        handedOffTrackID = next.id
        handedOffItself = nextRepeats && nextTrack?.id == next.id && (previous.map { RepeatTransition.isRepeat($0.id, next.id) } ?? false)
        repeatPlan.wentOn(from: previous?.id, to: next.id)
        nextTrack = nil
        nextRepeats = false
    }

    /// Where a song played from its start begins: where the listener set it, else with Skip Silence where its sound does.
    private func introStart(of slot: Slot) -> TimeInterval {
        ownStart(of: slot) ?? (ownStyle.skipSilence ? slot.silence?.introSkip ?? 0 : 0)
    }

    public func prepareNext(_ track: Track?) { prepareNext(track, repeating: false) }

    /// `repeating`: `track` is the playing song again (Repeat One), see `RestartingEngine.prepareNext(_:repeating:)`.
    public func prepareNext(_ track: Track?, repeating: Bool) {
        nextRepeats = repeating && track != nil
        // In a pause no tick plans the transition into another next song.
        defer { flowChanged() }
        if track?.id == nextTrack?.id {
            guard let track else { return }
            // Repeat One's: an expired stream counts as none (it stays the next song for hours, so it is resolved again).
            if (preparedStream.map { $0.trackID == track.id && !(nextRepeats && Self.isExpired($0.stream)) } ?? false)
                || standby?.track?.id == track.id || prepareTask != nil { return }
        }
        if track?.id != nextTrack?.id {
            cancelFlowStart(keepingTempoReturn: true)
            if flowRunning == nil { dropFlowPlan() }
        }
        nextTrack = track
        prepareTask?.cancel()
        prepareTask = nil
        if preparedStream?.trackID != track?.id || (nextRepeats && Self.isExpired(preparedStream?.stream)) { preparedStream = nil }
        if let standby, standby.track != nil, standby.track?.id != track?.id { standby.clear() }
        guard let track, standby?.track?.id != track.id else { return }
        // Its standby failed again and again: it loads when its turn comes (`load`), not prepared here once more.
        if let failures = standbyFailures, failures.id == track.id, failures.givenUp { return }

        let refresh = refreshNext?.id == track.id ? refreshNext : nil
        if refresh != nil { refreshNext = nil }
        // Repeat One: the playing song is its own next one. Its stream plays a second time (another item, on the same
        // asset: `maybePreloadStandby`); asked for again only when it has to be (expired, failed while waiting,
        // resolved again for Flow).
        if refresh == nil, flowReresolved != track.id, isItself(track) {
            if let stream = active.stream, !Self.isExpired(stream) {
                preparedStream = (track.id, stream)
                maybePreloadStandby()
                return
            }
            // No transition goes into it: nothing is asked of the service, the song starts over at its end.
            if !mayGoInto(track) { return }
        }
        prepareTask = Task { [weak self] in
            guard let self else { return }
            // Looked up ahead, in the background: it never takes YouTube's one try during a bot-check pause (the song's
            // own load asks when it's due).
            let result: Result<PlayableStream, any Error>
            do {
                result = .success(try await YouTubeBotCheck.$background.withValue(true) {
                    try await self.resolve(track, forceRefresh: refresh != nil, allowLocal: refresh?.local ?? true)
                })
            } catch {
                result = .failure(error)
            }
            guard !Task.isCancelled, self.nextTrack?.id == track.id else { return }
            self.prepareTask = nil
            switch result {
            case .success(let stream):
                self.preparedStream = (track.id, stream)
                // Flow: measured now, so the transition (and its mark on the progress bar) is known long before the end.
                self.measureAhead(track, stream: stream)
                // Now, so that a quiet file starts as loud as it should be.
                if stream.isOwnFile { self.measureLoudness(track, stream: stream, slot: nil) }
                self.maybePreloadStandby()
            case .failure(let error):
                self.nextCantOpen(track, error)
            }
        }
    }

    /// The next song didn't open: no transition can go into it, so none is marked, and whoever queued it is told.
    private func nextCantOpen(_ track: Track, _ error: any Error) {
        guard !(error is CancellationError) else { return }
        diag("player", "\(track.title) didn't open ahead: \(error.localizedDescription)")
        if flowRunning == nil, flowStarting == nil { clearFlowPlanKeepingPair() }
        // Playing in sync, the group decides what becomes of it, at its turn.
        guard !inTime else { return }
        onPrepareFailed?(track.id, error)
    }

    /// The error of a next song that was found but whose sound didn't open.
    private struct StreamDidNotOpen: LocalizedError {
        let message: String
        var errorDescription: String? { message }
    }

    // MARK: Loudness

    /// Linear gain for a YouTube-style loudness value (dB above the -14 LUFS reference), clamped.
    public static func gain(forLoudnessDB loudness: Double?) -> Float {
        guard let loudness, loudness.isFinite else { return 1 }
        let db = min(maxBoostDB, max(-maxCutDB, -loudness))
        return Float(pow(10, db / 20))
    }

    private func applyVolumes() {
        for slot in slots {
            let gain = normalizationEnabled ? slot.gain : 1
            if let tapGain = slot.tapGain {
                // AVPlayer can't go above 1: what is missing for a quiet song, its tap adds (kept from clipping).
                tapGain.value = max(1, userVolume * gain)
                slot.player.volume = max(0, min(1, userVolume * gain) * slot.fade)
            } else {
                slot.player.volume = max(0, min(1, userVolume * gain * slot.fade))
            }
        }
    }

    /// How much louder the next song's player is than this one's (`FlowListener`), as `applyVolumes` sets them. Flow Classic
    /// listens without it, as ever.
    private func balance(_ a: Slot, _ b: Slot) -> Double {
        func level(_ slot: Slot) -> Double {
            let wanted = userVolume * (normalizationEnabled ? slot.gain : 1)
            return Double(slot.tapGain == nil ? min(1, wanted) : wanted)
        }
        return level(b) / level(a)
    }

    /// The quietest boost worth a tap of its own: half a decibel.
    static let smallestBoost: Float = 1.06

    /// Sound Check wants the slot's song louder than AVPlayer can play it, and a tap can reach it. Never asks for
    /// another stream just for this: what only streams as HLS stays as loud as it is.
    private func wantsTapGain(_ slot: Slot) -> Bool {
        normalizationEnabled && slot.gain >= Self.smallestBoost && slot.stream.map(VocalReduction.canTap) == true
    }

    // MARK: Items

    /// `forceRefresh`: not the cached URL (it just failed). `allowLocal`: a downloaded file may be used (by default only
    /// without `forceRefresh`: a recovery goes to the service, the file itself may be what failed). `hls`: not the file
    /// URL even where Reduce Vocals, Flow or the equalizer would want it (it failed even fresh; also for `hlsOnly`).
    private func resolve(_ track: Track, forceRefresh: Bool = false, allowLocal: Bool? = nil, hls: Bool = false) async throws -> PlayableStream {
        // One of the listener's files plays from where it is or not at all, whatever is asked for: no service has it.
        if track.provider == .local {
            guard let own = Self.localStream(for: track) else { throw OwnFileError.missing }
            if let seconds = own.duration { onDurationResolved?(track.id, seconds) }
            return own
        }
        // A downloaded song plays from the phone, online or not.
        if allowLocal ?? !forceRefresh, let local = Self.localStream(for: track) {
            if let seconds = local.duration { onDurationResolved?(track.id, seconds) }
            return local
        }
        if allowLocal ?? !forceRefresh, let there = await PlayedSongs.shared.streamFromElsewhere(track) {
            if let seconds = there.duration { onDurationResolved?(track.id, seconds) }
            return there
        }
        resolveCount += 1
        // Reduce Vocals is on: a stream its tap can reach (YouTube Music's file instead of HLS), when there is one.
        // A recovery asks for a fresh one: the cached file URL may be the one that just failed.
        if !hls, !hlsOnly.contains(track.id), VocalReduction.shared.amount > 0 || Self.flowWanted || Equalizer.shared.isOn,
           let direct = try? await resolver.processableStream(for: track, forceRefresh: forceRefresh) {
            if let seconds = direct.duration { onDurationResolved?(track.id, seconds) }
            return direct
        }
        let stream = try await resolver.resolveStream(for: track, forceRefresh: forceRefresh)
        // The current song's length shows before the item reports one; the next song's fills its queue row.
        if let seconds = stream.duration { onDurationResolved?(track.id, seconds) }
        return stream
    }

    /// The song's audio on this device: the listener's own file, else its download, else what was kept when it last played
    /// (`PlayedSongs`).
    public static func localStream(for track: Track) -> PlayableStream? {
        if track.provider == .local { return OwnFileStreams.shared.stream(for: track) }
        return DownloadStore.shared.playableStream(for: track) ?? PlayedSongs.shared.stream(of: track)
    }

    /// The song as Flow measures and previews it: the downloaded file, else a stream its effects reach, else the plain
    /// one.
    public func flowStream(for track: Track) async throws -> PlayableStream {
        if let local = Self.localStream(for: track) { return local }
        if track.provider == .local { throw OwnFileError.missing }
        if let there = await PlayedSongs.shared.streamFromElsewhere(track) { return there }
        if let direct = try? await resolver.processableStream(for: track) { return direct }
        return try await resolver.resolveStream(for: track, forceRefresh: false)
    }

    private func duration(of slot: Slot) -> TimeInterval? {
        Self.playableDuration(reported: slot.item?.duration.seconds, expected: slot.stream?.duration ?? slot.track?.duration)
    }

    /// AVFoundation reports twice the real length for YouTube's fragmented MP4 audio (it adds the `mvhd`
    /// duration to the fragments'). When the reported length is far above the expected one (the service's
    /// length for the stream, else the catalog's), half of it is the audio's own length, to a few milliseconds. The
    /// expected one is up to 2 s off: a transition planned back from that end came a bar later than from the kept file, in
    /// the editor and on Windows. Trusted only when half of it fits nothing.
    nonisolated static func playableDuration(reported: Double?, expected: TimeInterval?) -> TimeInterval? {
        guard let reported, reported.isFinite, reported > 0 else { return nil }
        if let expected, TransitionPlaces.isReportedDouble(reported, stated: expected) { return abs(reported / 2 - expected) <= 2 ? reported / 2 : expected }
        return reported
    }

    /// Whether the player finds a stream reported twice as long as it is (`playableDuration`), before it is open.
    public static func isReportedDouble(_ stream: PlayableStream) -> Bool {
        if stream.url.isFileURL { return FragmentedMP4.isFragmented(stream.url) }
        if case .indexed = stream.silenceSource { return true }
        return false
    }

    /// A song whose service doesn't say how loud it is (SoundCloud): measured with Flow's pieces, for Sound Check. Its gain
    /// follows when the measurement comes before the song plays (it was prepared ahead), else at its next play. The listener's
    /// own files are measured whole, once (`OwnFileStreams`). (A download brings its own.)
    private func measureLoudness(_ track: Track, stream: PlayableStream, slot: Slot?) {
        guard normalizationEnabled, stream.loudnessDB == nil else { return }
        if stream.isOwnFile {
            guard OwnFileStreams.shared.loudness(of: track.id) == nil else { return }
        } else {
            guard !stream.isLocal, FlowAnalyzer.canMeasure(stream), FlowAnalyzer.shared.loudness(track, stream: stream) == nil else { return }
        }
        Task { [weak self, weak slot] in
            let measured = stream.isOwnFile ? await OwnFileStreams.shared.measure(stream)
                : await FlowAnalyzer.shared.info(for: track, stream: stream, loudness: true)?.loudness
            guard let db = measured, let self, let slot, slot.track?.id == track.id, slot.player.currentTime().seconds < 1 else { return }
            slot.gain = Self.gain(forLoudnessDB: db)
            self.applyVolumes()
        }
    }

    /// `opened`: the stream's asset, when another player has it open already.
    private func install(_ stream: PlayableStream, for track: Track, into slot: Slot, opened: AVAsset? = nil) {
        slot.detachItemObservers()
        let item = AVPlayerItem(asset: opened ?? stream.makeAsset())
        item.preferredForwardBufferDuration = 30
        slot.track = track
        slot.stream = stream
        slot.heard = nil
        slot.seeking = nil
        slot.cuedAt = nil
        slot.staleSound = false
        slot.gain = Self.gain(forLoudnessDB: stream.loudnessDB ?? OwnFileStreams.shared.loudness(of: track.id) ?? FlowAnalyzer.shared.loudness(track, stream: stream))
        measureLoudness(track, stream: stream, slot: slot)
        slot.fade = 1
        observe(item, in: slot)
        #if os(macOS)
        if slot.player.audioOutputDeviceUniqueID != outputDeviceUID {
            slot.player.audioOutputDeviceUniqueID = outputDeviceUID
        }
        #endif
        slot.adjustment = adjustment?(track) ?? .none
        slot.endsAtOwn = false
        slot.player.replaceCurrentItem(with: item)
        applyVolumes()
        applySilence(to: slot)
        applyTempo(to: slot)
        applyOwnEnd(to: slot)
        slot.vocalTask?.cancel()
        slot.vocalTask = nil
        slot.vocalTap = false
        slot.tapGain = nil
        slot.tapOnlyForGain = false
        if Self.soundTapWanted {
            applyVocalFilter(to: slot)
        } else if wantsTapGain(slot), !Self.flowWanted {
            // (Flow's effects tap turns the song up as well.)
            slot.tapOnlyForGain = true
            applyVocalFilter(to: slot)
        }
        prepareFlow(slot)
    }

    // MARK: Reduce Vocals

    /// The slider crossed zero or moved: taps on (or off) every item; the taps read the amount themselves.
    func vocalAmountChanged() {
        let on = Self.soundTapWanted
        for slot in slots {
            if on {
                slot.tapOnlyForGain = false
                if !slot.vocalTap { applyVocalFilter(to: slot) }
            } else if slot.vocalTap, slot.tapGain != nil || slot.tapOnlyForGain, wantsTapGain(slot) {
                // It still turns a quiet song up.
                slot.tapOnlyForGain = true
            } else if slot.vocalTap {
                slot.vocalTask?.cancel()
                slot.vocalTask = nil
                slot.vocalTap = false
                slot.tapGain = nil
                slot.tapOnlyForGain = false
                slot.item?.audioMix = nil
                applyVolumes()
                if let id = slot.track?.id { VocalReduction.shared.set(.off, for: id) }
            }
        }
        // The next song, already resolved as HLS, would play unfiltered: resolve it again.
        let preparedHLS = preparedStream.map { !VocalReduction.canTap($0.stream) } ?? false
        let standbyHLS = standby?.stream.map { !VocalReduction.canTap($0) } ?? false
        if on, fading == nil, let next = nextTrack, preparedHLS || standbyHLS, !hlsOnly.contains(next.id) {
            if standbyHLS { standby?.clear() }
            preparedStream = nil
            nextTrack = nil
            prepareNext(next, repeating: nextRepeats)
        }
    }

    /// Puts the tap on the slot's item, once its audio track is known. An HLS item of the playing song is swapped
    /// for the same audio as a file first, when the service has one.
    private func applyVocalFilter(to slot: Slot) {
        guard let track = slot.track, let stream = slot.stream, let item = slot.item else { return }
        slot.vocalTap = true
        guard VocalReduction.canTap(stream) else {
            // Tried once per song while the filter stays on (`vocalTap` stays set): the slider moving doesn't ask again.
            if slot === active { switchToTappable(track) }
            return
        }
        let asset = item.asset
        slot.vocalTask = Task { [weak self, weak slot] in
            let audio = try? await asset.loadTracks(withMediaType: .audio).first
            guard !Task.isCancelled, let self, let slot, slot.item === item, slot.vocalTap else { return }
            let gain = TapGain()
            guard let audio, let mix = VocalTap.audioMix(for: audio, gain: gain) else {
                diag("player", "vocal filter: no audio track to tap for \(track.title)")
                VocalReduction.shared.set(.unavailable, for: track.id)
                return
            }
            slot.tapGain = gain
            // It takes the place of Flow's effects: a transition's volume is the player's again (`flowStep`).
            slot.fx?.clear()
            slot.fx = nil
            if self.flowStarting != nil, slot === self.standby { slot.fade = 0 }
            self.applyVolumes()
            item.audioMix = mix
            VocalReduction.shared.set(.filtering, for: track.id)
            if slot === self.active {
                diag("player", slot.tapOnlyForGain ? "Sound Check turns \(track.title) up (\(String(format: "%.1f", gain.value))x)"
                     : "vocal filter on for \(track.title)")
            }
        }
    }

    /// The playing song streams as HLS: fetch it as a file and continue from the same place, as a recovery does.
    private func switchToTappable(_ track: Track) {
        // Its file URL failed even fresh: it stays on HLS.
        if hlsOnly.contains(track.id) {
            VocalReduction.shared.set(.unavailable, for: track.id)
            return
        }
        VocalReduction.shared.set(.switching, for: track.id)
        let generation = loadGeneration
        let item = active.item
        vocalSwitch?.cancel()
        vocalSwitch = Task { [weak self] in
            // A song still loading (its HLS stream was resolved before the filter came on) is swapped once it plays.
            for _ in 0..<100 {
                guard let self, self.isLoading || self.isRecovering else { break }
                try? await Task.sleep(for: .milliseconds(200))
            }
            guard let self, !Task.isCancelled else { return }
            let stream = try? await self.resolver.processableStream(for: track)
            let position = self.currentTime
            guard generation == self.loadGeneration, !Task.isCancelled, self.active.item === item,
                  Self.soundTapWanted, !self.isLoading, !self.isRecovering else {
                if VocalReduction.shared.status(for: track.id) == .switching { VocalReduction.shared.set(.off, for: track.id) }
                return
            }
            guard let stream else {
                diag("player", "vocal filter: \(track.title) only streams as HLS")
                VocalReduction.shared.set(.unavailable, for: track.id)
                return
            }
            // While swapping, the old item's pause isn't the listener's (`timeControlChanged` skips it).
            self.isRecovering = true
            self.active.lastGoodTime = max(position, self.active.lastGoodTime)
            let recoveries = self.active.recoveries
            self.install(stream, for: track, into: self.active)
            self.active.recoveries = recoveries
            let resume = self.active.lastGoodTime
            if resume > 0 {
                await self.active.player.seek(to: Self.cmTime(resume), toleranceBefore: .zero, toleranceAfter: .zero)
            }
            guard generation == self.loadGeneration else { return }
            self.isRecovering = false
            self.noteHeard(self.active, at: resume)
            diag("player", "vocal filter: \(track.title) switched from HLS to the audio file at \(Int(resume)) s")
            if self.wantsToPlay {
                self.active.player.play()
                self.emitCurrentState()
            } else {
                self.emit(.state(.paused))
            }
        }
    }

    // MARK: Skip Silence

    /// Looks up (or starts measuring) the silence of the slot's song. Known at once for a downloaded song or one
    /// measured before; otherwise measured from the stream's first and last seconds while it plays.
    private func applySilence(to slot: Slot) {
        slot.silenceTask?.cancel()
        slot.silenceTask = nil
        slot.silence = nil
        guard ownStyle.skipSilence, let track = slot.track, let stream = slot.stream, let item = slot.item else { return }
        if let known = SilenceAnalyzer.shared.cached(for: track, stream: stream) {
            setSilence(known, slot: slot, item: item, late: false)
            return
        }
        guard stream.url.isFileURL || stream.silenceSource != nil else { return }
        slot.silenceTask = Task { [weak self, weak slot] in
            let info = await SilenceAnalyzer.shared.info(for: track, stream: stream)
            guard !Task.isCancelled, let self, let slot, let info, slot.item === item else { return }
            self.setSilence(info, slot: slot, item: item, late: true)
        }
    }

    private func setSilence(_ info: SilenceInfo, slot: Slot, item: AVPlayerItem, late: Bool) {
        slot.silence = info
        // The item ends where the quiet ending starts: AVPlayer then reports its end there, and the next song
        // (handoff or crossfade, see `effectiveEnd`) starts at once.
        if !slot.endsAtOwn, let end = info.endTime(duration: slot.stream?.duration ?? slot.track?.duration ?? duration(of: slot)) {
            item.forwardPlaybackEndTime = Self.cmTime(end)
        }
        // Measured after the song started: jump over the silence it is still in.
        if late, ownStart(of: slot) == nil, let skip = info.introSkip {
            let t = slot.player.currentTime().seconds
            // (One that waits for a transition, or came in with it, is where that wants it: a place may be in the silence.)
            let busy = slot.cuedAt != nil || slot === active && (isLoading || isRecovering || flowRunning != nil)
            if t.isFinite, t < skip - 0.3, !busy {
                put(slot, at: skip)
            }
        }
    }

    /// AVFoundation can report twice the real length for YouTube's fragmented MP4 (streamed or downloaded), and
    /// then never reaches what it thinks is the end: the song stopped at its real end without an end notification,
    /// so repeat and the next song never came. The item ends at the real length instead.
    private func clampEnd(of slot: Slot) {
        guard let item = slot.item, let real = duration(of: slot) else { return }
        let reported = item.duration.seconds
        guard reported.isFinite, reported > real + 1 else { return }
        let current = item.forwardPlaybackEndTime
        if current.isValid, current.seconds.isFinite, current.seconds > 0, current.seconds <= real { return }
        item.forwardPlaybackEndTime = Self.cmTime(real)
        diag("player", "item claims \(Int(reported)) s, ends it at \(Int(real)) s")
    }

    /// A song that stopped (or waits for data that never comes) at its end without the end notification:
    /// after a moment, treat it as ended.
    private func watchStuckEnd() {
        guard endWatchTask == nil, wantsToPlay, let item = active.item else { return }
        let slot = active
        endWatchTask = Task { [weak self] in
            try? await Task.sleep(for: .seconds(1.5))
            guard let self, !Task.isCancelled else { return }
            self.endWatchTask = nil
            guard slot === self.active, slot.item === item, self.wantsToPlay, !self.isLoading, !self.isRecovering,
                  slot.player.timeControlStatus != .playing, self.isNearEnd(slot) else { return }
            diag("player", "stopped at the end without an end notice, moving on")
            self.itemEnded(slot)
        }
    }

    /// Where the slot's song ends: its length, or earlier where a long quiet ending starts (Skip Silence).
    private func effectiveEnd(of slot: Slot) -> TimeInterval? {
        duration(of: slot).map { end(of: slot, lasting: $0) }
    }

    private func end(of slot: Slot, lasting d: TimeInterval) -> TimeInterval {
        if let end = ownEnd(of: slot) { return min(d, end) }
        if ownStyle.skipSilence, let end = slot.silence?.endTime(duration: d) { return min(d, end) }
        return d
    }

    /// The transition editor plans with the end this player plans with. (Not a file that holds the song several times.)
    private func tellLength(of slot: Slot) {
        guard let track = slot.track, let length = duration(of: slot) else { return }
        let id = FlowAnalyzer.key(for: track, stream: slot.stream)
        if LoopedUploads.shared.pass(of: id) == nil { FlowAnalyzer.shared.lasts(id, length) }
    }

    private func observe(_ item: AVPlayerItem, in slot: Slot) {
        let center = NotificationCenter.default
        slot.itemObservers = [
            center.addObserver(forName: AVPlayerItem.didPlayToEndTimeNotification, object: item, queue: .main) { [weak self, weak slot, weak item] _ in
                MainActor.assumeIsolated {
                    guard let self, let slot, let item, slot.item === item else { return }
                    self.itemEnded(slot)
                }
            },
            center.addObserver(forName: AVPlayerItem.failedToPlayToEndTimeNotification, object: item, queue: .main) { [weak self, weak slot, weak item] note in
                let error = note.userInfo?[AVPlayerItemFailedToPlayToEndTimeErrorKey] as? Error
                let message = error?.localizedDescription ?? "Playback failed"
                let connection = error.map(ConnectionErrors.isConnection) == true
                MainActor.assumeIsolated {
                    guard let self, let slot, let item, slot.item === item else { return }
                    self.itemFailed(slot, message: message, connection: connection)
                }
            },
            center.addObserver(forName: AVPlayerItem.newErrorLogEntryNotification, object: item, queue: .main) { [weak self, weak slot, weak item] _ in
                MainActor.assumeIsolated {
                    guard let self, let slot, let item, slot.item === item else { return }
                    // An expired or revoked URL shows up as HTTP 403/410; AVPlayer would otherwise retry and stall.
                    guard let code = item.errorLog()?.events.last?.errorStatusCode, code == 403 || code == 410 else { return }
                    self.itemFailed(slot, message: "HTTP \(code)")
                }
            },
        ]
        slot.statusObservation = item.observe(\.status, options: [.new]) { [weak self, weak slot] item, _ in
            let status = item.status
            let message = item.error?.localizedDescription ?? "Playback failed"
            let connection = item.error.map(ConnectionErrors.isConnection) == true
            let itemID = ObjectIdentifier(item)
            DispatchQueue.main.async {
                MainActor.assumeIsolated {
                    guard let self, let slot, let current = slot.item, ObjectIdentifier(current) == itemID else { return }
                    if status == .failed { self.itemFailed(slot, message: message, connection: connection) }
                    if status == .readyToPlay { self.applyOwnEnd(to: slot); self.clampEnd(of: slot); self.tellLength(of: slot) }
                    if status == .readyToPlay, slot === self.standby {
                        self.applyVolumes()
                        // (In a pause no tick shows the transition that can come now.)
                        self.flowChanged()
                    }
                }
            }
        }
    }

    private func observeTimeControl(of slot: Slot) {
        slot.timeControlObservation = slot.player.observe(\.timeControlStatus, options: [.new]) { [weak self, weak slot] player, _ in
            let status = player.timeControlStatus
            DispatchQueue.main.async {
                MainActor.assumeIsolated {
                    guard let self, let slot, slot === self.active else { return }
                    self.timeControlChanged(status)
                }
            }
        }
    }

    private func timeControlChanged(_ status: AVPlayer.TimeControlStatus) {
        // Read the live status: the KVO hop to the main queue can arrive after it changed again.
        _ = status
        let status = active.player.timeControlStatus
        updateTimeObserver()
        guard !isLoading, !isRecovering, !hasFailed else { return }
        switch status {
        case .playing:
            cancelStallWatch()
            emit(.state(.playing))
        case .waitingToPlayAtSpecifiedRate:
            guard active.item != nil else { return }
            if isNearEnd(active) { watchStuckEnd() }
            emit(.state(.buffering))
            startStallWatch()
        case .paused:
            cancelStallWatch()
            guard active.item != nil else { return }
            if wantsToPlay {
                // AVPlayer pauses itself at the end of an item; the end notification handles that.
                if isNearEnd(active) { watchStuckEnd(); return }
                if active.item?.status == .failed { return }
                diag("player", String(format: "paused from outside at %.1f s", currentTime))
                wantsToPlay = false
                pausedItself = true
                // Paused from outside (an interruption, a route change): a transition getting ready is called off, one
                // running ends with the new song alone, as on a pause.
                finishFade()
                renewSound(active)
            }
            emit(.state(.paused))
        @unknown default:
            break
        }
    }

    private func emitCurrentState() {
        switch active.player.timeControlStatus {
        case .playing: emit(.state(.playing))
        case .waitingToPlayAtSpecifiedRate: emit(.state(.buffering))
        case .paused: emit(.state(wantsToPlay ? .buffering : .paused))
        @unknown default: break
        }
    }

    private func isNearEnd(_ slot: Slot) -> Bool {
        guard let d = effectiveEnd(of: slot) else { return false }
        let t = slot.player.currentTime().seconds
        return t.isFinite && t >= d - 1
    }

    // MARK: End of track

    private func itemEnded(_ slot: Slot) {
        if slot === fading { flowRunning != nil ? finishFlow() : finishFade(); return }
        guard slot === active else { return }
        if undoJump(of: slot, at: slot.player.currentTime().seconds) { return }
        endWatchTask?.cancel()
        endWatchTask = nil
        cancelStallWatch()
        // A transition still getting ready (the song ended before its planned start): called off, the next song
        // takes over plainly below.
        if flowStarting != nil {
            diag("flow", "the song ended before the transition started: the next song follows from its start")
            cancelFlowStart()
        }
        if !inTime, wantsToPlay, let standby, let next = nextTrack, standby.track?.id == next.id, standby.isUsable, mayGoInto(next) {
            // Near-gapless: the next item is already buffered in the standby player.
            let old = active
            let previous = old.track
            active = standby
            self.standby = old
            old.clear()
            active.fade = 1
            active.recoveries = 0
            // Nothing of a planned transition stays on it: no effects, waiting for data as usual, from its start.
            active.fx?.clear()
            active.player.automaticallyWaitsToMinimizeStalling = true
            dropFlowPlan()
            applyVolumes()
            playFromStart(active)
            handOff(to: next, after: previous)
            updateTimeObserver()
            emit(.finished)
        } else {
            emit(.state(.ended))
            emit(.finished)
        }
    }

    /// Repeat One's copy waits, but no transition goes into it any more (Settings › Transitions set to none): it is let go
    /// of, and the song starts over at its end (`restart`). Its stream stays prepared, should one be set again. A
    /// transition already under way is left alone.
    @discardableResult
    private func releaseRepeatCopy() -> Bool {
        guard let next = nextTrack, let standby, standby.track?.id == next.id, isItself(next), !mayGoInto(next),
              fading == nil, flowRunning == nil, flowStarting == nil else { return false }
        if let stream = standby.stream { preparedStream = (next.id, stream) }
        dropFlowPlan()
        standby.clear()
        diag("flow", "\(incoming(next)): no transition into it any more, it starts over at its end")
        return true
    }

    /// The next song was downloaded since its stream was prepared, and it isn't open yet: it plays from the file, which may be
    /// another recording, so that one is measured and the transition planned again.
    private func takeDownloadOfNext() {
        guard let next = nextTrack, let prepared = preparedStream, prepared.trackID == next.id else { return }
        let saved = DownloadStore.shared.playableStream(for: next)
        guard let saved, PlayingCopy.takesDownload(saved.url, over: prepared.stream.url, failed: standbyFailures?.id == next.id, repeats: isItself(next)) else { return }
        diag("player", "\(next.title) is saved now: it plays from its file")
        preparedStream = (next.id, saved)
        if let seconds = saved.duration { onDurationResolved?(next.id, seconds) }
        measureAhead(next, stream: saved)
    }

    private func maybePreloadStandby() {
        if releaseRepeatCopy() { return }
        guard tempoAgain == nil else { return }
        takeDownloadOfNext()
        guard let next = nextTrack, let standby, standby.track == nil,
              let prepared = preparedStream, prepared.trackID == next.id, !Self.isExpired(prepared.stream),
              mayGoInto(next), let d = effectiveEnd(of: active) else { return }
        // In seconds of listening.
        let remaining = (d - currentTime) / active.pace
        // Flow needs the next song early enough to measure it and line its beat up, and ready before the transition
        // (which a long quiet ending or the editor can put more than a minute before the end).
        var lead = max(preloadLead, crossfadeSeconds + 10, Self.flowWanted ? 75 : 0)
        if let plan = flowPlan, let a = active.track, flowPlanFor == a.id + ">" + next.id { lead = max(lead, (d - plan.outStart) / active.pace + 15) }
        guard remaining <= lead || wantsNextReadyNow else { return }
        preparedStream = nil
        // The playing song again (Repeat One): a second item on the asset it plays from.
        let opened = isItself(next) && active.stream?.url == prepared.stream.url ? active.item?.asset : nil
        install(prepared.stream, for: next, into: standby, opened: opened)
        // The next song waits at its own start, or with Skip Silence at its first sound. (Measured later, `setSilence`
        // moves it there.)
        let start = introStart(of: standby)
        if start > 0 { put(standby, at: start) }
    }

    private func maybeStartCrossfade() {
        guard crossfadeSeconds > 0, fading == nil, wantsToPlay, !isLoading, !isRecovering, flowStarting == nil,
              // flatMap: "no transition" must be nil itself (map gives an optional that holds nil, which isn't nil).
              active.track.flatMap({ Self.transition(Self.flowID($0), nextTrack.map(Self.flowID)) }) == nil,
              let standby, let next = nextTrack, standby.track?.id == next.id,
              standby.item?.status == .readyToPlay,
              let d = effectiveEnd(of: active), (d - (ownStart(of: active) ?? 0)) / active.pace > crossfadeSeconds * 2 else { return }
        // Same album: let it run on gapless, as the record was made.
        if let track = active.track, Self.style.keepsTogether(track, next, inOrder: Self.albumInOrder(), repeating: isItself(next)) { return }
        let remaining = (d - currentTime) / active.pace
        guard remaining <= crossfadeSeconds, remaining > 0.25 else { return }
        crossfade(to: standby, next: next, over: remaining)
        emit(.finished)
    }

    /// The next song comes in on its own player while the one playing fades out; the controller's `load` of it adopts it.
    private func crossfade(to incoming: Slot, next: Track, over seconds: TimeInterval, filters: Bool = false, waits: Bool = false) {
        let old = active
        active = incoming
        standby = nil
        fading = old
        active.fade = 0
        active.recoveries = 0
        old.fade = 1
        fadeWaitsFrom = nil
        fadeFilters = filters
        fadeLength = seconds
        fadeStart = Date()
        fadeByPlace = nil
        fadeCurve = nil
        if let fxOld = old.fx, let fxNew = incoming.fx {
            // By the place in each song, inside their sound: the 30 Hz timer of the app stands still whenever the app is
            // busy, as it is when the song changes, and a filter set by the clock comes off what is heard. What the taps
            // had worked out before is given its volume by the players, by the same places.
            let leaving = LeavingPlace(length: seconds * old.pace)
            let comes = (from: introStart(of: incoming), length: max(0.01, seconds * incoming.tempo))
            let curve = Self.style.curve
            let both: @Sendable (Double) -> (a: FlowFX, b: FlowFX) = { p in
                if filters { return TransitionMix.softNext(at: p) }
                let gains = curve.gains(at: p)
                var a = FlowFX.neutral, b = FlowFX.neutral
                a.gain = gains.outgoing
                b.gain = gains.incoming
                return (a, b)
            }
            fxOld.mix = { both(leaving.part(at: $0)).a }
            fxNew.mix = { both(max(0, min(1, ($0 - comes.from) / comes.length))).b }
            // Not waiting for the new one's first sound: the leaving one goes from where it is heard now.
            if !waits { leaving.from = old.player.currentTime().seconds }
            (fadeByPlace, fadeCurve, fadeComes) = (leaving, both, comes)
        }
        applyVolumes()
        // From its start, should a Flow plan dropped since have left it at a later bar.
        playFromStart(active)
        handOff(to: next, after: old.track)
        updateTimeObserver()
        fadeTimer = Timer.whileTouched(every: 1.0 / 30) { [weak self] in self?.fadeStep() }
    }

    private func fadeStep() {
        guard let fading else { return finishFade() }
        if let from = fadeWaitsFrom {
            // The soft Next: the last song stays up until the new one is heard (it may have to load its start first: a
            // transition had it waiting at a later bar).
            let heard = active.player.timeControlStatus == .playing && active.player.currentTime().seconds > from + 0.01
            if !heard, Date().timeIntervalSince(fadeStart) < 4 { return }
            fadeWaitsFrom = nil
            fadeStart = Date()
            // By place: the leaving one goes from where it is heard now.
            if let leaving = fadeByPlace { leaving.from = fading.player.currentTime().seconds }
        }
        let p = min(1, Date().timeIntervalSince(fadeStart) / max(0.01, fadeLength))
        if let leaving = fadeByPlace, let curve = fadeCurve {
            // Their volumes are in their sound; the players' only where the tap hadn't got the mix yet (by the same places).
            let aTime = fading.player.currentTime().seconds, bTime = active.player.currentTime().seconds
            let pB = aTime.isFinite && bTime.isFinite ? max(0, min(1, (bTime - fadeComes.from) / fadeComes.length)) : p
            fading.fade = fading.fx?.shapes(aTime) == true ? 1 : curve(aTime.isFinite ? leaving.part(at: aTime) : p).a.gain
            active.fade = active.fx?.shapes(bTime) == true ? 1 : curve(pB).b.gain
            applyVolumes()
            // Over once the leaving song is heard to be gone (its tap works ahead of what is heard).
            let gone = aTime.isFinite && aTime >= leaving.from + leaving.length
            if gone || fading.player.rate == 0 || Date().timeIntervalSince(fadeStart) > fadeLength + 3 { finishFade() }
            return
        }
        if fadeFilters {
            let fx = TransitionMix.softNext(at: p)
            fading.fade = fx.a.gain
            active.fade = fx.b.gain
            fading.fx?.set(fx.a)
            active.fx?.set(fx.b)
        } else {
            let gains = Self.style.curve.gains(at: p)
            active.fade = gains.incoming
            fading.fade = gains.outgoing
        }
        applyVolumes()
        if p >= 1 { finishFade() }
    }

    private func finishFade() {
        cancelFlowStart()
        if flowRunning != nil { return finishFlow(cutShort: true) }
        fadeTimer?.invalidate()
        fadeTimer = nil
        guard let old = fading else { return }
        fading = nil
        old.clear()
        standby = old
        active.fade = 1
        if fadeByPlace != nil, !wantsToPlay, active.fx?.mix != nil {
            // Cut short by a pause: what the new song has ready is still quieter (or thinner), made anew on Play.
            active.staleSound = true
        }
        if fadeFilters || fadeByPlace != nil {
            fadeFilters = false
            active.fx?.clear()
        }
        (fadeByPlace, fadeCurve) = (nil, nil)
        applyVolumes()
        maybePreloadStandby()
    }

    // MARK: Flow

    /// Measures the slot's song for Flow and gives it the effects tap, when any song may get a transition. `effects`
    /// false: measured only, its item left as it is (it is playing, see `ensureFlowPrepared`).
    private func prepareFlow(_ slot: Slot, effects: Bool = true) {
        slot.flowTask?.cancel()
        slot.flowTask = nil
        slot.flowInfo = nil
        slot.fx = nil
        slot.fxPending = false
        slot.flowPrepared = false
        guard Self.flowWanted, let track = slot.track, let stream = slot.stream, let item = slot.item else { return }
        slot.flowPrepared = true
        // Bent tempo keeps its pitch (a song that plays at another tempo has its own say in it, `applyTempo`).
        if effects, slot.adjustment.tempo.isNormal { item.audioTimePitchAlgorithm = .spectral }
        slot.flowInfo = FlowAnalyzer.shared.cached(track, stream: stream)
        // The effects need a stream a tap can reach, and the Reduce Vocals tap isn't on it.
        let tappable = effects && VocalReduction.canTap(stream) && VocalReduction.shared.amount == 0
        slot.fxPending = tappable
        let asset = item.asset
        slot.flowTask = Task { [weak self, weak slot] in
            if tappable, let audio = try? await asset.loadTracks(withMediaType: .audio).first,
               let slot, slot.item === item, !slot.vocalTap || slot.tapOnlyForGain {
                let control = FlowFXControl()
                if let mix = FlowFXControl.audioMix(for: audio, control: control) {
                    // It also turns the song up for Sound Check, so a tap only for that isn't needed.
                    slot.vocalTask?.cancel()
                    slot.vocalTask = nil
                    slot.vocalTap = false
                    slot.tapOnlyForGain = false
                    slot.tapGain = control.gain
                    self?.applyVolumes()
                    item.audioMix = mix
                    slot.fx = control
                }
            }
            if let slot, slot.item === item { slot.fxPending = false }
            guard !Task.isCancelled, slot?.flowInfo?.isCurrent != true, FlowAnalyzer.canMeasure(stream) else { return }
            let info = await FlowAnalyzer.shared.info(for: track, stream: stream, detailed: true)
            guard !Task.isCancelled, let slot, slot.item === item else { return }
            slot.flowInfo = info
        }
    }

    /// Flow came on after the slot's song was loaded (switched on in Settings or for the playlist, a song of another
    /// playlist before it, a pair's first song just started): measured now. Only a song that isn't playing gets the
    /// effects too: putting a new audio mix (and another tempo algorithm) on a playing item can drop its sound for a
    /// moment, at no particular spot. A playing song's transition then works its volume (and the next song's tempo).
    private func ensureFlowPrepared(_ slot: Slot) {
        guard Self.flowWanted, !slot.flowPrepared, slot.item != nil, slot.stream != nil, let title = slot.track?.title else { return }
        let playing = slot.player.rate != 0 || slot.player.timeControlStatus != .paused
        diag("flow", "\(title): measuring it now (it was loaded before Flow applied)\(playing ? "; no effects, it is playing" : "")")
        prepareFlow(slot, effects: !playing)
    }

    /// Measures the next song as soon as its stream is known, long before its standby is installed: the transition
    /// (and its mark on the progress bar) is then known early instead of a minute before the end.
    private func measureAhead(_ track: Track, stream: PlayableStream) {
        let audio = FlowAnalyzer.key(for: track, stream: stream)
        guard Self.flowWanted, flowMeasuringNext != audio, let a = active.track,
              Self.transition(Self.flowID(a), Self.flowID(track)) != nil,
              FlowAnalyzer.shared.cached(track, stream: stream)?.isCurrent != true, !FlowAnalyzer.shared.hasFailed(track, stream: stream),
              FlowAnalyzer.canMeasure(stream) else { return }
        flowMeasuringNext = audio
        diag("flow", "measuring the next song ahead: \(track.title)")
        Task { _ = await FlowAnalyzer.shared.info(for: track, stream: stream, detailed: true) }
    }

    /// The next song was resolved as HLS before Flow applied: neither the measuring nor the effects reach it. Resolved
    /// again (once) as a file, as Reduce Vocals does.
    private func reresolveForFlow(_ next: Track, stream: PlayableStream) -> Bool {
        guard flowReresolved != next.id, !hlsOnly.contains(next.id), !FlowAnalyzer.canMeasure(stream), !VocalReduction.canTap(stream),
              fading == nil, flowStarting == nil, nextTrack?.id == next.id,
              // Not near the end: a ready next song isn't given up for it there.
              let end = effectiveEnd(of: active), end - currentTime > 30 else { return false }
        flowReresolved = next.id
        diag("flow", "\(next.title) was resolved as HLS: resolving it again as a file Flow can measure")
        if standby?.track?.id == next.id { standby?.clear() }
        preparedStream = nil
        nextTrack = nil
        prepareNext(next, repeating: nextRepeats)
        return true
    }

    /// What Flow knows of a song's beat: measured, known not to be measurable (planned without it), or still coming.
    private enum FlowBeat {
        case known(FlowInfo)
        case unmeasurable
        case pending
    }

    private func flowBeat(of track: Track, slot: Slot?, stream: PlayableStream?) -> FlowBeat {
        if var info = FlowAnalyzer.shared.cached(track, stream: stream) ?? slot?.flowInfo {
            info.sung = Self.sung(track)
            return .known(info)
        }
        if let stream, !FlowAnalyzer.canMeasure(stream) { return .unmeasurable }
        if FlowAnalyzer.shared.hasFailed(track, stream: stream) { return .unmeasurable }
        return .pending
    }

    /// How the listener has the next song: its tempo, its start and end.
    private func ownAdjustment(of next: Track, _ nextSlot: Slot?) -> SongAdjustment { nextSlot?.adjustment ?? adjustment?(next) ?? .none }

    private func nextLength(_ next: Track, _ nextSlot: Slot?, _ nextStream: PlayableStream?) -> TimeInterval? {
        nextSlot.flatMap { knownLength($0) } ?? nextStream?.duration ?? next.duration
    }

    /// Where the two songs start and end as they play now: which places chosen in them count goes by it.
    private func edges(_ a: Track, _ next: Track, _ nextSlot: Slot?, _ nextStream: PlayableStream?, aEnd: TimeInterval) -> FlowEdges {
        let length = nextLength(next, nextSlot, nextStream)
        let trim = ownAdjustment(of: next, nextSlot).trim.fitted(to: length)
        let pass = LoopedUploads.shared.pass(of: FlowAnalyzer.key(for: next, stream: nextStream))
        let moved = TransitionPlaces.movedLength(stated: active.stream?.duration ?? a.duration, reported: active.item?.duration.seconds, real: duration(of: active))
        return FlowEdges(startA: ownStart(of: active) ?? 0, endA: aEnd, startB: trim.start ?? 0,
                         endB: length.map { trim.end ?? min($0, pass ?? .infinity) }, repeats: RepeatTransition.isRepeat(a.id, next.id),
                         movedFrom: moved.map { end(of: active, lasting: $0) })
    }

    /// A pair moved by beats that plays as it was planned keeps the places it came to (`TransitionChoice.withPlaces`). Not where
    /// another recording plays for one of them: a second device may play yet another, where moves by beats still meet the beat and
    /// these places wouldn't.
    private func settle(_ choice: TransitionChoice, _ plan: FlowPlan, _ edges: FlowEdges, from a: Track, into next: Track, nextSlot: Slot, nextStream: PlayableStream?) -> (() -> Void)? {
        // (Nor from a song that kept another transition's tempo.)
        guard let write = Self.settlesTransition, choice.isCounted, flowEarliest == nil, flowRetries == 0, heardRate == nil,
              active.fx != nil, nextSlot.fx != nil,
              FlowAnalyzer.key(for: a, stream: active.stream) == Self.flowID(a), FlowAnalyzer.key(for: next, stream: nextStream) == Self.flowID(next),
              case .known(let measuredA) = flowBeat(of: a, slot: active, stream: active.stream), measuredA.isCurrent,
              case .known(let measuredB) = flowBeat(of: next, slot: nextSlot, stream: nextStream), measuredB.isCurrent else { return nil }
        let adjustment = ownAdjustment(of: next, nextSlot)
        let endingA = measuredA.ending(at: ownEnd(of: active) ?? LoopedUploads.shared.pass(of: FlowAnalyzer.key(for: a, stream: active.stream)))
        let startingB = measuredB.starting(at: adjustment.trim.fitted(to: nextLength(next, nextSlot, nextStream)).start)
        guard let placed = choice.withPlaces(of: plan, a: endingA, b: startingB, measuredA: measuredA, measuredB: measuredB, edges: edges,
                                             rateA: active.tempo, rateB: adjustment.tempo.rate, taste: Self.taste(choice)) else { return nil }
        let (from, into) = (Self.flowID(a), Self.flowID(next))
        return { write(from, into, choice, placed) }
    }

    /// What is chosen for the pair, with the places that hold now. What was missed or put off before they changed doesn't count
    /// for them. `pausing`: only to show it.
    private func held(_ choice: TransitionChoice, _ edges: FlowEdges, now: TimeInterval, pausing: Bool = false) -> TransitionChoice {
        guard let pair = flowPlanFor else { return choice.fitted(edges, now: now) }
        let held = places.held(pair, choice, edges, now: now, need: 0.3 * active.pace, pausing: pausing)
        if !pausing, places.changed {
            flowEarliest = nil
            flowFallback.reset()
            flowRetries = 0
        }
        return held
    }

    /// The transition from the playing song into `next` as far as it can be known now, and whether it may start (the
    /// next song's beat known, or no time left to wait for it). Nil: nothing to show yet, or no time left at all.
    /// `choice`: with the places that hold now. `around`: what is known of the two songs around them, for `measurePlaces`.
    /// `isFallback`: nothing else could be planned than a short fade at the end.
    private func makeFlowPlan(into next: Track, nextSlot: Slot?, nextStream: PlayableStream?, choice: TransitionChoice, edges: FlowEdges,
                              now: TimeInterval, around: inout (a: FlowPlace, b: FlowPlace)?) -> (plan: FlowPlan, ready: Bool, isFallback: Bool)? {
        guard let a = active.track, !flowFallback.isOver else { return nil }
        let aEnd = edges.endA
        // By the recordings that are open: a download that came since may hold others.
        let audioA = FlowAnalyzer.key(for: a, stream: active.stream), audioB = FlowAnalyzer.key(for: next, stream: nextStream)
        var infoA: FlowInfo, waitsForA = false
        switch flowBeat(of: a, slot: active, stream: active.stream) {
        case .known(let info): infoA = info
        case .unmeasurable: infoA = FlowPlanner.unmeasured
        case .pending:
            // Still measuring this song: nothing to show yet; near its end, planned without its beat. A chosen place is known
            // already, and may be so early that the next song has to open now.
            guard aEnd - now <= 8 || choice.outAt != nil else { return nil }
            infoA = FlowPlanner.unmeasured
            waitsForA = choice.outAt != nil
        }
        // (At a place the words count without a beat too, as they did when it was chosen.)
        if choice.hasPlace, infoA.sung == nil { infoA.sung = Self.sung(a) }
        // A next song whose tap is still being attached counts as having it, unless the start is close (then it may
        // well come in without).
        let startIsFar = flowPlan.map { ($0.outStart - now) / active.pace > 4 } ?? true
        let effects = active.fx != nil
            && (nextSlot.map { $0.fx != nil || ($0.fxPending && startIsFar) }
                ?? nextStream.map { VocalReduction.canTap($0) && VocalReduction.shared.amount == 0 } ?? true)
        // Songs at a tempo of their own, or with a start and end of their own (none: as plain songs).
        let nextAdjustment = ownAdjustment(of: next, nextSlot), lengthB = nextLength(next, nextSlot, nextStream)
        let (rateA, rateB) = (active.pace, nextAdjustment.tempo.rate)
        let startB = nextAdjustment.trim.fitted(to: lengthB).start
        // (Before the songs are cut to where the listener set them to start and end: the beat at a place counts in them too.)
        let placeA = FlowAnalyzer.shared.at(infoA, audioID: audioA, place: choice.outAt.map { Double($0) / 1000 }, leaving: true,
                                            length: knownLength(active), stream: active.stream)
        // (Nor the end of a file that holds the song several times.)
        let endingA = placeA.info.ending(at: ownEnd(of: active) ?? LoopedUploads.shared.pass(of: audioA))
        // The next song where it starts without a beat to come in on (its own start; Skip Silence: its first sound).
        let plainIn = startB ?? (Self.style.skipSilence ? (nextSlot?.silence?.introSkip ?? 0) : 0)
        // (`infoB`: what is known of the next song, for a tempo picked for it.)
        let fallback = { (infoB: FlowInfo) in
            self.flowFallback.earliest(max(self.flowEarliest ?? 0, now + 0.3), isNextOpen: self.isOpen(nextSlot)).flatMap {
                FlowPlanner.fallbackFade(aEnd: aEnd, earliest: $0, inStart: choice.inAt.map { Double($0) / 1000 } ?? plainIn, rateA: rateA, rateB: rateB,
                                         choice: choice, a: endingA, b: infoB)
            }
        }
        // (Also the same song twice in the queue, which for all else is a next song like any other: `isItself`.)
        let repeating = RepeatTransition.isRepeat(a.id, next.id), taste = Self.taste(choice)
        let made = { (infoB: FlowInfo) in
            // Automatic varies its ways by the ones it played last (UX-03), not for a song that repeats.
            FlowPlanner.plan(a: endingA, b: infoB, aEnd: aEnd, choice: choice, effects: effects, earliest: choice.outAt == nil ? self.flowEarliest : nil,
                             rateA: rateA, rateB: rateB, recent: FlowVariety.shared.recent(for: choice, repeating: repeating),
                             taste: taste, recentBlends: FlowVariety.shared.blends(for: choice, repeating: repeating), edges: edges)
        }
        var infoB: FlowInfo
        let isMeasuredB: Bool, waitsForB: Bool
        switch flowBeat(of: next, slot: nextSlot, stream: nextStream) {
        case .known(let info): (infoB, isMeasuredB, waitsForB) = (info, true, false)
        case .unmeasurable: (infoB, isMeasuredB, waitsForB) = (FlowInfo(intro: nil, tail: nil, lead: plainIn, length: nil), false, false)
        // Where the transition leaves this song is known already: the next song only decides how it comes in.
        case .pending: (infoB, isMeasuredB, waitsForB) = (FlowInfo(intro: nil, tail: nil, lead: plainIn, length: nil), false, true)
        }
        if choice.hasPlace, infoB.sung == nil { infoB.sung = Self.sung(next) }
        let placeB = FlowAnalyzer.shared.at(infoB, audioID: audioB, place: choice.inAt.map { Double($0) / 1000 }, leaving: false, length: lengthB, stream: nextStream)
        let startingB = isMeasuredB ? placeB.info.starting(at: startB) : placeB.info
        // Its beat couldn't be met twice: a fade. (At a chosen place or not at all: `PlaceWatch`.)
        if flowRetries >= 2, choice.outAt == nil { return fallback(startingB).map { (plan: $0, ready: true, isFallback: true) } }
        if choice.hasPlace { around = (placeA, placeB) }
        let plan: FlowPlan?
        if repeating, isMeasuredB || choice.hasPlace {
            // Planned once, then the same each time round.
            let basis = RepeatPlan.Basis(song: audioA == audioB ? audioA : audioA + ">" + audioB, choice: choice, taste: taste, effects: effects, rate: rateA,
                                         start: startB, end: ownEnd(of: active), stretchA: placeA.stretch, stretchB: placeB.stretch)
            let isKnown = (choice.outAt == nil ? infoA.tail != nil : placeA.isSettled) && (choice.inAt == nil ? infoA.intro != nil : placeB.isSettled)
            plan = repeatPlan.plan(basis, info: infoA, aEnd: aEnd, isFirstTry: choice.outAt != nil || flowEarliest == nil && flowRetries == 0,
                                   isKnown: choice.hasPlace ? isKnown : nil) { made(startingB) }
        } else {
            plan = made(startingB)
        }
        let isFallback = plan == nil
        if !isFallback { flowFallback.isNotNeeded() }
        guard let plan = plan ?? fallback(startingB) else { return nil }
        // Too close to wait for a beat any longer: it goes ahead with what is known. At a chosen place the beat there counts, by
        // time without it.
        let isMeasured = !waitsForA && !waitsForB && placeA.isReady && placeB.isReady
        return (plan: plan, ready: isMeasured || (plan.outStart - now) / rateA <= 3.5, isFallback: isFallback)
    }

    /// The next song could begin now.
    private func isOpen(_ slot: Slot?) -> Bool {
        slot.map { $0.item?.status == .readyToPlay && $0.player.status == .readyToPlay } ?? false
    }

    /// The stream the next song waits with, or will be opened from. One that ran out meanwhile isn't opened any more.
    private func comingStream(of next: Track, in slot: Slot?) -> PlayableStream? {
        slot?.stream ?? preparedStream.flatMap { $0.trackID == next.id && !Self.isExpired($0.stream) ? $0.stream : nil }
    }

    /// Whether a transition planned like this is shown (`FlowFallback.isShown`). Its next song is on its way.
    private func isShown(_ made: (plan: FlowPlan, ready: Bool, isFallback: Bool), nextSlot: Slot?, now: TimeInterval) -> Bool {
        FlowFallback.isShown(startsIn: (made.plan.outStart - now) / active.pace, isNextComing: true, isNextOpen: isOpen(nextSlot), isFallback: made.isFallback)
    }

    /// Measures the beat around the chosen places where it isn't known, from the streams that are open: nothing is looked up for
    /// it. What the song's own measuring brings in a moment isn't measured twice.
    private func measurePlaces(_ around: (a: FlowPlace, b: FlowPlace), _ choice: TransitionChoice, from a: Track, into next: Track, nextSlot: Slot?, nextStream: PlayableStream?) {
        func comes(_ track: Track, _ slot: Slot?, _ stream: PlayableStream) -> Bool {
            if case .pending = flowBeat(of: track, slot: slot, stream: stream) { return true }
            return false
        }
        if let stream = active.stream, let outAt = choice.outAt,
           !(comes(a, active, stream) && (knownLength(active) ?? 0) - Double(outAt) / 1000 < FlowAnalyzer.tailPiece - 10) {
            measure(around.a, FlowAnalyzer.key(for: a, stream: stream), stream)
        }
        if let stream = nextStream, let inAt = choice.inAt, !(comes(next, nextSlot, stream) && inAt <= 20_000) {
            measure(around.b, FlowAnalyzer.key(for: next, stream: stream), stream)
        }

        func measure(_ place: FlowPlace, _ audioID: String, _ stream: PlayableStream) {
            guard !place.isSettled, let start = place.stretch, !FlowAnalyzer.shared.isMeasuringStretch(audioID, start: start) else { return }
            placeTasks.append(Task { [weak self] in
                await FlowAnalyzer.shared.stretch(audioID, stream: stream, start: start)
                // The next tick plans with it; in a pause none comes.
                if !Task.isCancelled { self?.flowChanged() }
            })
        }
    }

    /// The plan for the playing song is dropped (another next song, Flow off, a load, a skip): its mark goes too, and
    /// the next song, if the plan had put it at a later bar, goes back to its start (`uncue`).
    private func dropFlowPlan(uncue: Bool = true) {
        stopLead()
        for task in placeTasks { task.cancel() }
        placeTasks = []
        if uncue, flowPlan != nil || flowCuedAt != nil || standby?.cuedAt != nil { uncueStandby() }
        flowPlan = nil
        flowPlanFor = nil
        flowPlanFinal = false
        flowEarliest = nil
        flowFallback.reset()
        flowCuedAt = nil
        flowRetries = 0
        FlowMarker.shared.clear()
    }

    /// No transition for this pair now (nothing to plan, no time left, the next song not on its way): its mark goes
    /// and the next song goes back to its start. The pair, its missed starts and call-offs stay (planned again on the
    /// next tick, should that change).
    private func clearFlowPlanKeepingPair() {
        stopLead()
        if flowPlan != nil || flowCuedAt != nil || standby?.cuedAt != nil { uncueStandby() }
        flowPlan = nil
        flowPlanFinal = false
        flowCuedAt = nil
        FlowMarker.shared.clear()
    }

    /// The waiting next song back at its start (or first sound) when a plan that put it where the transition would
    /// bring it in (`cue`, often a minute ahead) goes away while it stays the next song (Flow switched off, or off for
    /// the playlist, the pair's transition removed, no time left): a crossfade or its own turn then begins it at its
    /// start, not at a bar in the middle.
    private func uncueStandby() {
        guard flowStarting == nil, let standby, standby.track != nil, standby.item != nil, standby.player.rate == 0 else { return }
        rewind(standby)
    }

    /// Plans the transition into the next song on every tick until it starts (so it follows what gets measured, a seek
    /// and the queue), marks it on the progress bar, and starts it on time: the next song is set to begin at an exact
    /// moment of the device clock, the one at which this song reaches the planned beat. A start that was missed moves
    /// to a later bar, or becomes a short fade over what is left.
    private func maybeStartFlow() {
        // One that runs plays to its end as it was planned, whatever is switched meanwhile (and stays marked).
        // So does a start on its way when Flow is turned off meanwhile: dropping its plan would take this song's part of it
        // out of the sound, and it would stay up after the next one came in.
        guard flowRunning == nil, flowStarting == nil else { return }
        guard Self.flowWanted else { return dropFlowPlan() }
        guard fading == nil else { return }
        guard let (a, next, choice) = flowPair() else { return dropFlowPlan() }
        guard !isLoading, !isRecovering, let aEnd = effectiveEnd(of: active) else { return }
        planFor(a, next)
        ensureFlowPrepared(active)
        let nextSlot = standby.flatMap { $0.track?.id == next.id ? $0 : nil }
        if let nextSlot { ensureFlowPrepared(nextSlot) }
        if let stream = comingStream(of: next, in: nextSlot) {
            measureAhead(next, stream: stream)
            if reresolveForFlow(next, stream: stream) { return }
        }
        let nextStream = comingStream(of: next, in: nextSlot)
        // Nothing of the next song is on its way (its stream couldn't be resolved, or its standby failed too often): no
        // transition can happen, so none is marked; it follows at the end.
        guard nextSlot != nil || nextStream != nil || prepareTask != nil else {
            if flowPlan != nil { diag("flow", "\(a.title) → \(incoming(next)): the next song isn't ready to blend in, no transition") }
            clearFlowPlanKeepingPair()
            return
        }
        let now = currentTime, edges = edges(a, next, nextSlot, nextStream, aEnd: aEnd)
        let held = held(choice, edges, now: now)
        var around: (a: FlowPlace, b: FlowPlace)?
        var made = makeFlowPlan(into: next, nextSlot: nextSlot, nextStream: nextStream, choice: held, edges: edges, now: now, around: &around)
        if let around { measurePlaces(around, held, from: a, into: next, nextSlot: nextSlot, nextStream: nextStream) }
        if let fade = made, fade.isFallback, fade.plan.outStart - now <= -FlowFallback.missedAfter {
            // Nothing is left after the short fade: the next song follows at the end.
            flowFallback.miss()
            diag("flow", String(format: "%@ → %@: the fade at %.2f s was missed (now %.2f s), no transition", a.title, incoming(next), fade.plan.outStart, now))
            return clearFlowPlanKeepingPair()
        }
        if let missed = made?.plan, missed.outStart - now <= -FlowFallback.missedAfter {
            // Missed (a seek past it, the next song measured or ready too late, a start called off): a later bar from
            // here, or a short fade over what is left, never a mark the song has already passed. A miss because the
            // next song wasn't ready to play goes straight to the fade at the end (a later bar would likely be missed
            // the same way, and the mark would hop along the bar); missed again for that, there is no transition.
            let nextReady = isOpen(nextSlot)
            if nextReady {
                flowEarliest = now + 1.5 * active.pace
            } else {
                flowRetries = max(flowRetries + 1, 2)
                flowEarliest = flowRetries > 2 ? aEnd : now + 1.5 * active.pace
            }
            made = makeFlowPlan(into: next, nextSlot: nextSlot, nextStream: nextStream, choice: held, edges: edges, now: now, around: &around)
            // Why, for the log: whether the next song was there to start.
            let why = nextSlot.map { s in
                nextReady ? "" : String(format: " (next song not ready: item %d, player %d, %@)", s.item?.status.rawValue ?? -1,
                                        s.player.status.rawValue, s.item?.isPlaybackLikelyToKeepUp == true ? "buffered" : "still buffering")
            } ?? " (next song not loaded yet)"
            diag("flow", String(format: "%@ → %@: the start at %.2f s was missed (now %.2f s)%@: %@", a.title, incoming(next), missed.outStart, now, why,
                                made.map { String(format: "%@ at %.2f s instead", $0.plan.way, $0.plan.outStart) } ?? "no time left, no transition"))
        }
        guard let chosen = made else {
            if flowPlan != nil { diag("flow", "\(a.title) → \(incoming(next)): no transition") }
            clearFlowPlanKeepingPair()
            return
        }
        guard isShown(chosen, nextSlot: nextSlot, now: now) else {
            if flowPlan != nil { diag("flow", "\(a.title) → \(incoming(next)): the next song isn't open yet, nothing is shown") }
            return clearFlowPlanKeepingPair()
        }
        let plan = chosen.plan, ready = chosen.ready
        take(plan, ready: ready, from: a, into: next, placed: held.hasPlace, choice: held, aEnd: edges.end(for: held), nextStream: nextStream)
        leadIn(plan, now: now)
        guard ready, wantsToPlay, let standby = nextSlot, standby.item?.status == .readyToPlay,
              standby.player.status == .readyToPlay else { return }
        cue(standby, at: plan.inStart)
        let lead = (plan.outStart - now) / active.pace
        guard lead <= 3 else { return }
        let settles = settle(held, plan, edges, from: a, into: next, nextSlot: standby, nextStream: nextStream)
        startFlow(flowLeads == plan.outStart ? plan : plan.leading(from: now), from: active, into: standby, next: next, settles: settles)
    }

    /// The two songs a transition is planned for now, and what is picked for them; nil: none goes from this song into the
    /// next.
    private func flowPair() -> (a: Track, next: Track, choice: TransitionChoice)? {
        guard Self.flowWanted, let a = active.track, let next = nextTrack,
              let choice = Self.transition(Self.flowID(a), Self.flowID(next)) else { return nil }
        // Same album: it runs on gapless, as the record was made, unless this song was given a transition or Flow is
        // on for the playlist (or album) itself.
        if Self.style.keepsTogether(a, next, inOrder: Self.albumInOrder(), repeating: isItself(next)),
           !Self.hasOwnTransition(Self.flowID(a), Self.flowID(next)), !Self.flowOnForContext() {
            if flowPlanFor != nil { diag("flow", "\(a.title) → \(incoming(next)): same album, gapless instead") }
            return nil
        }
        return (a, next, choice)
    }

    /// Another pair than the last one planned: nothing of that one's plan counts for it.
    private func planFor(_ a: Track, _ next: Track) {
        let pair = a.id + ">" + next.id
        guard flowPlanFor != pair else { return }
        dropFlowPlan()
        flowPlanFor = pair
    }

    /// The transition as it is planned now, marked where it lies.
    private func take(_ plan: FlowPlan, ready: Bool, from a: Track, into next: Track, placed: Bool, choice: TransitionChoice, aEnd: TimeInterval,
                      nextStream: PlayableStream?) {
        if flowPlan.map({ $0.way != plan.way || abs($0.outStart - plan.outStart) > 0.5 || abs($0.inStart - plan.inStart) > 0.01 }) ?? true
            || ready != flowPlanFinal {
            diag("flow", String(format: "%@ → %@: %@ at %.2f s, %d beats, tempo ×%.3f, in at %.2f s%@", a.title, incoming(next),
                                plan.way, plan.outStart, plan.beats, plan.rate, plan.inStart,
                                (placed ? ", at the chosen place" : "") + (ready ? "" : " (next song still being measured)")) + (plan.why.map { "; why: \($0)" } ?? ""))
            diag("flow", "planned " + FlowPlanner.trace(plan, aEnd: aEnd, a: FlowAnalyzer.shared.cached(a, stream: active.stream),
                                                        b: FlowAnalyzer.shared.cached(next, stream: nextStream), choice: choice))
        }
        // (A place moved by 10 ms is another one.)
        if let cued = flowCuedAt, abs(cued - plan.inStart) > (placed ? 0.001 : 0.01) { flowCuedAt = nil }
        flowPlaced = placed
        flowPlan = plan
        flowPlanFinal = ready
        flowPlanOwn = Self.isPairTransition(Self.flowID(a), Self.flowID(next))
        FlowMarker.shared.set(.of(plan, trackID: a.id, nextID: next.id, rateA: active.pace, isOwn: flowPlanOwn))
    }

    /// Something a plan rests on was changed (Flow, its version or settings, a transition kept for these songs; the next song,
    /// the place in this one, its tempo, start or end). While music plays the next tick plans with it. In a pause none
    /// comes, so what is shown is planned here: once, and nothing is started, measured or asked of a service for it.
    public func flowChanged() {
        guard !wantsToPlay, !inTime, flowRunning == nil, fading == nil, flowStarting == nil else { return }
        guard let (a, next, choice) = flowPair() else { return dropFlowPlan() }
        guard !isLoading, !isRecovering, let aEnd = effectiveEnd(of: active) else { return }
        planFor(a, next)
        let nextSlot = standby.flatMap { $0.track?.id == next.id ? $0 : nil }
        let nextStream = comingStream(of: next, in: nextSlot)
        guard nextSlot != nil || nextStream != nil || prepareTask != nil else { return clearFlowPlanKeepingPair() }
        let now = currentTime, edges = edges(a, next, nextSlot, nextStream, aEnd: aEnd)
        let held = held(choice, edges, now: now, pausing: true)
        var around: (a: FlowPlace, b: FlowPlace)?
        func make() -> (plan: FlowPlan, ready: Bool, isFallback: Bool)? {
            makeFlowPlan(into: next, nextSlot: nextSlot, nextStream: nextStream, choice: held, edges: edges, now: now, around: &around)
        }
        var made = make()
        if let passed = made, passed.plan.outStart - now <= -FlowFallback.missedAfter {
            if passed.isFallback {
                flowFallback.miss()
                return clearFlowPlanKeepingPair()
            }
            // The song waits past where it would begin: a later bar, as the first tick of Play will have it.
            flowEarliest = now + 1.5 * active.pace
            made = make()
        }
        guard let chosen = made, isShown(chosen, nextSlot: nextSlot, now: now) else { return clearFlowPlanKeepingPair() }
        take(chosen.plan, ready: chosen.ready, from: a, into: next, placed: held.hasPlace, choice: held, aEnd: edges.end(for: held), nextStream: nextStream)
    }

    /// A filter that closes over some beats before the next song comes in begins before the start does. It is given to
    /// the tap early: that works ahead of what is heard.
    private func leadIn(_ plan: FlowPlan, now: TimeInterval) {
        // (or the other Flow was picked meanwhile, which has no such filter)
        if let before = flowLeads, before != plan.outStart || plan.leadBeats == 0 { stopLead() }
        guard flowLeads == nil, plan.leadBeats > 0, let fx = active.fx,
              now >= plan.leadStart - 2 * active.pace, now <= plan.leadStart - 0.3 * active.pace else { return }
        flowLeads = plan.outStart
        fx.mix = { seconds in seconds < plan.outStart ? plan.before(seconds - plan.outStart) : .neutral }
    }

    private func stopLead() {
        guard flowLeads != nil else { return }
        flowLeads = nil
        letGoOfMix(flowPlan)
    }

    /// The playing song's mix let go of (its lead dropped, a start called off). What its tap has worked already stays: while
    /// the song is still mostly there in it (a filter closing, its volume not far down), it glides back to untouched from
    /// there (FRAGE-02). Worked again (`renewIfMixed`) only when it is further gone: the seek that does it leaves a gap.
    private func letGoOfMix(_ plan: FlowPlan?) {
        guard let fx = active.fx else { return }
        let reached = fx.reached
        if let mix = fx.mix, reached.isFinite, case let from = mix(reached), from.gain * from.body >= 0.5 {
            fx.settle(from: from)
            return
        }
        renewIfMixed(plan)
        fx.clear()
    }

    /// The most a song may be off its beat when a transition begins (s, as Windows).
    static let maxOffBeat = 0.15

    /// The playing song's tap has worked ahead with the start of a transition that won't come in it (quieter, or
    /// filtered): made anew where it is, with a seek in place while it plays, on Play when it is paused. Only then: the
    /// jump itself can be heard.
    private func renewIfMixed(_ plan: FlowPlan?) {
        guard let plan, let fx = active.fx, fx.mix != nil else { return }
        let begins = plan.leadBeats > 0 ? plan.leadStart : plan.outStart
        let heard = active.player.currentTime().seconds
        guard fx.reached > begins, heard.isFinite, heard < plan.outEnd else { return }
        if wantsToPlay, active.player.rate > 0 {
            active.player.seek(to: active.player.currentTime(), toleranceBefore: .zero, toleranceAfter: .zero)
        } else {
            active.staleSound = true
        }
    }

    /// Puts the waiting next song where the transition brings it in, well before the start, so the start only has to
    /// preroll it (a seek to a later bar there can take longer than the start's lead).
    private func cue(_ slot: Slot, at time: TimeInterval) {
        guard flowCuedAt == nil, slot.player.rate == 0 else { return }
        flowCuedAt = time
        let isThere = waits(slot, at: time)
        slot.cuedAt = time
        guard !isThere else { return }
        slot.player.seek(to: cueTime(time), toleranceBefore: .zero, toleranceAfter: .zero)
    }

    /// It is there, and not on its way to somewhere else.
    private func waits(_ slot: Slot, at time: TimeInterval) -> Bool {
        let t = slot.player.currentTime().seconds
        return !slot.isSeeking && t.isFinite && abs(t - time) < cueSlack && slot.cuedAt.map { abs($0 - time) < cueSlack } ?? true
    }

    /// How far off its bar the next song may wait (s), and where it is put: a place chosen in it is kept to the millisecond.
    private var cueSlack: TimeInterval { flowPlaced ? 0.001 : 0.02 }
    private func cueTime(_ seconds: TimeInterval) -> CMTime { flowPlaced ? CMTime(seconds: seconds, preferredTimescale: 48_000) : Self.cmTime(seconds) }

    /// The standby back at its song's start (or first sound), unless it already is: after a transition that didn't
    /// happen had put it where it would have come in.
    /// Starts the slot's song from its start (or first sound). When a transition had it waiting at a later bar, it plays
    /// only once it is back there: started at once, a moment of where it waited was heard, then nothing while its start
    /// loaded, then the song again.
    private func playFromStart(_ slot: Slot) {
        let start = introStart(of: slot)
        noteHeard(slot, at: start)
        slot.lastGoodTime = start
        let isAway = slot.isAway(from: start)
        slot.cuedAt = nil
        guard isAway else { return slot.player.play() }
        let item = slot.item
        put(slot, at: start) { [weak self] in
            guard let self, self.active === slot, slot.item === item, self.wantsToPlay, slot.player.rate == 0 else { return }
            slot.player.play()
        }
    }

    private func rewind(_ slot: Slot) {
        let start = introStart(of: slot)
        let isAway = slot.isAway(from: start)
        slot.cuedAt = nil
        guard isAway else { return }
        put(slot, at: start)
    }

    /// The next song as it waits, after a start that was called off: paused, at full volume, no effects, waiting for
    /// data as usual. (Where it waits is set again by the next plan's cue, or `rewind`/`load` when it takes over.)
    private func resetStandby(_ slot: Slot) {
        slot.player.pause()
        slot.player.automaticallyWaitsToMinimizeStalling = true
        slot.fade = 1
        let shaped = slot.fx?.mix != nil
        slot.fx?.clear()
        // What it has ready has the transition in it (quiet, filtered): made anew.
        if shaped { slot.player.seek(to: slot.player.currentTime(), toleranceBefore: .zero, toleranceAfter: .zero) }
        flowCuedAt = nil
        applyVolumes()
    }

    /// `settles`: once it is heard as planned.
    private func startFlow(_ plan: FlowPlan, from a: Slot, into b: Slot, next: Track, settles: (() -> Void)?) {
        flowStartGeneration += 1
        let generation = flowStartGeneration
        flowStarting = Task { [weak self] in
            guard let self else { return }
            b.fade = 0
            b.fx?.set(plan.fx(at: 0).b)
            let rateA = a.pace
            b.fx?.mix = { plan.atB($0, rateA: rateA) }
            // Both songs are listened to as they come out of their effects: where the two would leave a hole, the next one is
            // turned up a little (BUG-01).
            let listener = FlowListener(plan: plan, rateA: rateA, balance: plan.score == nil ? 1 : self.balance(a, b))
            b.fx?.hearing = FlowHearing(listener: listener, incoming: true)
            a.fx?.hearing = FlowHearing(listener: listener, incoming: false)
            // This song's part now, not once the next one is ready (FRAGE-02): its tap works ahead of what is heard, by more
            // than what is left of the lead when getting the next one ready takes long. What it had worked by then began
            // the transition untouched, then jumped to where it should have been: both at full volume for a moment, a step.
            a.fx?.mix = { plan.atA($0) }
            self.applyVolumes()
            b.player.automaticallyWaitsToMinimizeStalling = false
            let isThere = self.waits(b, at: plan.inStart)
            b.cuedAt = plan.inStart
            // With effects always: what it has ready from waiting there is still without them.
            if b.fx != nil || !isThere {
                await b.player.seek(to: self.cueTime(plan.inStart), toleranceBefore: .zero, toleranceAfter: .zero)
            }
            let prerolled = await b.player.preroll(atRate: Float(plan.rate))
            // Cancelled: `cancelFlowStart` already put everything back.
            guard !Task.isCancelled else { return }
            guard self.active === a, self.standby === b, self.wantsToPlay else {
                return self.abandonFlowStart(generation, b: b, why: "the songs changed while it got ready", retry: false)
            }
            // Ready to play is not enough: enough of it loaded to play on (as the tempo return asks), and its preroll not cut
            // short. Else it may stand still at its beat, after this song has begun to go: a hole, then two beats apart.
            guard prerolled || plan.style == .fade else {
                return self.abandonFlowStart(generation, b: b, why: "its preroll was cut short", retry: true)
            }
            while b.item?.isPlaybackLikelyToKeepUp != true, b.item?.isPlaybackBufferFull != true, plan.style != .fade {
                guard (plan.outStart - a.player.currentTime().seconds) / Double(max(0.1, a.player.rate)) > 0.3 else {
                    return self.abandonFlowStart(generation, b: b, why: "the next song wasn't loaded far enough in time", retry: true)
                }
                try? await Task.sleep(for: .milliseconds(30))
                guard !Task.isCancelled else { return }
                guard self.active === a, self.standby === b, self.wantsToPlay else {
                    return self.abandonFlowStart(generation, b: b, why: "the songs changed while it loaded", retry: false)
                }
            }
            // Where this song is on the device clock now, and so when it reaches the planned beat.
            let aRate = Double(max(0.1, a.player.rate))
            let hostNow = CMClockGetTime(CMClockGetHostTimeClock())
            let wait = (plan.outStart - a.player.currentTime().seconds) / aRate
            // Getting the next song ready took longer than the lead: a later bar rather than the next song off its beat.
            guard wait > 0.05 else {
                return self.abandonFlowStart(generation, b: b, why: String(format: "the next song was ready %.2f s too late%@", -wait,
                                                                          prerolled ? "" : " (its preroll was cut short)"), retry: true)
            }
            let hostStart = CMTimeAdd(hostNow, CMTime(seconds: wait, preferredTimescale: 1_000_000_000))
            // Its volume is in its sound already: nothing to wait for once it starts.
            if b.fx?.shapes(plan.inStart) == true {
                b.fade = 1
                self.applyVolumes()
            }
            // Prerolled where it comes in: started from there (an item time would seek again).
            b.player.setRate(Float(plan.rate), time: .invalid, atHostTime: hostStart)
            try? await Task.sleep(for: .seconds(wait), tolerance: .zero)
            guard !Task.isCancelled else { return }
            guard self.active === a, self.standby === b, self.wantsToPlay else {
                return self.abandonFlowStart(generation, b: b, why: "the songs changed while it waited", retry: false)
            }
            // The next song started by itself on the device clock. Checked against that clock, not against the wake-up
            // (which can come late): only this song stalling or jumping calls the start off.
            let elapsed = max(0, CMTimeGetSeconds(CMTimeSubtract(CMClockGetTime(CMClockGetHostTimeClock()), hostStart)))
            let drift = a.player.currentTime().seconds - (plan.outStart + elapsed * aRate)
            guard abs(drift) < Self.maxOffBeat || plan.style == .fade else {
                return self.abandonFlowStart(generation, b: b, why: String(format: "the playing song is %.2f s off its clock (a stall?)", drift),
                                             retry: true, plan: plan)
            }
            // As Windows: the next song has to be playing, and on its beat (it may have started late, or stood still).
            let offB = (b.player.currentTime().seconds - (plan.inStart + elapsed * plan.rate)) / plan.rate
            guard plan.style == .fade || b.player.rate > 0 && offB.isFinite && abs(offB) < Self.maxOffBeat else {
                return self.abandonFlowStart(generation, b: b, why: b.player.rate > 0 ? String(format: "the next song is %+.0f ms off its beat", offB * 1000)
                                             : "the next song isn't playing at its beat", retry: true, plan: plan)
            }
            if self.flowStartGeneration == generation { self.flowStarting = nil }
            self.beginFlow(plan, from: a, into: b, next: next, late: elapsed)
            settles?()
        }
    }

    /// A start that can't go ahead: the next song waits again, untouched (only while it is still the standby: a song
    /// that took over in the meantime plays on). `retry`: a later bar is planned on the next tick.
    private func abandonFlowStart(_ generation: Int, b: Slot, why: String, retry: Bool, plan: FlowPlan? = nil) {
        guard generation == flowStartGeneration else { return }
        flowStarting = nil
        flowStartGeneration += 1
        if standby === b { resetStandby(b) }
        flowLeads = nil
        letGoOfMix(plan ?? flowPlan)
        // At a chosen place or not at all: Flow's own ending follows, not a later bar.
        let passed = retry && places.pass(currentTime)
        if retry, !passed {
            flowEarliest = currentTime + 1.5 * active.pace
            flowRetries += 1
        }
        diag("flow", "start called off: \(why)\(retry && !passed ? ", planning a later bar" : "")")
    }

    /// The next song is playing: it is the current one now, the last one plays out under it.
    private func beginFlow(_ plan: FlowPlan, from a: Slot, into b: Slot, next: Track, late: TimeInterval) {
        b.player.automaticallyWaitsToMinimizeStalling = true
        active = b
        standby = nil
        fading = a
        flowRunning = plan
        (b.cuedAt, b.seeking) = (nil, nil)
        b.lastGoodTime = plan.inStart + late * plan.rate
        noteHeard(b, at: b.lastGoodTime)
        active.recoveries = 0
        let title = incoming(next)
        handOff(to: next, after: a.track)
        // Marked where it came in now, until it is over; also into its own start (Repeat One).
        if let old = a.track {
            var mark = FlowMark.of(plan, trackID: old.id, nextID: next.id, rateA: a.pace, isOwn: flowPlanOwn)
            mark.begun = true
            FlowMarker.shared.set(mark)
            // What Automatic played, for it to vary the next ones (UX-03); a song that repeats doesn't count.
            FlowVariety.shared.played(plan, from: old.id, into: next.id)
        }
        flowLeads = nil
        flowLastA = -1
        flowAStill = Date()
        if let fx = a.fx {
            diag("flow", String(format: "the effects work %.2f s ahead of what is heard; volume in the sound: last song %@, next %@",
                                fx.reached - a.player.currentTime().seconds, fx.shapes(a.player.currentTime().seconds) ? "yes" : "no",
                                b.fx?.shapes(b.player.currentTime().seconds) == true ? "yes" : "no"))
        }
        diag("flow", String(format: "began %@ into %@: last song at %.2f s (planned %.2f), next at %.2f s (planned %.2f), checked %.0f ms after",
                            plan.way, title, a.player.currentTime().seconds, plan.outStart, b.player.currentTime().seconds,
                            plan.inStart, late * 1000))
        flowStep()
        updateTimeObserver()
        fadeTimer = Timer.whileTouched(every: 1.0 / 60) { [weak self] in self?.flowStep() }
        emit(.finished)
    }

    private func flowStep() {
        guard let plan = flowRunning, let a = fading else { return finishFlow() }
        let aTime = a.player.currentTime().seconds
        // The last song stopped (its end came before the plan's, or it stalls): the transition is over.
        if abs(aTime - flowLastA) > 0.0005 {
            flowLastA = aTime
            flowAStill = Date()
        } else if Date().timeIntervalSince(flowAStill) > 0.6 {
            diag("flow", String(format: "the last song stopped at %.2f s during the transition: finishing it", aTime))
            return finishFlow()
        }
        let t = aTime - plan.outStart
        let fx = plan.fx(at: t)
        // Their volume is in their sound, by its place in the song (`FlowFXControl.mix`). The player's does it only where
        // that can't be: it stands still while the app is busy, as it is when the song changes, and was heard in steps.
        a.fade = a.fx?.shapes(aTime) == true ? 1 : fx.a.gain * fx.a.body
        active.fade = active.fx?.shapes(active.player.currentTime().seconds) == true ? 1 : fx.b.gain * fx.b.body
        a.fx?.set(fx.a)
        active.fx?.set(fx.b)
        applyVolumes()
        if t >= plan.length { finishFlow() }
    }

    /// The transition is over (or cut short by a pause, a seek or a skip): the last song stops, the new one plays
    /// untouched and goes back to its own tempo: at once when it was `cutShort` (what did that hides the step).
    private func finishFlow(cutShort: Bool = false) {
        fadeTimer?.invalidate()
        fadeTimer = nil
        guard let plan = flowRunning else { return }
        flowRunning = nil
        dropFlowPlan()
        if let old = fading {
            fading = nil
            old.clear()
            standby = old
        }
        active.fade = 1
        if cutShort, !wantsToPlay, active.fx?.mix != nil { active.staleSound = true }
        letGoOfIncoming(plan, cutShort: cutShort)
        applyVolumes()
        diag("flow", String(format: "transition done: volume %.2f, rate %.3f", active.player.volume, active.player.rate))
        watchSoundAfterFlow()
        if abs(plan.rate - active.tempo) <= 0.0005 {
            maybePreloadStandby()
        } else if cutShort {
            takeOwnTempo()
            maybePreloadStandby()
        } else {
            returnToOwnTempo(from: plan.rate)
        }
    }

    /// The new song's mix let go of. Over, it is untouched already; ended early (a pause, a seek, a skip, the last song
    /// stopping), it glides there within 80 ms from where its tap has worked, instead of jumping.
    private func letGoOfIncoming(_ plan: FlowPlan, cutShort: Bool) {
        guard let fx = active.fx else { return }
        let reached = fx.reached
        if let mix = fx.mix, reached.isFinite, case let from = mix(reached), from != .neutral {
            fx.settle(from: from, over: 0.08)
        } else {
            // Flow Experimental listens on for the two seconds after (`FlowListener.carries`).
            let hearing = cutShort || plan.score == nil ? nil : fx.hearing
            fx.clear()
            fx.hearing = hearing
        }
    }

    /// The new song goes from the tempo it came in at (`bent`) to its own. A new rate on the player that sounds can drop
    /// its sound for a moment: eased back in 16 steps, one a beat, the song was choppy for that long. So it is opened
    /// once more on the free player, at its own tempo and silent, set to be at the same place at an exact moment of the
    /// device clock, and the sound moves over there within a few hundredths of a second. When that can't be done (the end too
    /// near, a stream that isn't ready, a start that is off each time), it keeps the tempo it has (`keepTempo`), unless that is far
    /// from its own.
    private func returnToOwnTempo(from bent: Double) {
        tempoFailed = 0
        tryOwnTempo(from: bent)
    }

    /// How long until the song is left: at its end, or where the next transition begins (s by the clock).
    private var leftToPlay: TimeInterval {
        (flowPlan?.outStart ?? effectiveEnd(of: active)).map { ($0 - currentTime) / active.pace } ?? .infinity
    }

    private func tryOwnTempo(from bent: Double) {
        let slot = active
        let own = slot.tempo, isFar = TempoPatience.isFar(bent, own: own)
        guard wantsToPlay, !inTime, !isLoading, !isRecovering, let spare = standby, let item = slot.item, let track = slot.track,
              let stream = slot.stream, !Self.isExpired(stream), effectiveEnd(of: slot) != nil, leftToPlay > 20 else {
            return keepTempo("no time or no stream for a second player", tryAgain: false)
        }
        standby = nil
        tempoSlot = spare
        install(stream, for: track, into: spare, opened: item.asset)
        spare.fade = 0
        spare.player.automaticallyWaitsToMinimizeStalling = false
        applyVolumes()
        tempoReturn = Task { [weak self] in
            /// Still this song on this player, playing on.
            @MainActor func current() -> Bool {
                guard !Task.isCancelled, let self else { return false }
                return self.active === slot && self.tempoSlot === spare && slot.item === item && slot.player.rate > 0
                    && self.wantsToPlay && !self.isLoading && !self.isRecovering
            }
            @MainActor func waitUntil(_ seconds: TimeInterval, _ ready: @MainActor () -> Bool) async -> Bool {
                let limit = Date().addingTimeInterval(seconds)
                while !ready() {
                    guard current(), Date() < limit else { return false }
                    try? await Task.sleep(for: .milliseconds(30))
                }
                return current()
            }
            var why = "the second player wasn't ready"
            if await waitUntil(TempoPatience.opening(far: isFar), { spare.item?.status == .readyToPlay && spare.player.status == .readyToPlay }) {
                // With the taps the playing one has (the equalizer, Sound Check), so nothing changes in the sound.
                await spare.vocalTask?.value
                _ = await waitUntil(1.5) { (slot.fx == nil || spare.fx != nil) && (slot.tapGain == nil || spare.tapGain != nil) }
                spare.fx?.set(.neutral)
                // Where it starts has to be loaded first: each try leaves it more time.
                var late: [TimeInterval] = []
                for (attempt, lead) in TempoPatience.leads(far: isFar).enumerated() {
                    guard current() else { break }
                    guard attempt == 0 || (self?.leftToPlay ?? 0) > 40 else {
                        why = "the next song needs the player"
                        break
                    }
                    let start = await self?.meet(slot, spare, bent: bent, own: own, lead: lead, sooner: TempoPatience.sooner(after: late), current: current)
                    if let start, start.met {
                        why = "the song changed"
                        guard current(), let self else { break }
                        await self.moveSound(from: slot, to: spare, current: current)
                        guard current() else { break }
                        self.takeOver(spare, from: slot)
                        diag("flow", String(format: "back to the song's own tempo (×%.3f to ×%.3f) without a gap, %+.1f ms apart, try %d",
                                            bent, own, start.apart * 1000, attempt + 1))
                        return
                    }
                    spare.player.pause()
                    if let start { late.append(start.late) }
                    why = "the second player never met the first; late by" + late.map { String(format: " %+.1f", $0 * 1000) }.joined() + " ms"
                }
            }
            // Paused, moved, skipped: whoever called it off looked after the tempo.
            guard !Task.isCancelled, let self, self.tempoSlot === spare else { return }
            self.cancelTempoReturn(apply: false)
            self.keepTempo(why)
        }
    }

    /// Starts `spare` (at the song's own tempo) so that it is where `slot` is `lead` seconds from now, told to start by `sooner` before
    /// that (a little beside it at tempos far apart: `TempoPatience.beside`). How far apart they are once both play (s), how late
    /// it was (as if it hadn't been told sooner), and whether they are together; nil: not ready in time.
    private func meet(_ slot: Slot, _ spare: Slot, bent: Double, own: Double, lead: TimeInterval, sooner: TimeInterval,
                      current: @MainActor () -> Bool) async -> (apart: TimeInterval, late: TimeInterval, met: Bool)? {
        let place = slot.player.currentTime().seconds + lead * bent
        guard place.isFinite else { return nil }
        let beside = TempoPatience.beside(bent, own: own)
        await spare.player.seek(to: CMTime(seconds: max(0, place + beside), preferredTimescale: 48_000), toleranceBefore: .zero, toleranceAfter: .zero)
        guard current() else { return nil }
        _ = await spare.player.preroll(atRate: Float(own))
        guard current() else { return nil }
        func left() -> TimeInterval { (place - slot.player.currentTime().seconds) / bent }
        // Enough of it loaded to play on.
        while spare.item?.isPlaybackLikelyToKeepUp != true, spare.item?.isPlaybackBufferFull != true {
            guard left() > 0.15 else { return nil }
            try? await Task.sleep(for: .milliseconds(30))
            guard current() else { return nil }
        }
        let hostNow = CMClockGetTime(CMClockGetHostTimeClock())
        let wait = left()
        // (Longer than asked for: the song went back meanwhile.)
        guard wait - sooner > 0.05, wait < lead + 0.5 else { return nil }
        let start = CMTimeAdd(hostNow, CMTime(seconds: wait, preferredTimescale: 1_000_000_000))
        // Prerolled where it starts (an item time would seek again).
        spare.player.setRate(Float(own), time: .invalid, atHostTime: CMTimeSubtract(start, CMTime(seconds: sooner, preferredTimescale: 1_000_000_000)))
        try? await Task.sleep(for: .seconds(wait + 0.03), tolerance: .zero)
        guard current() else { return nil }
        let since = CMTimeGetSeconds(CMTimeSubtract(CMClockGetTime(CMClockGetHostTimeClock()), start))
        let apart = spare.player.currentTime().seconds - slot.player.currentTime().seconds
        // It gains (or loses) the difference of the tempos since it started.
        // Within 5 ms of where it should be: further apart, a kick sounds twice while the sound moves over.
        guard spare.player.rate > 0, apart.isFinite else { return nil }
        let off = apart - beside - (own - bent) * since
        return (apart, sooner - off / own, abs(off) < 0.005 && abs(apart) < 0.03)
    }

    private func moveSound(from slot: Slot, to spare: Slot, current: @MainActor () -> Bool) async {
        let length = 0.08
        let began = Date()
        while current() {
            let p = min(1, Date().timeIntervalSince(began) / length)
            // The same sound on both: between a straight line (exactly alike) and equal power (not alike at all).
            spare.fade = Float(pow(p, 0.8))
            slot.fade = Float(pow(1 - p, 0.8))
            applyVolumes()
            if p >= 1 { return }
            try? await Task.sleep(for: .milliseconds(8), tolerance: .zero)
        }
    }

    /// The player at the song's own tempo is the one that plays from here on; the other waits for the next song.
    private func takeOver(_ spare: Slot, from old: Slot) {
        tempoReturn = nil
        tempoSlot = nil
        active = spare
        spare.fade = 1
        spare.recoveries = old.recoveries
        spare.lastGoodTime = old.lastGoodTime
        spare.jumps = old.jumps
        if let heard = old.heard { spare.heard = heard }
        spare.pastOwnEnd = old.pastOwnEnd
        applyOwnEnd(to: spare)
        spare.player.automaticallyWaitsToMinimizeStalling = true
        old.clear()
        standby = old
        applyVolumes()
        updateTimeObserver()
        emitCurrentState()
        watchSoundAfterFlow()
        maybePreloadStandby()
    }

    /// The song stays at the tempo it came in at, until another try (`TempoPatience`), or a pause, a seek or the next song
    /// hides the change. What is planned and shown meanwhile goes by the tempo it has (`Slot.pace`, `heardRate`). Far from its own
    /// it doesn't: a moment's gap is heard less than a song that runs wrong.
    private func keepTempo(_ why: String, tryAgain: Bool = true) {
        let isFar = heardRate.map { TempoPatience.isFar($0, own: active.tempo) } ?? false
        guard wantsToPlay, !inTime, !isFar else {
            if isFar, wantsToPlay { diag("flow", "not back to the song's own tempo without a gap (\(why)): it takes it at once") }
            takeOwnTempo()
            return maybePreloadStandby()
        }
        let slot = active, item = slot.item
        slot.keepsBend = true
        if tryAgain { tempoFailed += 1 }
        let wait = tryAgain ? TempoPatience.again(after: tempoFailed, left: leftToPlay) : nil
        diag("flow", String(format: "not back to the song's own tempo yet (%@): it keeps ×%.3f, %@", why, slot.pace,
                            wait.map { String(format: "another try in %.0f s", $0) } ?? "until a pause, a seek or the next song"))
        guard let wait else { return maybePreloadStandby() }
        tempoAgain = Task { [weak self] in
            try? await Task.sleep(for: .seconds(wait))
            guard !Task.isCancelled, let self else { return }
            self.tempoAgain = nil
            guard self.active === slot, slot.item === item, slot.keepsBend, self.heardRate != nil, self.fading == nil else {
                return self.maybePreloadStandby()
            }
            self.tryOwnTempo(from: slot.pace)
        }
    }

    /// The playing song at its own tempo, at once: where a seek hides the step. A pause does too, but only once the song
    /// stands (it may fade out first): Play starts it at its own.
    private func takeOwnTempo() {
        guard flowRunning == nil, active.player.rate > 0 else { return }
        active.keepsBend = !wantsToPlay
        let own = Float(active.tempo)
        if wantsToPlay, active.player.rate != own { active.player.rate = own }
    }

    /// The second player is given up and is the free one again, and no other try follows. `apply`: the song takes its own
    /// tempo (`takeOwnTempo`).
    private func cancelTempoReturn(apply: Bool) {
        tempoAgain?.cancel()
        tempoAgain = nil
        if let spare = tempoSlot {
            tempoReturn?.cancel()
            tempoReturn = nil
            tempoSlot = nil
            spare.clear()
            if standby == nil, fading == nil { standby = spare }
            active.fade = 1
            applyVolumes()
        }
        if apply { takeOwnTempo() }
    }

    /// After a transition the new song has been seen to keep its clock running with no sound at all. For 20 s: a
    /// volume left down is put back; when the effects tap stops getting audio while the song plays, the song is
    /// nudged with a seek in place, then, if that doesn't bring it back, loaded again where it is.
    private func watchSoundAfterFlow() {
        soundWatch?.cancel()
        let slot = active
        let control = slot.fx
        soundWatch = Task { [weak self] in
            var last = control?.renderedFrames ?? 0
            var quiet = 0.0
            var nudged = false
            for _ in 0..<40 {
                try? await Task.sleep(for: .milliseconds(500))
                guard !Task.isCancelled, let self, self.active === slot, self.fading == nil, !self.isLoading, !self.isRecovering else { return }
                let playing = slot.player.timeControlStatus == .playing && slot.player.rate > 0
                // (While the sound moves to the second player, its volume is down on purpose.)
                if playing, slot.fade < 1, self.tempoSlot == nil {
                    diag("flow", "the new song was left at volume \(slot.fade) after the transition, back to full")
                    slot.fade = 1
                    self.applyVolumes()
                }
                guard let control, slot.fx === control else { continue }
                let now = control.renderedFrames
                if !playing || now != last { quiet = 0; last = now; continue }
                quiet += 0.5
                guard quiet >= 1.5 else { continue }
                quiet = 0
                if !nudged {
                    nudged = true
                    diag("flow", String(format: "no sound after the transition (volume %.2f, rate %.3f): seeking in place", slot.player.volume, slot.player.rate))
                    await slot.player.seek(to: slot.player.currentTime(), toleranceBefore: .zero, toleranceAfter: .zero)
                    last = control.renderedFrames
                } else {
                    diag("flow", "still no sound after the transition: loading the song again")
                    self.recover(reason: "No sound after the Flow transition", countsAsFailure: false)
                    return
                }
            }
        }
    }

    /// A planned start that hasn't begun is called off (the next song waits again, untouched); a tempo on its way back
    /// goes straight to the song's own.
    private func cancelFlowStart(keepingTempoReturn: Bool = false) {
        if let flowStarting {
            flowStarting.cancel()
            self.flowStarting = nil
            flowStartGeneration += 1
            if let standby { resetStandby(standby) }
            // The playing song plays on as it was: it must not fade out where that transition would have been.
            flowLeads = nil
            renewIfMixed(flowPlan)
            active.fx?.clear()
        } else if flowLeads != nil {
            stopLead()
        }
        if !keepingTempoReturn { cancelTempoReturn(apply: true) }
    }

    // MARK: A song's own tempo, start and end (`SongAdjustingEngine`)
    //
    // Without any (`SongAdjustment.none`) nothing here does anything: the rate is 1 and songs start and end as ever.

    private func knownLength(_ slot: Slot) -> TimeInterval? { duration(of: slot) ?? slot.stream?.duration ?? slot.track?.duration }

    private func ownStart(of slot: Slot) -> TimeInterval? { slot.adjustment.trim.fitted(to: knownLength(slot)).start }

    private func ownEnd(of slot: Slot) -> TimeInterval? {
        slot.pastOwnEnd ? nil : slot.adjustment.trim.fitted(to: knownLength(slot)).end
    }

    /// The slot's song at its own tempo, its pitch kept or following: what `play()` starts it at, and at once while it
    /// plays (unless a transition has it bent: it goes back to this).
    private func applyTempo(to slot: Slot) {
        let tempo = slot.adjustment.tempo
        let rate = Float(tempo.rate)
        if slot.player.defaultRate != rate || !tempo.isNormal {
            slot.player.defaultRate = rate
            let algorithm: AVAudioTimePitchAlgorithm = tempo.keepPitch || tempo.isNormal ? .spectral : .varispeed
            if let item = slot.item, item.audioTimePitchAlgorithm != algorithm { item.audioTimePitchAlgorithm = algorithm }
        }
        guard slot === active, flowRunning == nil else { return }
        slot.keepsBend = false
        if slot.player.rate > 0, slot.player.rate != rate { slot.player.rate = rate }
    }

    /// The item ends where the listener set it, as with a quiet ending (`setSilence`); without one, where it did before.
    private func applyOwnEnd(to slot: Slot) {
        guard let item = slot.item else { return }
        if let end = ownEnd(of: slot) {
            slot.endsAtOwn = true
            item.forwardPlaybackEndTime = Self.cmTime(end)
        } else if slot.endsAtOwn {
            slot.endsAtOwn = false
            item.forwardPlaybackEndTime = .invalid
            if let info = slot.silence { setSilence(info, slot: slot, item: item, late: false) }
            clampEnd(of: slot)
        }
    }

    /// The listener went to `seconds`: past the song's own end it plays on.
    private func noteOwnEnd(_ slot: Slot, at seconds: TimeInterval) {
        slot.pastOwnEnd = false
        if let end = ownEnd(of: slot) { slot.pastOwnEnd = seconds >= end - 0.5 }
        applyOwnEnd(to: slot)
    }

    public func adjustmentsChanged() {
        for slot in [active, standby].compactMap({ $0 }) {
            guard let track = slot.track else { continue }
            let new = adjustment?(track) ?? .none
            guard new != slot.adjustment else { continue }
            // A transition that waits for its beat is planned anew. A tempo on its way back gives way to another one, not to
            // another start or end.
            let hasNewTempo = new.tempo != slot.adjustment.tempo
            cancelFlowStart(keepingTempoReturn: slot !== active || !hasNewTempo)
            flowFallback.reset()
            slot.adjustment = new
            if slot === active { tempoSlot?.adjustment = new }
            if hasNewTempo { applyTempo(to: slot) }
            if slot === active {
                noteOwnEnd(slot, at: currentTime)
            } else {
                applyOwnEnd(to: slot)
                flowCuedAt = nil
                rewind(slot)
            }
        }
        flowChanged()
    }

    // MARK: Soft Next

    /// `keepsNextReady`: once the song playing now has played for 5 seconds.
    private var wantsNextReadyNow: Bool {
        guard keepsNextReady, wantsToPlay, let item = active.item else { return false }
        if settling?.item != ObjectIdentifier(item) { settling = (ObjectIdentifier(item), Date()) }
        return settling.map { Date().timeIntervalSince($0.since) >= 5 } ?? false
    }

    public func blend(into next: Track, over seconds: TimeInterval) -> Bool {
        guard seconds > 0, nextTrack?.id == next.id, fading == nil, flowRunning == nil, wantsToPlay, !isLoading, !isRecovering,
              let standby, standby.track?.id == next.id, standby.isUsable, standby.item?.status == .readyToPlay,
              !Self.isExpired(standby.stream), active.player.timeControlStatus == .playing else { return false }
        cancelFlowStart(keepingTempoReturn: true)
        pauseRamp?.cancel()
        // Flow joins these two songs, and its effects reach both: as a DJ's, through a filter.
        let filters = active.fx != nil && standby.fx != nil
            && active.track.flatMap { Self.transition(Self.flowID($0), Self.flowID(next)) } != nil
        diag("player", "soft next: \(active.track?.title ?? "") into \(next.title)\(filters ? ", through a filter" : "")")
        // Nothing of a planned transition stays on it (`crossfade` puts it back at its start).
        standby.fx?.set(filters ? TransitionMix.softNext(at: 0).b : .neutral)
        standby.player.automaticallyWaitsToMinimizeStalling = true
        dropFlowPlan(uncue: false)
        crossfade(to: standby, next: next, over: seconds, filters: filters, waits: true)
        fadeWaitsFrom = introStart(of: active)
        return true
    }

    // MARK: Failure recovery

    /// `connection`: the connection failed, not the song (`failedForConnection`).
    private func itemFailed(_ slot: Slot, message: String, connection: Bool = false) {
        var (message, connection) = (message, connection)
        if let file = slot.stream, file.isOwnFile {
            // The system's words may name the file, and say less than whether it is still there.
            diag("player", "\(slot.track?.id ?? "?"): its file failed (\(circumstances(slot)))")
            message = OwnFileStreams.failure(of: file.url).localizedDescription
            connection = false
        }
        // A kept file that doesn't play goes: the song streams again.
        if let track = slot.track, let url = slot.stream?.url, PlayedSongs.shared.drop(track, url) {
            diag("player", "\(track.title): its kept file didn't play and is gone (\(message))")
        }
        if slot === standby {
            // The prepared item went bad (expired or revoked while waiting): resolved again, without the cached URL
            // (which would fail the same way and, handed over at the end, skip the song). Once: a fresh file URL that
            // fails too is tried as HLS, and after that the song is left to load at its turn.
            let failed = slot.stream
            cancelFlowStart(keepingTempoReturn: true)
            slot.clear()
            preparedStream = nil
            if let next = nextTrack {
                let count = (standbyFailures?.id == next.id ? standbyFailures?.count ?? 0 : 0) + 1
                let wasLocal = failed?.url.isFileURL ?? false
                let wasFileURL = failed.map { !$0.url.isFileURL && VocalReduction.canTap($0) } ?? false
                if count == 1 {
                    diag("player", "the next song's stream failed while waiting (\(message)): resolving it again")
                    refreshNext = (next.id, !wasLocal)
                } else if count == 2, wasFileURL {
                    diag("player", "the next song's fresh file URL failed too (\(message)): preparing it as HLS")
                    if hlsOnly.count > 200 { hlsOnly.removeAll() }
                    hlsOnly.insert(next.id)
                } else {
                    // `nextTrack` stays: at the end the controller loads it (and a recovery deals with it there).
                    diag("player", "the next song's stream failed again (\(message)): it loads when its turn comes")
                    standbyFailures = (next.id, count, true)
                    return nextCantOpen(next, connection ? ProviderError.network(message) : StreamDidNotOpen(message: message))
                }
                standbyFailures = (next.id, count, false)
                nextTrack = nil
                prepareNext(next, repeating: nextRepeats)
            }
            return
        }
        // (The last song is over, nobody stopped the new one: it goes back to its own tempo unheard.)
        if slot === fading { flowRunning != nil ? finishFlow() : finishFade(); return }
        guard slot === active else { return }
        if isLoading { failureDuringLoad = (message, connection); return }
        recover(reason: message, connection: connection)
    }

    /// Re-resolve the current track and resume at the last good position.
    /// `again`: opened once more from this stream, instead of asking for another one.
    private func recover(reason: String, connection: Bool = false, countsAsFailure: Bool = true, again: PlayableStream? = nil) {
        guard !isRecovering, let track = active.track else { return }
        let ownFile = active.stream.flatMap { $0.isOwnFile ? $0.url : nil }
        if countsAsFailure {
            // One of the listener's files is opened once more, then that is it: there is no other one to ask for.
            guard active.recoveries < (ownFile == nil ? maxRecoveryAttempts : 1) else {
                return fail(ownFile.map { OwnFileStreams.failure(of: $0).localizedDescription } ?? reason, connection: connection && ownFile == nil)
            }
            active.recoveries += 1
        }
        recoveryCount += 1
        cancelStallWatch()
        // A transition getting ready waits for the song to play again (and is planned anew then).
        cancelFlowStart()
        let generation = loadGeneration
        let recoveries = active.recoveries
        // The service's file URL failed again after a recovery already fetched a fresh one (a format it keeps refusing,
        // the range request of a seek refused): HLS from here on. Flow plans the song without its beat then, which is
        // better than skipping it after the last attempt.
        let failedFileURL = active.stream.map { !$0.url.isFileURL && VocalReduction.canTap($0) } ?? false
        let hls = countsAsFailure && failedFileURL && recoveries >= 2
        if hls {
            if hlsOnly.count > 200 { hlsOnly.removeAll() }
            hlsOnly.insert(track.id)
        }
        isRecovering = true
        hasFailed = false
        active.player.pause()
        updateTimeObserver()
        emit(.state(.buffering))

        recoveryTask = Task { [weak self] in
            guard let self else { return }
            do {
                // Force a fresh lookup: a resolver cache would hand back the URL that just failed. (Going to HLS, what
                // failed was the file URL: a cached rendition, or a file downloaded meanwhile, is fine.)
                let stream: PlayableStream
                if let again { stream = again } else {
                    stream = try await self.resolve(track, forceRefresh: !hls, allowLocal: hls, hls: hls)
                }
                guard generation == self.loadGeneration, !Task.isCancelled else { return }
                diag("player", "\(track.title): recovering (attempt \(recoveries)) from "
                     + (stream.isOwnFile ? "the listener's file" : stream.isLocal ? "the downloaded file" : VocalReduction.canTap(stream) ? "a fresh file URL" : "HLS"))
                self.install(stream, for: track, into: self.active)
                self.active.recoveries = recoveries
                // Read it now, not before the resolve: a seek during recovery wins.
                let position = max(0, self.active.lastGoodTime)
                if position > 0 {
                    await self.active.player.seek(to: Self.cmTime(position), toleranceBefore: .zero, toleranceAfter: .zero)
                    guard generation == self.loadGeneration, !Task.isCancelled else { return }
                }
                self.isRecovering = false
                self.noteHeard(self.active, at: max(0, self.active.lastGoodTime))
                if self.wantsToPlay {
                    self.active.player.play()
                    self.emitCurrentState()
                } else {
                    self.emit(.state(.paused))
                }
            } catch {
                guard generation == self.loadGeneration, !Task.isCancelled else { return }
                self.isRecovering = false
                let message = error.localizedDescription
                self.fail(message, connection: ConnectionErrors.isConnection(error) || ConnectionErrors.explains(message))
            }
        }
    }

    private func fail(_ message: String, connection: Bool) {
        cancelFlowStart()
        hasFailed = true
        failedForConnection = connection
        wantsToPlay = false
        cancelStallWatch()
        active.player.pause()
        updateTimeObserver()
        emit(.state(.failed))
        emit(.failed(message))
    }

    private func startStallWatch() {
        guard stallTask == nil, wantsToPlay else { return }
        let generation = loadGeneration
        let timeout = stallTimeout
        stallTask = Task { [weak self] in
            try? await Task.sleep(for: .seconds(timeout))
            guard let self, !Task.isCancelled, generation == self.loadGeneration else { return }
            self.stallTask = nil
            guard self.wantsToPlay, self.active.player.timeControlStatus == .waitingToPlayAtSpecifiedRate else { return }
            // Waiting at the very end is a song that's over, not a stall: re-loading it would only wait again.
            if self.isNearEnd(self.active) { return self.itemEnded(self.active) }
            // There is a network, but next to nothing comes through it.
            self.recover(reason: "Playback stalled", connection: true)
        }
    }

    private func cancelStallWatch() {
        stallTask?.cancel()
        stallTask = nil
    }

    // MARK: Media services reset

    /// After the media server restarted (`AVAudioSession.mediaServicesWereResetNotification` on iOS) every AVPlayer
    /// and item is dead. Builds fresh players and puts the current track back at its last good position, playing
    /// when `playing` is true and paused otherwise. A load in flight finishes into the new player.
    func rebuildPlayers(playing: Bool) {
        let track = active.track
        let stream = active.stream
        let position = max(0, active.lastGoodTime)
        let recoveries = active.recoveries

        // Nothing from the old players may call back.
        recoveryTask?.cancel()
        recoveryTask = nil
        isRecovering = false
        cancelStallWatch()
        fadeTimer?.invalidate()
        fadeTimer = nil
        // Nor anything of Flow: a start getting ready, a transition running, its tempo on the way back.
        flowStarting?.cancel()
        flowStarting = nil
        flowStartGeneration += 1
        flowRunning = nil
        tempoReturn?.cancel()
        tempoReturn = nil
        tempoAgain?.cancel()
        tempoAgain = nil
        soundWatch?.cancel()
        // (The old players aren't touched: the standby is rebuilt from its start anyway.)
        dropFlowPlan(uncue: false)
        if let timeObserver, let timeObserverPlayer { timeObserverPlayer.removeTimeObserver(timeObserver) }
        timeObserver = nil
        timeObserverPlayer = nil
        for slot in slots {
            slot.detachItemObservers()
            slot.timeControlObservation?.invalidate()
            slot.timeControlObservation = nil
        }
        active = Slot()
        let freshStandby = Slot()
        standby = freshStandby
        fading = nil
        tempoSlot = nil
        handedOffTrackID = nil
        observeTimeControl(of: active)
        observeTimeControl(of: freshStandby)
        mediaResetCount += 1

        guard let track, !hasFailed else { return }
        active.track = track
        active.stream = stream
        active.lastGoodTime = position
        active.recoveries = recoveries
        if isLoading {
            // `load` installs into `active` after it resolves; if it already installed into the dead player, this
            // makes it re-resolve into the new one when it finishes.
            failureDuringLoad = ("Media services were reset", false)
            return
        }
        wantsToPlay = playing
        guard let stream, !Self.isExpired(stream) else {
            recover(reason: "Media services were reset", countsAsFailure: false)
            return
        }
        install(stream, for: track, into: active)
        active.recoveries = recoveries
        active.lastGoodTime = position
        let generation = loadGeneration
        isRecovering = true
        recoveryTask = Task { [weak self] in
            guard let self else { return }
            if position > 0 {
                await self.active.player.seek(to: Self.cmTime(position), toleranceBefore: .zero, toleranceAfter: .zero)
                guard generation == self.loadGeneration, !Task.isCancelled else { return }
            }
            self.isRecovering = false
            self.noteHeard(self.active, at: position)
            if self.wantsToPlay {
                self.active.player.play()
                self.emitCurrentState()
            } else {
                self.emit(.state(.paused))
            }
        }
    }

    // MARK: A song that only jumped to its end

    private func noteHeard(_ slot: Slot, at seconds: TimeInterval) {
        guard seconds.isFinite else { return }
        slot.heard = EndJump.Place(position: seconds, date: Date())
    }

    /// The playing song stands at its end, but can't have played there: it isn't over. Opened again where it was last
    /// heard, first from the stream it has, then from a fresh one (what is on the device may be what can't be read);
    /// after that its end counts. True when that is under way.
    private func undoJump(of slot: Slot, at t: TimeInterval) -> Bool {
        // (In sync the group says where the song is.)
        guard !inTime, slot === active, let last = slot.heard,
              EndJump.jumped(from: last, to: t, end: effectiveEnd(of: slot), now: Date(),
                             rate: max(slot.tempo, Double(slot.player.rate)) * 1.1) else { return false }
        // The old item's end, told late.
        if isRecovering { return true }
        let what = String(format: "%@: jumped from %.1f s to its end at %.1f s after %.1f s", slot.track?.title ?? "?", last.position, t,
                          Date().timeIntervalSince(last.date))
        guard slot.jumps < EndJump.tries else {
            diag("player", "\(what) (\(circumstances(slot))): opened again \(slot.jumps) times already, moving on")
            return false
        }
        slot.jumps += 1
        diag("player", "\(what) (\(circumstances(slot))): opening it again there, try \(slot.jumps)")
        endWatchTask?.cancel()
        endWatchTask = nil
        finishFade()
        slot.lastGoodTime = last.position
        // The player had paused by itself just before: nobody asked for silence.
        if pausedItself, !pausing { wantsToPlay = true }
        let fresh = EndJump.needsFreshStream(jumps: slot.jumps)
        if fresh, let track = slot.track, let url = slot.stream?.url, PlayedSongs.shared.drop(track, url) {
            diag("player", "\(track.title): its kept file jumped to its end again and is gone")
        }
        recover(reason: "Jumped to its end", countsAsFailure: false, again: fresh || Self.isExpired(slot.stream) ? nil : slot.stream)
        return true
    }

    /// What the log needs to tell why AVPlayer did that.
    private func circumstances(_ slot: Slot) -> String {
        var facts = [slot.stream?.url.isFileURL == true ? "file" : "stream"]
        if let item = slot.item {
            let loaded = item.loadedTimeRanges.map(\.timeRangeValue).map { String(format: "%.0f-%.0f", $0.start.seconds, $0.end.seconds) }
            facts.append("loaded \(loaded.isEmpty ? "nothing" : loaded.joined(separator: ","))")
            facts.append(String(format: "ends at %.1f", item.forwardPlaybackEndTime.seconds))
            if let error = item.error { facts.append("error \((error as NSError).domain) \((error as NSError).code)") }
            if let last = item.errorLog()?.events.last { facts.append("log \(last.errorStatusCode)") }
        }
        #if os(iOS)
        facts.append(UIApplication.shared.applicationState == .background ? "background" : "in front")
        if !UIApplication.shared.isProtectedDataAvailable { facts.append("iPhone locked") }
        #endif
        return facts.joined(separator: ", ")
    }

    // MARK: Time

    /// Attach the periodic observer only while the active player is running. Paused means zero wakeups.
    private func updateTimeObserver() {
        let wanted: AVPlayer? = active.player.timeControlStatus == .paused ? nil : active.player
        if wanted === timeObserverPlayer, (wanted == nil) == (timeObserver == nil) { return }
        if let timeObserver, let timeObserverPlayer { timeObserverPlayer.removeTimeObserver(timeObserver) }
        timeObserver = nil
        timeObserverPlayer = nil
        guard let wanted else { return }
        timeObserverPlayer = wanted
        timeObserver = wanted.addPeriodicTimeObserver(forInterval: Self.cmTime(timeInterval), queue: .main) { [weak self] _ in
            MainActor.assumeIsolated { self?.tick() }
        }
    }

    private func tick() {
        guard !isLoading, !isRecovering else { return }
        let t = currentTime
        // It plays, and nobody is pausing it: then it is meant to. (AVPlayer reports a pause of a moment, which counted as
        // one from outside: the transition into the next song then never started.)
        if !wantsToPlay, !pausing, !inTime, !hasFailed, active.player.rate > 0, active.player.timeControlStatus == .playing {
            diag("player", String(format: "plays on after a pause from outside, at %.1f s", t))
            wantsToPlay = true
            // That pause ended the transition it was in, when no rate could be set: not on at the transition's tempo.
            if let bent = heardRate, flowRunning == nil { returnToOwnTempo(from: bent) }
        }
        if !active.isSeeking {
            if undoJump(of: active, at: t) { return }
            noteHeard(active, at: t)
            if active.item?.status == .readyToPlay, t > 0 { active.lastGoodTime = t }
        }
        // (The player calls this for every jump, start and stop too, before a seek has landed: `currentTime`. The old place sent
        // the lyrics and the progress back once more.)
        emit(.time(current: t, duration: duration))
        maybePreloadStandby()
        // The next song starts with the other devices. And none is begun or counted as missed before a seek has landed: the
        // start is timed by the player's own place.
        guard !inTime, !active.isSeeking else { return }
        maybeStartFlow()
        maybeStartCrossfade()
    }

    // MARK: Helpers

    private func emit(_ event: PlaybackEvent) {
        onEvent?(event)
    }

    private static func cmTime(_ seconds: TimeInterval) -> CMTime {
        CMTime(seconds: seconds, preferredTimescale: 600)
    }

    private static func isExpired(_ stream: PlayableStream?) -> Bool {
        guard let expires = stream?.expiresAt else { return false }
        return expires < Date().addingTimeInterval(30)
    }

    // MARK: Test support

    /// Runs the same path as a mid-track HTTP 403: re-resolve and resume at the last good position.
    func simulateStreamFailure(_ message: String = "HTTP 403 (simulated)", connection: Bool = false) {
        itemFailed(active, message: message, connection: connection)
    }
}

extension Timer {
    /// A timer that also runs while a list is scrolled or a slider held (a scheduled one stands still meanwhile).
    @MainActor
    static func whileTouched(every seconds: TimeInterval, _ step: @escaping @MainActor () -> Void) -> Timer {
        let timer = Timer(timeInterval: seconds, repeats: true) { _ in MainActor.assumeIsolated { step() } }
        RunLoop.main.add(timer, forMode: .common)
        return timer
    }
}

// MARK: - Playing in sync with other devices (`TimedPlaybackEngine`)

extension AVPlaybackEngine {
    private func inTimeChanged() {
        timedStart?.cancel()
        timedStart = nil
        guard inTime else {
            for slot in slots { slot.player.automaticallyWaitsToMinimizeStalling = true }
            if active.player.rate > 0 { applyTempo(to: active) }
            return
        }
        finishFade()
        dropFlowPlan()
        // The whole song, its quiet start and ending included.
        for slot in slots {
            slot.silenceTask?.cancel()
            slot.silenceTask = nil
            guard slot.silence != nil else { continue }
            slot.silence = nil
            slot.item?.forwardPlaybackEndTime = .invalid
            applyOwnEnd(to: slot)
            clampEnd(of: slot)
        }
    }

    public func cue(at seconds: TimeInterval) async -> Bool? {
        timedStart?.cancel()
        guard !isLoading else { return nil }
        let slot = active, generation = loadGeneration
        cueCount += 1
        let mine = cueCount
        func isCurrent() -> Bool { !Task.isCancelled && mine == cueCount && generation == loadGeneration && slot === active }
        wantsToPlay = false
        // It just gets a fresh stream, which is all it needs.
        while isRecovering {
            try? await Task.sleep(for: .milliseconds(100))
            guard isCurrent() else { return nil }
        }
        guard let item = slot.item, item.status != .failed, !hasFailed, !Self.isExpired(slot.stream) else { return false }
        finishFade()
        cancelStallWatch()
        pauseRamp?.cancel()
        slot.player.pause()
        slot.fade = 1
        applyVolumes()
        // It starts at a moment of the device's clock, so it must not wait for more data by itself.
        slot.player.automaticallyWaitsToMinimizeStalling = false
        if item.audioTimePitchAlgorithm != .spectral { item.audioTimePitchAlgorithm = .spectral }
        slot.lastGoodTime = seconds
        noteHeard(slot, at: seconds)
        noteOwnEnd(slot, at: seconds)
        while item.status != .readyToPlay || slot.player.status != .readyToPlay {
            try? await Task.sleep(for: .milliseconds(30))
            guard isCurrent() else { return nil }
            if isRecovering { return await cue(at: seconds) }
            if slot.item !== item || item.status == .failed || hasFailed { return false }
        }
        let at = slot.player.currentTime().seconds
        if !(at.isFinite && abs(at - seconds) < 0.002) {
            // Fine steps: 600 to the second would already be 1.7 ms.
            await slot.player.seek(to: CMTime(seconds: seconds, preferredTimescale: 48_000), toleranceBefore: .zero, toleranceAfter: .zero)
            guard isCurrent() else { return nil }
        }
        guard slot.item === item, item.status == .readyToPlay else { return false }
        if slot.player.rate == 0 { _ = await slot.player.preroll(atRate: 1) }
        return isCurrent() ? slot.item === item : nil
    }

    public func play(at seconds: TimeInterval, in delay: TimeInterval) {
        timedStart?.cancel()
        // Taken first: getting the audio session may take a while.
        let wait = max(0.01, delay)
        let start = CMTimeAdd(CMClockGetTime(CMClockGetHostTimeClock()), CMTime(seconds: wait, preferredTimescale: 1_000_000_000))
        onTransportCommand?(.play)
        wantsToPlay = true
        guard !isLoading, !isRecovering, !hasFailed else { return }
        guard let item = active.item, item.status == .readyToPlay, active.player.status == .readyToPlay else {
            // Its stream died since it was cued. The song comes back where it was, and then catches up with the others.
            return recover(reason: "Not ready to start", countsAsFailure: false)
        }
        let slot = active
        slot.player.automaticallyWaitsToMinimizeStalling = false
        // Prerolled where it was cued: started from there (an item time would seek again).
        slot.player.setRate(1, time: .invalid, atHostTime: start)
        timedStart = Task { [weak self] in
            try? await Task.sleep(for: .seconds(wait + 0.4))
            guard !Task.isCancelled, let self, slot === self.active, slot.item === item, self.wantsToPlay else { return }
            let now = slot.player.currentTime().seconds
            let due = seconds + CMTimeGetSeconds(CMTimeSubtract(CMClockGetTime(CMClockGetHostTimeClock()), start))
            diag("sync", String(format: "in sync from %.2f s, %+.0f ms late", seconds, (due - now) * 1000))
            // Short of data it waits again instead of stopping.
            slot.player.automaticallyWaitsToMinimizeStalling = true
            self.emitCurrentState()
        }
    }

    public var preciseTime: TimeInterval? {
        guard !isLoading, !isRecovering, active.player.timeControlStatus == .playing else { return nil }
        let t = active.player.currentTime().seconds
        return t.isFinite ? t : nil
    }

    public func bend(_ rate: Double) {
        guard inTime, active.player.rate > 0 else { return }
        active.player.rate = Float(rate)
    }
}
