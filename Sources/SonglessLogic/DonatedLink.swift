import Foundation

/// The songless:// link behind a suggestion of Siri's ("Play Queen in Songless"), made from what was played.
public enum DonatedLink {
    public enum Source: Hashable, Sendable {
        case liked, downloads
        /// `id`: the playlist's own on its service, for one that isn't in the listener's library, or that shares its name.
        case playlist(name: String, service: ProviderID, id: String?)
        case artist(name: String)
    }

    public static func link(for source: Source?) -> String? {
        switch source {
        case nil: nil
        case .liked: link("liked", ["shuffle": "1"])
        case .downloads: link("downloads", ["shuffle": "1"])
        case .playlist(let name, let service, let id?) where !name.isEmpty && !id.isEmpty:
            link("mix", ["name": name, "service": service.rawValue, "id": id])
        case .playlist(let name, let service, _): name.isEmpty ? nil : link("mix", ["name": name, "service": service.rawValue])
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

    /// The service's playlist a donated link names by its id. Nil: there is only the name to go by.
    public static func playlist(in link: URL) -> Playlist? {
        guard case .mix(let name, let service?, _) = SonglessCommand.parse(link),
              let id = URLComponents(url: link, resolvingAgainstBaseURL: false)?.queryItems?.first(where: { $0.name == "id" })?.value,
              !id.isEmpty else { return nil }
        return Playlist(providerID: id, provider: service, title: name)
    }

    public static func isPlayable(_ url: URL) -> Bool {
        switch SonglessCommand.parse(url) {
        case .liked, .downloads, .mix, .playSearch: true
        default: false
        }
    }
}
