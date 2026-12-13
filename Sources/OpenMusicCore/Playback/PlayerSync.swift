import Foundation

// Playing in sync with other devices: what the player and its engine need for it. The player's own part is the extension
// at the end of PlayerController.swift. Port: windows/src/OpenMusic.Core/Playback/PlayerSync.cs and
// Contracts/ITimedPlaybackEngine.cs.

/// Optional engine feature: starting at an exact moment and staying on time. Engines that drive another app (Spotify)
/// can't, so their songs don't play in sync.
@MainActor
public protocol TimedPlaybackEngine: PlaybackEngine {
    /// While it plays in sync every song plays whole and as it is: no crossfade, Flow, Skip Silence or fades, and the next
    /// song doesn't start by itself.
    var inTime: Bool { get set }
    /// The loaded song silent at `seconds` and ready to start there at once. False when the engine has no song any more,
    /// nil when something else was asked of it meanwhile.
    func cue(at seconds: TimeInterval) async -> Bool?
    /// The loaded song, cued at `seconds`, is heard from there in `delay` seconds.
    func play(at seconds: TimeInterval, in delay: TimeInterval)
    /// Where the song is right now, nil while it doesn't move.
    var preciseTime: TimeInterval? { get }
    /// Plays a little faster or slower, without a gap; 1 is normal.
    func bend(_ rate: Double)
}

/// What the player tells while it plays in sync (`PlayerController.startSync`): the song starts for all devices, so it
/// is only made ready here and starts when it is told to.
@MainActor
public protocol SyncGate: AnyObject {
    /// This device fills the queue up for everybody (Autoplay, Shuffle & Discover).
    var extends: Bool { get }
    /// One of the devices is in a Private Session: this one remembers nothing of the songs either.
    var isPrivate: Bool { get }
    /// The group plays, or is about to.
    var plays: Bool { get }
    /// The player went to a song, by the listener's hand or by itself, and loads it. `atEnd`: the song before it was over.
    func starts(_ index: Int, position: TimeInterval, plays: Bool, atEnd: Bool)
    /// The song is ready where it was asked for, and silent.
    func loaded()
    func failed(_ error: (any Error)?)
    func resumes()
    func paused()
    func seeks(to position: TimeInterval)
    /// The last song is over and nothing follows. `sleeps`: the sleep timer stops here, whatever the others add.
    func queueEnded(sleeps: Bool)
    /// The player was stopped or emptied: it doesn't play along any more.
    func stopped()
}

/// Another recording than the others play (a stand-in of another length).
public struct OtherVersionError: LocalizedError {
    public init() {}
    public var errorDescription: String? { "Another recording than the others play." }
}

/// The song's service can't start at an exact moment (Spotify's own app plays it).
public struct NotTimedError: LocalizedError {
    public let provider: ProviderID
    public var errorDescription: String? { "\(provider.displayName) can't play in sync." }
}
