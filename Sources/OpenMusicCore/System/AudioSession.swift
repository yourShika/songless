import Foundation

#if os(iOS)
import AVFoundation
import UIKit

/// Owns the app's `AVAudioSession` on iOS: the `.playback` category (so audio keeps going in the background and
/// with the silent switch on), activation, release, interruptions (calls, Siri, alarms) and media-server resets.
///
/// - The category is set at start, which doesn't stop other apps' audio. The session is activated only when local
///   audio starts (`AVPlaybackEngine`), so opening OpenMusic never silences a podcast that's already playing, and
///   Spotify Connect playback (remote, even when the device is this phone) never takes the session.
/// - When local playback goes idle in the background, the session is released with `.notifyOthersOnDeactivation`
///   after a short grace, so other apps can resume. Play activates it again.
/// - When an interruption begins while playing, playback pauses. When it ends and iOS says it may resume
///   (`.shouldResume`), playback resumes, unless the listener paused or stopped in between. While it plays in sync this is
///   about this device alone: the others play on, and a group they paused stays paused.
/// - After a media-server reset the category is set again and the players are rebuilt, at the same position,
///   playing or paused as before.
/// - Route loss (headphones unplugged, AirPods gone) is `AudioOutputMonitor`'s job; `PlaybackSystem` pauses on it.
///
/// Event-driven: notifications, player change callbacks and engine commands. The only timer is the one-shot grace.
@MainActor
public final class AudioSessionController {
    private weak var player: PlayerController?
    private let session: AVAudioSession
    private let idleGrace: TimeInterval
    private var observers: [NSObjectProtocol] = []
    private var handlerID: UUID?
    private var policy = AudioSessionPolicy()
    private var hookedEngines: [ObjectIdentifier: AVPlaybackEngine] = [:]
    /// True while OpenMusic itself pauses for an interruption, so that pause isn't taken as the listener's.
    private var pausingForInterruption = false
    private var inBackground = false
    private var deactivationTask: Task<Void, Never>?
    private var backgroundTask: UIBackgroundTaskIdentifier = .invalid
    /// Plays silence, mixed with other apps, while a Spotify song plays for Songless (see `updateKeepAlive`).
    private var keepAlive: AVAudioPlayer?
    /// Plays silence while the next sound is still to come (see `updateWaiting`).
    private var waiting: AVAudioPlayer?
    /// Plays silence while another device's song is on the lock screen (see `updateElsewhere`).
    private var elsewhereSilence: AVAudioPlayer?
    private var elsewhere = Elsewhere.off
    /// Another app took the sound: it stays with it until iOS gives it back or Songless is opened again.
    private var elsewhereWaits = false
    private var elsewhereByButton = false
    /// Starts it when a song takes long to load (`SilentGap.patience`).
    private var waitingSoon: Task<Void, Never>?

    /// The output went away (headphones unplugged): no call or Siri brings playback back afterwards, also when AVPlayer
    /// had already paused by itself for it (`AudioSessionPolicy.outputLost`).
    public func outputLost() {
        policy.outputLost()
    }

    /// The transition editor's preview plays, on players of its own: the session stays with it, also in the background.
    public var isPreviewing = false {
        didSet {
            guard isPreviewing != oldValue else { return }
            if isPreviewing { activate() }
            update()
            // The other device's song comes back to the lock screen.
            if !isPreviewing { onElsewhereChange?() }
        }
    }

    public private(set) var isActive = false
    /// True while an interruption that paused playback may still resume it.
    public var pausedByInterruption: Bool { policy.resumeAfterInterruption }
    /// Another app holds the sound (a call): an interruption that hasn't ended, or iOS refused the session when it was
    /// last asked for.
    public var soundTaken: Bool { policy.isInterrupted || activationRefused }
    private var activationRefused = false
    /// Last error from configuring, activating or releasing the session, for diagnostics.
    public private(set) var lastError: String?

    public init(player: PlayerController, session: AVAudioSession = .sharedInstance(), idleGrace: TimeInterval = 3) {
        self.player = player
        self.session = session
        self.idleGrace = idleGrace
    }

    /// The category the session has, for the in-app self-test.
    public var category: AVAudioSession.Category { session.category }

