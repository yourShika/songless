import Foundation

/// A song another device sent with the hub's `playTrack`, from the moment it was loaded until it plays: the answer to the
/// hub waits for that, so a transfer pauses the other device only once this one really took over, and a song that can't
/// play here leaves it playing (hub/PROTOCOL.md section 8). `HubSession.playTrack` waits with it; Windows and Android do
/// the same in C# (`HandoffStart`).
public enum HandoffStep: Equatable, Sendable {
    /// It plays.
    case playing
    /// It stands ready, paused (a `playTrack` with `play: false`).
    case cued
    /// It couldn't play.
    case failed
    /// It should play, but something here paused it meanwhile (a call that holds the sound, the listener), and it won't
    /// start by itself: the other device plays on.
    case paused

    /// The player's state, as far as it matters here.
    public enum PlayerState: Equatable, Sendable { case loading, playing, paused, failed, other }

    /// What the player's state says about the song sent, or nil while it is still on its way. `isPlaying`: the player's
    /// own (a song that loads to play counts); `play`: whether the other device asked it to play.
    public static func decide(_ state: PlayerState, isPlaying: Bool, play: Bool) -> HandoffStep? {
        switch state {
        case .playing: .playing
        case .paused: play ? .paused : .cued
        case .failed: .failed
        // Paused while it still loads: it is cued paused once loaded.
        case .loading where play && !isPlaying: .paused
        default: nil
        }
    }
}
