import Foundation

/// The decisions behind `AudioSessionController` (OpenMusicCore/System/AudioSession.swift), free of `AVAudioSession` so
/// they're testable on every platform, Linux included.
///
/// - Playback intent: Play sets it, an explicit Pause or Stop (in the app, lock screen, Siri, sleep timer, route
///   loss) clears it. Pausing for an interruption doesn't count as either.
/// - Auto-resume: an interruption that paused local playback arms it; the interruption ending with
///   `.shouldResume` resumes only if it's still armed. Any explicit Pause, Stop or Play disarms it.
/// - Session lifetime: active while local audio plays; released at once when what's playing is remote
///   (Spotify Connect) or nothing; released after a short grace when local playback is idle in the background.
public struct AudioSessionPolicy: Equatable, Sendable {
    public init() {}

    /// `cue`: a song was put there paused.
    public enum Command: Equatable, Sendable { case play, pause, stop, cue }

    public enum SessionAction: Equatable, Sendable {
        case activate
        case deactivate
        /// Release unless playback starts again within the grace period.
        case deactivateAfterGrace
        case none
    }

    /// What the listener last asked for: true after Play or playback starting, false after an explicit Pause or Stop.
    public private(set) var wantsPlayback = false
    /// Between an interruption's `.began` and `.ended`.
    public private(set) var isInterrupted = false
    /// An interruption paused playback and nothing since said otherwise.
    public private(set) var resumeAfterInterruption = false

    /// An explicit transport command from the listener (not OpenMusic pausing for an interruption).
    public mutating func command(_ command: Command) {
        // Paused because of the interruption (it came as the next song started, or the group went on to one): nobody asked
        // for that, and the song goes on after it.
        if command == .cue, resumeAfterInterruption { return }
        wantsPlayback = command == .play
        resumeAfterInterruption = false
    }

    /// The output went away (headphones unplugged): playback is over until the listener presses Play, also when the
    /// player had paused by itself for it, so a call or Siri afterwards doesn't start it on the speaker.
    public mutating func outputLost() {
        wantsPlayback = false
        resumeAfterInterruption = false
    }

    /// The player reports it's playing (or loading to play).
    public mutating func playbackStarted() {
        // During an interruption a late "playing" from before the pause says nothing about the listener.
        guard !isInterrupted else { return }
        wantsPlayback = true
        resumeAfterInterruption = false
    }

    /// The session became active again. iOS doesn't promise an `.ended` for every `.began`, so this also ends one.
    public mutating func sessionActivated() {
        isInterrupted = false
    }

    /// Returns true when playback should pause for this interruption. `pausedItself`: the local player already paused on
    /// its own, nobody asked it to (AVPlayer can do that for the call or Siri before this arrives): it is armed to resume
    /// too, as long as the listener still wants playback (audit 2026-12-20, BUG-21).
    public mutating func interruptionBegan(isPlayingLocally: Bool, pausedItself: Bool = false, appWasSuspended: Bool) -> Bool {
        // A "began" for a suspended app arrives late and describes the past; nothing is playing.
        guard !appWasSuspended else { return false }
        isInterrupted = true
        if !isPlayingLocally, pausedItself, wantsPlayback {
            resumeAfterInterruption = true
            return false
        }
        guard isPlayingLocally else { return false }
        resumeAfterInterruption = true
        return true
    }

    /// The music would go on now, but the interruption still has the sound (the transition editor closed during a call): it
    /// goes on after it, as if the call had paused it.
    public mutating func playAfterInterruption() {
        guard isInterrupted else { return }
        wantsPlayback = true
        resumeAfterInterruption = true
    }

    /// Returns true when playback should resume.
    public mutating func interruptionEnded(shouldResume: Bool) -> Bool {
        isInterrupted = false
        defer { resumeAfterInterruption = false }
        return resumeAfterInterruption && shouldResume
    }

    public func sessionAction(isPlaying: Bool, isLocal: Bool, isActive: Bool, inBackground: Bool) -> SessionAction {
        if isPlaying && isLocal { return isActive ? .none : .activate }
        guard isActive, !isInterrupted else { return .none }
        // Remote playback (or an empty queue) needs no session; holding one would stop the Spotify app's audio.
        if !isLocal { return .deactivate }
        return inBackground ? .deactivateAfterGrace : .none
    }

    /// After the media server restarted: play again only if the listener wanted playback and no interruption holds it.
    public var resumeAfterMediaReset: Bool { wantsPlayback && !isInterrupted }
}
