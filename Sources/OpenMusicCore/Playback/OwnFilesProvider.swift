import SwiftUI

/// What the player needs to play the listener's own files: an engine for `ProviderID.local`, nothing else. It isn't a service:
/// it belongs to the player alone (`PlayerController.register`), never to the services an app lists, signs in to or searches
/// (C#: `OwnFilesProvider`). The files are found through `OwnFileStreams`.
@MainActor
@Observable
public final class OwnFilesProvider: MusicProvider {
    public let id = ProviderID.local
    public let capabilities: ProviderCapabilities = .playback
    public let authStatus = AuthStatus.signedOut
    @ObservationIgnored private let engine: AVPlaybackEngine

    /// - Parameter engine: YouTube Music's, so that the next song is prepared and blended into (the player does that within one
    ///   engine). Nil, as with the demo's: one of its own.
    public init(engine: AVPlaybackEngine? = nil) {
        self.engine = engine ?? AVPlaybackEngine(resolver: NoService())
    }

    public var playbackEngine: any PlaybackEngine { engine }

    /// The engine finds own files by itself; for anything else there is nobody to ask.
    private struct NoService: StreamResolver {
        func resolveStream(for track: Track) async throws -> PlayableStream { throw OwnFileError.missing }
    }

    private func no(_ what: String) -> ProviderError { .notSupported(what) }

    public func restoreSession() async {}
    public func makeSignInView(onFinish: @escaping @MainActor () -> Void) -> AnyView { AnyView(EmptyView()) }
    public func makeSettingsView() -> AnyView { AnyView(EmptyView()) }
    public func signOut() async {}
    public func home() async throws -> [Shelf] { throw no("Home") }
    public func explore() async throws -> [Shelf] { throw no("New") }
    public func shelf(moreToken: String) async throws -> Shelf { throw no("Shelves") }
    public func search(_ query: String, scope: SearchScope) async throws -> SearchResults { throw no("Search") }
    public func searchSuggestions(_ query: String) async throws -> [String] { throw no("Search") }
    public func album(id: String) async throws -> AlbumDetail { throw no("Albums") }
    public func artist(id: String) async throws -> ArtistDetail { throw no("Artists") }
    public func playlist(id: String) async throws -> PlaylistDetail { throw no("Playlists") }
    public func playlistTracks(continuation: String) async throws -> Page<Track> { throw no("Playlists") }
    public func library(_ kind: LibraryKind, continuation: String?) async throws -> Page<MediaItem> { throw no("The library") }
    public func setLiked(_ track: Track, liked: Bool) async throws { throw no("Liking songs") }
    public func isLiked(_ track: Track) async throws -> Bool { throw no("Liking songs") }
    public func setSaved(_ item: MediaItem, saved: Bool) async throws { throw no("The library") }
    public func createPlaylist(title: String, description: String?) async throws -> Playlist { throw no("Playlists") }
    public func add(_ tracks: [Track], toPlaylist playlistID: String) async throws { throw no("Playlists") }
    public func remove(_ tracks: [Track], fromPlaylist playlistID: String) async throws { throw no("Playlists") }
    public func radio(seed: Track) async throws -> [Track] { throw no("Radio") }
    public func radio(seedID: String) async throws -> [Track] { throw no("Radio") }
    public func lyrics(for track: Track) async throws -> Lyrics? { throw no("Lyrics") }
}