    public func start() {
        guard handlerID == nil, let player else { return }
        configure()
        inBackground = UIApplication.shared.applicationState == .background
        let center = NotificationCenter.default
        observers = [
            center.addObserver(forName: AVAudioSession.interruptionNotification, object: session, queue: .main) { [weak self] note in
                let info = note.userInfo
                let type = (info?[AVAudioSessionInterruptionTypeKey] as? UInt).flatMap(AVAudioSession.InterruptionType.init)
                let options = AVAudioSession.InterruptionOptions(rawValue: info?[AVAudioSessionInterruptionOptionKey] as? UInt ?? 0)
                let reason = (info?[AVAudioSessionInterruptionReasonKey] as? UInt).flatMap(AVAudioSession.InterruptionReason.init)
                MainActor.assumeIsolated { self?.interruption(type: type, options: options, reason: reason) }
            },
            center.addObserver(forName: AVAudioSession.mediaServicesWereResetNotification, object: session, queue: .main) { [weak self] _ in
                MainActor.assumeIsolated { self?.mediaServicesReset() }
            },
            center.addObserver(forName: UIApplication.didEnterBackgroundNotification, object: nil, queue: .main) { [weak self] _ in
                MainActor.assumeIsolated {
                    self?.inBackground = true
                    self?.update()
                }
            },
            center.addObserver(forName: UIApplication.willEnterForegroundNotification, object: nil, queue: .main) { [weak self] _ in
                MainActor.assumeIsolated {
                    self?.inBackground = false
                    self?.update()
                }
            },
        ]
        handlerID = player.addChangeHandler { [weak self] change in
            switch change {
            case .state, .track: self?.playerChanged()
            default: break
            }
        }
        player.playsAfterInterruption = { [weak self] in self?.playsAfterInterruption() ?? false }
        playerChanged()
    }

    /// The music goes on now, unless a call still has the sound: then once that is over. (Asked of iOS, which doesn't tell
    /// the end of every interruption.)
    private func playsAfterInterruption() -> Bool {
        guard isLocal, policy.isInterrupted else { return false }
        activate()
        guard policy.isInterrupted else { return false }
        policy.playAfterInterruption()
        return true
    }

    public func stop() {
        player?.playsAfterInterruption = nil
        if let handlerID { player?.removeChangeHandler(handlerID) }
        handlerID = nil
        for observer in observers { NotificationCenter.default.removeObserver(observer) }
        observers = []
        for engine in hookedEngines.values { engine.onTransportCommand = nil }
        hookedEngines = [:]
        cancelDeactivation()
        stopWaiting()
        stopElsewhere()
    }

    private func configure() {
        do {
            try session.setCategory(.playback, mode: .default, policy: .longFormAudio)
        } catch {
            lastError = error.localizedDescription
        }
    }

    /// Activate before audio starts. Safe to call repeatedly.
    public func activate() {
        cancelDeactivation()
        guard !isActive else { return }
        do {
            try session.setActive(true)
            isActive = true
            activationRefused = false
            policy.sessionActivated()
            // Songless has the sound again: the other device may be shown too.
            elsewhereWaits = false
            lastError = nil
        } catch {
            activationRefused = true
            lastError = error.localizedDescription
        }
    }

    private func deactivate() {
        cancelDeactivation()
        guard isActive else { return }
        do {
            try session.setActive(false, options: .notifyOthersOnDeactivation)
            isActive = false
        } catch {
            lastError = error.localizedDescription
        }
    }

    // MARK: Player

    /// Local engines are the ones that play through this app's session.
    private var localEngines: [AVPlaybackEngine] {
        guard let player else { return [] }
        // The listener's own files play on one of the services' engines: each counts once.
        var seen: Set<ObjectIdentifier> = []
        return ProviderID.everySource.compactMap { player.provider(for: $0)?.playbackEngine as? AVPlaybackEngine }
            .filter { seen.insert(ObjectIdentifier($0)).inserted }
    }

    private var currentEngine: (any PlaybackEngine)? {
        guard let player, let current = player.current else { return nil }
        return player.provider(for: current.provider)?.playbackEngine
    }

    private var isLocal: Bool { currentEngine is AVPlaybackEngine }

