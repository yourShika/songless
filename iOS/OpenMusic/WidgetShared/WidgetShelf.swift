import Foundation

/// What the Home Screen widget shows (iOS/Widget), handed over in the App Group container that the app and the widget
/// share: the app writes it (`AppModel.followWidget`), the widget only reads. Compiled into both targets.
nonisolated struct WidgetSnapshot: Codable, Equatable, Sendable {
    var title: String?
    var artist: String?
    var playing = false
    /// While it plays: about when the song is over. With no word from the app by then (it was ended), the widget shows it
    /// paused instead of playing on forever.
    var endsAt: Date?
    /// The song whose cover lies in `WidgetShelf.coverURL`.
    var coverID: String?
    /// The words in the app's language, which the widget can't know: Play, Pause, Next, Previous, Your Mix, Continue
    /// Listening.
    var words: [String: String] = [:]

    func word(_ key: String) -> String { words[key] ?? key }
}

nonisolated enum WidgetShelf {
    static let kind = "nowPlaying"

    /// The App Group. AltStore signs it under a name of its own and writes that into the app's Info.plist (ALTAppGroups);
    /// the widget looks there too, in the app around it.
    static let group: String = {
        var bundles = [Bundle.main]
        if Bundle.main.bundleURL.pathExtension == "appex",
           let app = Bundle(url: Bundle.main.bundleURL.deletingLastPathComponent().deletingLastPathComponent()) {
            bundles.append(app)
        }
        for bundle in bundles {
            if let groups = bundle.object(forInfoDictionaryKey: "ALTAppGroups") as? [String], let first = groups.first { return first }
        }
        return "group.dev.openmusic.OpenMusicMobile"
    }()

    static var folder: URL? { FileManager.default.containerURL(forSecurityApplicationGroupIdentifier: group) }
    static var coverURL: URL? { folder?.appendingPathComponent("widget-cover.jpg") }
    private static var snapshotURL: URL? { folder?.appendingPathComponent("widget.json") }

    static func read() -> WidgetSnapshot? {
        guard let url = snapshotURL, let data = try? Data(contentsOf: url) else { return nil }
        return try? JSONDecoder().decode(WidgetSnapshot.self, from: data)
    }

    /// False when there is no shared container (the app was signed without the group).
    @discardableResult
    static func write(_ snapshot: WidgetSnapshot) -> Bool {
        guard let url = snapshotURL, let data = try? JSONEncoder().encode(snapshot) else { return false }
        return (try? data.write(to: url, options: .atomic)) != nil
    }
}
