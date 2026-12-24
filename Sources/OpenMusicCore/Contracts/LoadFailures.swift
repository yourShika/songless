import Foundation

/// Marks an error that says the song itself can't play, so that asking its service again changes nothing. For the
/// services' own errors (`SoundCloudUnavailable`).
public protocol FinalLoadFailure: Error {}

/// Whether a song that failed to load can play after all. C#: windows/src/OpenMusic.Core/Support/LoadFailures.cs.
public enum LoadFailures {
    /// True: it can't, so its copy is looked for at once, or it is passed over. False: the connection, YouTube's bot check,
    /// a sign-in, a service that has trouble, anything unknown. It is tried again as ever.
    public static func isFinal(_ error: any Error) -> Bool {
        let message = error.localizedDescription
        if ConnectionErrors.isConnection(error) || ConnectionErrors.explains(message) { return false }
        if YouTubeBotCheck.isBotCheck(message) { return false }
        if error is any FinalLoadFailure { return true }
        // (A file that can't be read may be, once the iPhone is unlocked.)
        if let file = error as? OwnFileError { return file != .unreadable }
        switch error as? ProviderError {
        case .notFound?, .unplayable?, .notSupported?: return true
        case .notSignedIn?, .rateLimited?, .network?, .decoding?, .server?, nil: return false
        }
    }
}

/// A service that keeps for a while which songs failed. The listener who taps one wants it tried again.
@MainActor
public protocol RemembersFailures: MusicProvider {
    /// `song` is asked for again as if for the first time.
    func forgetFailures(of song: Track)
}
