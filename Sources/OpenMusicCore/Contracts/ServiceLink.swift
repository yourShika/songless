import Foundation

/// What a shared Spotify, YouTube (Music) or SoundCloud link points at.
public enum ServiceLink: Hashable, Sendable {
    case track(ProviderID, String)
    case album(ProviderID, String)
    case playlist(ProviderID, String)
    case artist(ProviderID, String)
    /// A soundcloud.com page: SoundCloud itself says what it is.
    case soundcloud(URL)
    /// A short link (spotify.link, on.soundcloud.com, …) that has to be followed first.
    case short(URL)

    /// The first link in `text` (a pasted message often has words around it), or nil.
    public static func find(in text: String) -> ServiceLink? {
        let trimmed = text.trimmingCharacters(in: .whitespacesAndNewlines)
        if let link = parse(trimmed) { return link }
        for word in trimmed.split(whereSeparator: { $0.isWhitespace || $0 == "\"" || $0 == "<" || $0 == ">" }) {
            if let link = parse(String(word)) { return link }
        }
        return nil
    }

    public static func parse(_ text: String) -> ServiceLink? {
        // spotify:track:ID
        let parts = text.split(separator: ":").map(String.init)
        if parts.count == 3, parts[0] == "spotify", let link = spotify(kind: parts[1], id: parts[2]) { return link }
        guard let url = URL(string: text), url.scheme != nil else { return nil }
        return parse(url)
    }

    public static func parse(_ url: URL) -> ServiceLink? {
        guard let host = url.host()?.lowercased() else { return nil }
        let path = url.pathComponents.filter { $0 != "/" }
        let query = URLComponents(url: url, resolvingAgainstBaseURL: false)?.queryItems ?? []
        func value(_ name: String) -> String? { query.first { $0.name == name }?.value.flatMap { $0.isEmpty ? nil : $0 } }

        switch host {
        // Share Links' own link: the page it carries.
        case "open" where url.scheme == "songless" || url.scheme == "openmusic":
            return value("url").flatMap(parse)
        case "open.spotify.com", "play.spotify.com":
            // /intl-de/track/ID
            let rest = path.first?.hasPrefix("intl-") == true ? Array(path.dropFirst()) : path
            guard rest.count >= 2 else { return nil }
            return spotify(kind: rest[0], id: rest[1])
        case "spotify.link", "spotify.app.link", "on.soundcloud.com", "snd.sc":
            return .short(url)
        case "youtu.be":
            return path.first.map { .track(.youtubeMusic, $0) }
        case "youtube.com", "www.youtube.com", "m.youtube.com", "music.youtube.com":
            switch path.first {
            case "watch":
                if let id = value("v") { return .track(.youtubeMusic, id) }
                return value("list").map { .playlist(.youtubeMusic, $0) }
            case "shorts", "embed", "live":
                return path.count >= 2 ? .track(.youtubeMusic, path[1]) : nil
            case "playlist":
                return value("list").map { .playlist(.youtubeMusic, $0) }
            case "browse":
                guard path.count >= 2 else { return nil }
                let id = path[1]
                if id.hasPrefix("MPREb_") { return .album(.youtubeMusic, id) }
                if id.hasPrefix("VL") { return .playlist(.youtubeMusic, String(id.dropFirst(2))) }
                if id.hasPrefix("UC") { return .artist(.youtubeMusic, id) }
                return nil
            case "channel":
                return path.count >= 2 ? .artist(.youtubeMusic, path[1]) : nil
            default:
                return nil
            }
        case "soundcloud.com", "www.soundcloud.com", "m.soundcloud.com":
            guard !path.isEmpty, !["discover", "search", "you", "stream", "upload"].contains(path[0]) else { return nil }
            var clean = URLComponents()
            clean.scheme = "https"
            clean.host = "soundcloud.com"
            clean.path = "/" + path.joined(separator: "/")
            return clean.url.map(ServiceLink.soundcloud)
        default:
            return nil
        }
    }

    private static func spotify(kind: String, id: String) -> ServiceLink? {
        let id = id.split(separator: "?").first.map(String.init) ?? id
        guard !id.isEmpty, id.allSatisfy({ $0.isLetter || $0.isNumber }) else { return nil }
        switch kind {
        case "track": return .track(.spotify, id)
        case "album": return .album(.spotify, id)
        case "playlist": return .playlist(.spotify, id)
        case "artist": return .artist(.spotify, id)
        default: return nil
        }
    }

    /// The service the link is for.
    public var provider: ProviderID {
        switch self {
        case .track(let p, _), .album(let p, _), .playlist(let p, _), .artist(let p, _): p
        case .soundcloud: .soundcloud
        case .short(let url): url.host()?.contains("spotify") == true ? .spotify : .soundcloud
        }
    }
}
