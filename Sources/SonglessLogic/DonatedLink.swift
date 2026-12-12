import Foundation

/// The songless:// link behind a suggestion of Siri's ("Play Queen in Songless"), made from what was played.
public enum DonatedLink {
    public enum Source: Hashable, Sendable {
        case liked, downloads
        case playlist(name: String, service: ProviderID)
        case artist(name: String)
    }

    public static func link(for source: Source?) -> String? {
        var components = URLComponents()
        components.scheme = "songless"
        switch source {
        case nil: return nil
        case .liked:
            components.host = "liked"
            components.queryItems = [URLQueryItem(name: "shuffle", value: "1")]
        case .downloads:
            components.host = "downloads"
            components.queryItems = [URLQueryItem(name: "shuffle", value: "1")]
        case .playlist(let name, let service):
            guard !name.isEmpty else { return nil }
            components.host = "mix"
            components.queryItems = [URLQueryItem(name: "name", value: name), URLQueryItem(name: "service", value: service.rawValue)]
        case .artist(let name):
            guard !name.isEmpty else { return nil }
            components.host = "play"
            components.queryItems = [URLQueryItem(name: "q", value: "artist " + name)]
        }
        return components.string
    }

    public static func isPlayable(_ url: URL) -> Bool {
        switch SonglessCommand.parse(url) {
        case .liked, .downloads, .mix, .playSearch: true
        default: false
        }
    }
}
