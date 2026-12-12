import Foundation

/// An album, a service's playlist or a Songless playlist that stays downloaded, as a backup names it
/// (`downloads.kept`, docs/backup.md). Windows keeps its list in the same shape (`KeptCollection`).
public struct KeptReference: Codable, Equatable, Sendable {
    public enum Kind: String, Codable, Sendable { case album, playlist, mix }

    public var kind: Kind
    /// The service, for an album or a service's playlist.
    public var provider: ProviderID?
    /// The service's id, or a Songless playlist's UUID (uppercase).
    public var providerID: String
    public var title: String

    public init(kind: Kind, provider: ProviderID? = nil, providerID: String, title: String) {
        self.kind = kind
        self.provider = provider
        self.providerID = providerID
        self.title = title
    }

    /// Whether it names something: a service's id with its service, or a UUID.
    public var isValid: Bool {
        kind == .mix ? UUID(uuidString: providerID) != nil : provider != nil && !providerID.isEmpty
    }

    /// The list in a backup's text; entries that can't be read are left out, nil when it isn't a list.
    public static func list(_ json: String) -> [KeptReference]? {
        guard let entries = (try? JSONSerialization.jsonObject(with: Data(json.utf8))) as? [Any] else { return nil }
        return entries.compactMap { entry in
            guard let entry = entry as? [String: Any], let data = try? JSONSerialization.data(withJSONObject: entry),
                  let kept = try? JSONDecoder().decode(KeptReference.self, from: data), kept.isValid else { return nil }
            return kept
        }
    }
}
