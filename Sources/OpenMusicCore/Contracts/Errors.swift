import Foundation

// The providers' errors, with text in the language picked in Settings (`Bundle.app`). Kept here rather than with the
// models in SonglessLogic: their messages need the app's .lproj bundles and Foundation's localized interpolation.

/// A playlist edit the service can't do exactly, refused before anything was written.
public enum PlaylistEditError: LocalizedError, Sendable, Equatable {
    /// Some copies of the songs carry no entry id the service could remove them by (YouTube's `setVideoId`):
    /// removing the others would leave those behind while saying every copy went.
    case unidentifiedCopies(Int)
    /// The request wasn't sent: the credentials it would have gone out with no longer belong to the account the edit
    /// was checked for (another account's sign-in landed, or a swap is under way).
    case accountChanged
    /// The playlist changed on the service since the app loaded it: the song isn't where the app showed it.
    case changed

    public var errorDescription: String? {
        switch self {
        case .changed: String(localized: "The playlist changed in the meantime. Open it again and retry.", bundle: .app)
        case .unidentifiedCopies(let count): String(localized: "\(count) of the copies have no entry id to remove them by.", bundle: .app)
        case .accountChanged: String(localized: "The sign-in changed before the request went out.", bundle: .app)
        }
    }
}

/// YouTube answered with songs, albums or playlists in a form Songless can't read (`YouTubePageCheck`): not an empty
/// page, and nothing the listener can fix.
public struct YouTubeChangedError: LocalizedError, Sendable, Equatable {
    public init() {}
    public var errorDescription: String? { String(localized: "YouTube changed something. Songless needs an update.", bundle: .app) }
}

extension YouTubePageCheck {
    /// For a page merged from several services that shows something: the services that failed are only left out, so
    /// this tells when YouTube's pages were the reason.
    public static func tell(ifIn errors: [any Error]) {
        if errors.contains(where: { $0 is YouTubeChangedError }) { tell() }
    }
}

/// Why `PlayerController.substitute` is asked for a song nobody tried to play yet: it is set to play from another service
/// (`playsElsewhere`). C#: `PlaysElsewhereException`.
public struct PlaysElsewhereError: LocalizedError {
    public var message: String
    public var errorDescription: String? { message }

    public init(message: String) { self.message = message }
}

public enum ProviderError: LocalizedError, Sendable, Equatable {
    case notSignedIn
    case notSupported(String)
    case notFound
    case rateLimited
    case unplayable(String)
    case network(String)
    case decoding(String)
    case server(Int, String)

    public var errorDescription: String? {
        switch self {
        case .notSignedIn: String(localized: "Sign in to use this.", bundle: .app)
        case .notSupported(let what): String(localized: "\(what) isn't supported.", bundle: .app)
        case .notFound: String(localized: "Not found.", bundle: .app)
        case .rateLimited: String(localized: "Too many requests. Try again in a moment.", bundle: .app)
        case .unplayable(let why): String(localized: "Can't play this song: \(why)", bundle: .app)
        case .network(let msg): String(localized: "Network error: \(msg)", bundle: .app)
        case .decoding(let msg): String(localized: "Unexpected response: \(msg)", bundle: .app)
        case .server(let code, let msg): String(localized: "Server error \(code): \(msg)", bundle: .app)
        }
    }
}
