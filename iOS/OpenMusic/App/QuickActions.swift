import OpenMusicCore
import UIKit

/// The actions on the app's icon, held down: Continue Listening, Your Mix, Liked Songs (shuffled) and Search, the same four
/// as on Android (`OfferShortcuts` in AppModel.More.cs). Each is a songless:// link and goes where every link goes
/// (`AppModel.handle(url:)`), which waits until the app has started. Set at every launch, in the app's own language.
enum QuickActions {
    private static let link = "songlessLink"

    @MainActor
    static func offer() {
        UIApplication.shared.shortcutItems = [
            item("continue", String(localized: "Continue Listening", bundle: .app), "play.fill", "songless://continue"),
            item("mix", String(localized: "Your Mix", bundle: .app), "sparkles", "songless://yourmix"),
            item("liked", String(localized: "Liked Songs", bundle: .app), "heart.fill", "songless://liked?shuffle=1"),
            item("search", String(localized: "Search", bundle: .app), "magnifyingglass", "songless://search"),
        ]
    }

    private static func item(_ type: String, _ title: String, _ symbol: String, _ url: String) -> UIApplicationShortcutItem {
        UIApplicationShortcutItem(type: "dev.openmusic.songless.\(type)", localizedTitle: title, localizedSubtitle: nil,
                                  icon: UIApplicationShortcutIcon(systemImageName: symbol), userInfo: [link: url as NSString])
    }

    /// The link a chosen action stands for.
    static func url(of item: UIApplicationShortcutItem) -> URL? {
        (item.userInfo?[link] as? String).flatMap(URL.init(string:))
    }

    @MainActor
    static func run(_ item: UIApplicationShortcutItem) -> Bool {
        guard let url = url(of: item) else { return false }
        AppModel.shared.handle(url: url)
        return true
    }
}

/// Takes the action chosen on the icon while Songless runs; at a cold start it comes with the scene's connection
/// (`SonglessAppDelegate`). SwiftUI keeps its own scene handling and passes on what it doesn't handle itself.
final class QuickActionScene: NSObject, UIWindowSceneDelegate {
    func windowScene(_ windowScene: UIWindowScene, performActionFor shortcutItem: UIApplicationShortcutItem,
                     completionHandler: @escaping (Bool) -> Void) {
        completionHandler(QuickActions.run(shortcutItem))
    }
}
