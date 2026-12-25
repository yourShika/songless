import Foundation

/// Where the music in the queue came from. Drives the "Playing from …" label.
public struct PlaybackContext: Hashable, Sendable, Codable {
    public enum Kind: String, Hashable, Sendable, Codable {
        case album, playlist, artist, radio, search, library, likedSongs, autoplay, other
    }

    public var kind: Kind
    /// Provider-native id of the album/playlist/artist, when there is one.
    public var id: String?
    public var title: String
    public var provider: ProviderID?

    public init(kind: Kind, id: String? = nil, title: String, provider: ProviderID? = nil) {
        self.kind = kind
        self.id = id
        self.title = title
        self.provider = provider
    }

    public static func album(_ album: Album) -> PlaybackContext {
        PlaybackContext(kind: .album, id: album.providerID, title: album.title, provider: album.provider)
    }

    public static func playlist(_ playlist: Playlist) -> PlaybackContext {
        PlaybackContext(kind: .playlist, id: playlist.providerID, title: playlist.title, provider: playlist.provider)
    }

    public static func artist(_ artist: Artist) -> PlaybackContext {
        PlaybackContext(kind: .artist, id: artist.providerID, title: artist.name, provider: artist.provider)
    }

    public static func radio(title: String, seedID: String? = nil, provider: ProviderID? = nil) -> PlaybackContext {
        PlaybackContext(kind: .radio, id: seedID, title: title, provider: provider)
    }

    public static let autoplay = PlaybackContext(kind: .autoplay, title: "Autoplay")

    /// "Playing from Discovery", "Playing from Daft Punk Radio", "Autoplay".
    public var label: String {
        switch kind {
        case .autoplay: "Autoplay"
        case .radio: title.hasSuffix("Radio") ? "Playing from \(title)" : "Playing from \(title) Radio"
        default: "Playing from \(title)"
        }
    }
}

extension PlaybackContext {
    /// Whether this and `other` are the same page, also when its title changed meanwhile (a playlist renamed while it plays,
    /// the app's language). Not `==`, which compares the title too. What Autoplay picked comes from no page.
    /// Port: `PlaybackContext` in windows/src/OpenMusic.Core/Playback/PlaybackModels.cs, with the same cases (`sources` in
    /// Fixtures/queue-order.json).
    public func isSameSource(as other: PlaybackContext) -> Bool {
        guard kind == other.kind, provider == other.provider, kind != .autoplay else { return false }
        if kind == .likedSongs { return true }
        if let id, let theirs = other.id { return id == theirs }
        return id == nil && other.id == nil && title == other.title
    }

    /// Whether a list marks the song that plays, when it is one of its songs: a page with a source of its own (`page`) only
    /// while the music was started there, any other list (a search, a shelf on Home, the History) wherever it plays from.
    /// - Parameter playing: where the current entry came from; nil when nothing says so (a song queued by hand).
    public static func marks(playing: PlaybackContext?, on page: PlaybackContext?) -> Bool {
        guard let page else { return true }
        return playing?.isSameSource(as: page) == true
    }
}