    /// Listen for transport commands on every local engine, including ones registered after `start()`.
    private func hookEngines() {
        for engine in localEngines where hookedEngines[ObjectIdentifier(engine)] == nil {
            hookedEngines[ObjectIdentifier(engine)] = engine
            engine.onTransportCommand = { [weak self] command in self?.transport(command) }
        }
    }

    private func transport(_ command: AVPlaybackEngine.TransportCommand) {
        guard !pausingForInterruption else { return }
        switch command {
        case .play:
            policy.command(.play)
            // Before AVPlayer starts, so the first buffer already has the session.
            activate()
        case .pause:
            policy.command(.pause)
        case .stop:
            policy.command(.stop)
        case .cue:
            policy.command(.cue)
        }
    }

    private func playerChanged() {
        guard let player else { return }
        hookEngines()
        if player.isPlaying { policy.playbackStarted() }
        update()
    }

    private func update() {
        guard let player else { return }
        if updateKeepAlive() {
            stopElsewhere()
            return stopWaiting()
        }
        if updateElsewhere() { return stopWaiting() }
        updateWaiting()
        switch sessionAction(player) {
        case .activate: activate()
        case .deactivate: deactivate()
        case .deactivateAfterGrace: scheduleDeactivation()
        case .none: cancelDeactivation()
        }
    }

    private func sessionAction(_ player: PlayerController) -> AudioSessionPolicy.SessionAction {
        let previews = isPreviewing && !policy.isInterrupted
        return policy.sessionAction(isPlaying: player.isPlaying || previews, isLocal: isLocal || previews, isActive: isActive, inBackground: inBackground)
    }

    /// One-shot: release the session after `idleGrace` unless playback starts again. A background task keeps the
    /// app awake for it, since iOS suspends an app soon after its audio stops.
    private func scheduleDeactivation() {
        guard deactivationTask == nil else { return }
        if backgroundTask == .invalid {
            backgroundTask = UIApplication.shared.beginBackgroundTask(withName: "Release audio session") { [weak self] in
                MainActor.assumeIsolated { self?.idleGraceEnded() }
            }
        }
        let grace = idleGrace
        deactivationTask = Task { [weak self] in
            try? await Task.sleep(for: .seconds(grace))
            guard !Task.isCancelled else { return }
            self?.idleGraceEnded()
        }
    }

    private func idleGraceEnded() {
        deactivationTask = nil
        if let player {
            switch sessionAction(player) {
            case .deactivate, .deactivateAfterGrace: deactivate()
            case .activate, .none: break
            }
        }
        endBackgroundTask()
    }

    private func cancelDeactivation() {
        deactivationTask?.cancel()
        deactivationTask = nil
        endBackgroundTask()
    }

    private func endBackgroundTask() {
        guard backgroundTask != .invalid else { return }
        UIApplication.shared.endBackgroundTask(backgroundTask)
        backgroundTask = .invalid
    }

    // MARK: Another device's song on the lock screen

    public enum Elsewhere: Equatable, Sendable { case off, paused, playing }

    /// The lock screen's player belongs to the app that plays, and only such an app runs on in the background. So while
    /// another of the listener's devices plays and this one doesn't, Songless plays silence in its usual session: the lock
    /// screen shows that device's song (`NowPlayingCenter.elsewhere`), and its buttons reach Songless. Paused there, the
    /// silence pauses too, or the button would go on saying Pause; iOS then lets the app sleep and wakes it for a button.
    /// It never takes the sound from another app, unless the listener pressed Play there (`byButton`).
    public func setElsewhere(_ mode: Elsewhere, byButton: Bool = false) {
        guard mode != .off || elsewhere != .off else { return }
        elsewhere = mode
        elsewhereByButton = byButton
        update()
        elsewhereByButton = false
    }

    /// Songless is in front: it may have the sound again.
    public func elsewhereMayStart() { elsewhereWaits = false }

    /// The lock screen's player is Songless's for the other device, playing or paused.
    public var showsElsewhere: Bool { elsewhereSilence != nil }
    /// A call or another app has the sound meanwhile.
    public var elsewhereIsInterrupted: Bool { elsewhere != .off && elsewhereWaits }
    /// Songless runs on in the background for it.
    public var playsForElsewhere: Bool { elsewhereSilence?.isPlaying == true }
    /// It began or ended otherwise than by `setElsewhere`: a call, another app, playback here.
    public var onElsewhereChange: (@MainActor () -> Void)?

