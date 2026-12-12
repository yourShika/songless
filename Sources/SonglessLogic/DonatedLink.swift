import Foundation

/// The songless:// link behind a suggestion of Siri's ("Play Queen in Songless"), made from what was played.
public enum DonatedLink {
    public enum Source: Hashable, Sendable {
        case liked, downloads
        case playlist(name: String, service: ProviderID)
        case artist(name: String)
    }

    public static func link(for source: Source?) -> String? {
        switch source {
        case nil: nil
        case .liked: link("liked", ["shuffle": "1"])
        case .downloads: link("downloads", ["shuffle": "1"])
        case .playlist(let name, let service): name.isEmpty ? nil : link("mix", ["name": name, "service": service.rawValue])
        case .artist(let name): name.isEmpty ? nil : link("play", ["q": "artist " + name])
        }
    }

    /// A songless:// link with these values. A "+" in a name is written out: read as it is, it means a space.
    public static func link(_ command: String, _ values: KeyValuePairs<String, String>) -> String? {
        var components = URLComponents()
        components.scheme = "songless"
        components.host = command
        components.queryItems = values.map { URLQueryItem(name: $0.key, value: $0.value) }
        components.percentEncodedQuery = components.percentEncodedQuery?.replacingOccurrences(of: "+", with: "%2B")
        return components.string
    }

    public static func isPlayable(_ url: URL) -> Bool {
        switch SonglessCommand.parse(url) {
        case .liked, .downloads, .mix, .playSearch: true
        default: false
        }
    }
}
