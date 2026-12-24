import Foundation

// The public web page of a song, album, playlist or artist, for Copy Link and Share. Built from the ids where the
// service's URLs follow from them (YouTube Music, Spotify); SoundCloud's are names, not ids, so its items keep the
// page they came with in `extra[WebLink.key]`.

public enum WebLink {
    /// `extra` key for an item's own web page (SoundCloud's `permalink_url`; a stand-in's original's page).
    public static let key = "webURL"

    /// The `Track.id` of a stand-in's original (`extra["substituteFor"]`, "spotify:<id>") as a web page.
    static func page(forTrackID id: String) -> URL? {
        guard let colon = id.firstIndex(of: ":"), let provider = ProviderID(rawValue: String(id[..<colon])) else { return nil }
        return track(provider, String(id[id.index(after: colon)...]))
    }

    static func track(_ provider: ProviderID, _ id: String) -> URL? {
        guard !id.isEmpty else { return nil }
        switch provider {
        case .youtubeMusic: return url("https://music.youtube.com/watch", query: ["v": id])
        case .spotify: return URL(string: "https://open.spotify.com/track/\(id)")
        case .soundcloud, .local: return nil
        }
    }

    static func url(_ base: String, query: [String: String]) -> URL? {
        var parts = URLComponents(string: base)
        parts?.queryItems = query.map { URLQueryItem(name: $0.key, value: $0.value) }
        return parts?.url
    }

    static func stored(_ extra: [String: String]) -> URL? {
        extra[key].flatMap { URL(string: $0) }.flatMap { $0.scheme == "https" ? $0 : nil }
    }
}

extension Track {
    /// The song's page; for a YouTube Music stand-in, the page of the song it stands in for (a Spotify song shares
    /// as the Spotify link).
    public var webURL: URL? {
        if let original = extra["substituteFor"] {
            return WebLink.stored(extra) ?? WebLink.page(forTrackID: original)
        }
        return WebLink.stored(extra) ?? WebLink.track(provider, providerID)
    }
}

extension Album {
    public var webURL: URL? {
        if let stored = WebLink.stored(extra) { return stored }
        switch provider {
        case .youtubeMusic: return URL(string: "https://music.youtube.com/browse/\(providerID)")
        case .spotify: return URL(string: "https://open.spotify.com/album/\(providerID)")
        case .soundcloud, .local: return nil
        }
    }
}

extension Playlist {
    /// Nil for the services' liked-songs lists (private) and YouTube Music's mood and genre tiles.
    public var webURL: URL? {
        if let stored = WebLink.stored(extra) { return stored }
        guard !isLikedSongs, !providerID.hasPrefix("category:") else { return nil }
        switch provider {
        case .youtubeMusic:
            let id = providerID.hasPrefix("VL") ? String(providerID.dropFirst(2)) : providerID
            return WebLink.url("https://music.youtube.com/playlist", query: ["list": id])
        case .spotify: return URL(string: "https://open.spotify.com/playlist/\(providerID)")
        case .soundcloud, .local: return nil
        }
    }
}

extension Artist {
    public var webURL: URL? {
        if let stored = WebLink.stored(extra) { return stored }
        switch provider {
        case .youtubeMusic:
            // Library artist pages are `MPLAUC…`; the public channel is `UC…`.
            let id = providerID.hasPrefix("MPLA") ? String(providerID.dropFirst(4)) : providerID
            return URL(string: "https://music.youtube.com/channel/\(id)")
        case .spotify: return URL(string: "https://open.spotify.com/artist/\(providerID)")
        case .soundcloud, .local: return nil
        }
    }
}

extension MediaItem {
    public var webURL: URL? {
        switch self {
        case .track(let t): t.webURL
        case .album(let a): a.webURL
        case .playlist(let p): p.webURL
        case .artist(let a): a.webURL
        }
    }
}