    /// Returns true while it holds the session (the usual rules are on hold).
    private func updateElsewhere() -> Bool {
        guard let player, elsewhere != .off, !elsewhereWaits, !player.isPlaying, !isPreviewing else {
            stopElsewhere()
            return false
        }
        if elsewhere == .paused {
            elsewhereSilence?.pause()
            if elsewhereSilence != nil { cancelDeactivation() }
            return elsewhereSilence != nil
        }
        if playsForElsewhere, isActive { return true }
        // Also after a pause there: another app may have begun while this one slept.
        if !playsForElsewhere, !elsewhereByButton, session.isOtherAudioPlaying {
            stopElsewhere()
            return false
        }
        let refused = activationRefused
        activate()
        guard isActive, let silence = elsewhereSilence ?? (try? AVAudioPlayer(data: Self.silentWAV)) else {
            // Nothing of this device's own was to be heard.
            activationRefused = refused
            stopElsewhere()
            return false
        }
        silence.numberOfLoops = -1
        guard silence.play() else {
            stopElsewhere()
            return false
        }
        if elsewhereSilence == nil { diag("hub", "another device's song is on the lock screen") }
        elsewhereSilence = silence
        return true
    }

    private func stopElsewhere() {
        guard elsewhereSilence != nil else { return }
        elsewhereSilence?.stop()
        elsewhereSilence = nil
        diag("hub", "the lock screen is this iPhone's own again")
    }

    // MARK: Keeping awake during Spotify playback

    /// While a Spotify song plays for Songless (on any Spotify Connect device), Songless itself plays no audio, so
    /// iOS suspends it in the background: the queue stops moving on, History stops counting, and Spotify carries on
    /// with its own picks. So for that time the session mixes with other apps (it never interrupts Spotify's sound
    /// and never becomes the lock screen's Now Playing app) and loops a second of silence. It stops when Spotify
    /// pauses or stops or a local song takes over, and the session goes back to its usual category.
    /// Returns true while it is keeping the app awake (the usual session rules are on hold).
    private func updateKeepAlive() -> Bool {
        guard let player else { return false }
        let wanted = player.isPlaying && !isLocal && currentEngine != nil && !policy.isInterrupted
        if wanted {
            if keepAlive == nil { startKeepAlive() }
            return keepAlive != nil
        }
        if keepAlive != nil { stopKeepAlive() }
        return false
    }

    private func startKeepAlive() {
        cancelDeactivation()
        do {
            try session.setCategory(.playback, mode: .default, options: [.mixWithOthers])
            try session.setActive(true)
            isActive = true
            let silence = try AVAudioPlayer(data: Self.silentWAV)
            silence.numberOfLoops = -1
            silence.volume = 0
            guard silence.play() else { throw CocoaError(.featureUnsupported) }
            keepAlive = silence
            diag("spotify", "keeping Songless awake while Spotify plays (silent, mixed with others)")
        } catch {
            lastError = error.localizedDescription
            diag("spotify", "couldn't keep Songless awake during Spotify playback: \(error.localizedDescription)")
            keepAlive = nil
            try? session.setActive(false)
            isActive = false
            configure()
        }
    }

    private func stopKeepAlive() {
        keepAlive?.stop()
        keepAlive = nil
        // No `.notifyOthersOnDeactivation`: the session only mixed, nobody was interrupted.
        try? session.setActive(false)
        isActive = false
        configure()
        diag("spotify", "stopped keeping Songless awake")
    }

    /// Ends the silence without touching the session (the system took it: an interruption, a media-server reset).
    private func dropKeepAlive() {
        keepAlive?.stop()
        keepAlive = nil
        stopWaiting()
    }

    /// iOS suspends an app in the background that makes no sound: a song waiting for the connection would never go on when
    /// the network is back, nor would one that still loads, or Autoplay's songs after the last one. So silence plays in
    /// Songless's usual session until the song is heard or the player gives up (`SilentGap`).
    private func updateWaiting() {
        guard let player else { return }
        let waits = player.isWaitingForConnection || player.isWaitingForAutoplay
        switch SilentGap.silence(wantsSound: player.isPlaying && isLocal && !policy.isInterrupted,
                                 soundPlays: player.state == .playing && !player.isWaitingForAutoplay,
                                 waits: waits, inBackground: inBackground, running: waiting != nil) {
        case .off:
            stopWaiting()
        case .now:
            startWaiting()
        case .soon:
            guard waitingSoon == nil else { return }
            waitingSoon = Task { [weak self] in
                try? await Task.sleep(for: .seconds(SilentGap.patience))
                guard !Task.isCancelled else { return }
                // Still quiet: anything else would have ended this task.
                self?.startWaiting()
            }
        }
    }

    private func stopWaiting() {
        waitingSoon?.cancel()
        waitingSoon = nil
        waiting?.stop()
        waiting = nil
    }

    private func startWaiting() {
        waitingSoon?.cancel()
        waitingSoon = nil
        guard waiting == nil else { return }
        activate()
        guard let silence = try? AVAudioPlayer(data: Self.silentWAV) else { return }
        silence.numberOfLoops = -1
        silence.volume = 0
        if silence.play() { waiting = silence }
    }

    /// One second of 16-bit mono silence at 8 kHz as a WAV file.
    private static let silentWAV: Data = {
        let rate: UInt32 = 8000
        let samples = Data(count: Int(rate) * 2)
        var data = Data()
        func u32(_ v: UInt32) { withUnsafeBytes(of: v.littleEndian) { data.append(contentsOf: $0) } }
        func u16(_ v: UInt16) { withUnsafeBytes(of: v.littleEndian) { data.append(contentsOf: $0) } }
        data.append(contentsOf: Array("RIFF".utf8)); u32(36 + UInt32(samples.count))
        data.append(contentsOf: Array("WAVEfmt ".utf8)); u32(16); u16(1); u16(1); u32(rate); u32(rate * 2); u16(2); u16(16)
        data.append(contentsOf: Array("data".utf8)); u32(UInt32(samples.count))
        data.append(samples)
        return data
    }()

    // MARK: System events

    private func interruption(type: AVAudioSession.InterruptionType?, options: AVAudioSession.InterruptionOptions,
                              reason: AVAudioSession.InterruptionReason?) {
        guard let player, let type else { return }
        switch type {
        case .began:
            // The system deactivated the session.
            isActive = false
            cancelDeactivation()
            stopWaiting()
            if keepAlive != nil {
                dropKeepAlive()
                configure()
            }
            // Asleep while it was paused there: nobody took the sound, and the next button goes on with it.
            if elsewhere != .off, reason != .appWasSuspended {
                let onlySilence = elsewhereSilence != nil && !player.isPlaying
                elsewhereWaits = true
                stopElsewhere()
                // Nothing of this device's own was heard: there is nothing to go on with, and iOS may never tell its end.
                if onlySilence { break }
            }
            // AVPlayer may have paused by itself for the interruption before this arrived (audit 2026-12-20, BUG-21).
            let pausedItself = isLocal && (currentEngine as? AVPlaybackEngine)?.pausedByItself == true
            if policy.interruptionBegan(isPlayingLocally: player.isPlaying && isLocal, pausedItself: pausedItself,
                                        appWasSuspended: reason == .appWasSuspended) {
                pausingForInterruption = true
                player.pauseHere()
                pausingForInterruption = false
            }
        case .ended:
            if options.contains(.shouldResume) { elsewhereWaits = false }
            if policy.interruptionEnded(shouldResume: options.contains(.shouldResume)) {
                // In a group the others paused meanwhile nothing starts here: the session isn't needed.
                if player.isGroupPaused { update() } else { activate() }
                player.resumeHere()
            } else {
                update()
            }
        @unknown default:
            break
        }
        if elsewhere != .off { onElsewhereChange?() }
    }

    /// The media server restarted: every audio object is gone. Configure from scratch and rebuild the players.
    private func mediaServicesReset() {
        isActive = false
        cancelDeactivation()
        dropKeepAlive()
        elsewhereSilence = nil
        configure()
        let resume = policy.resumeAfterMediaReset
        let current = currentEngine
        if resume && isLocal { activate() }
        for engine in localEngines {
            engine.rebuildPlayers(playing: resume && engine === current)
        }
        if !isLocal || elsewhere != .off { update() }
    }
}
#endif
