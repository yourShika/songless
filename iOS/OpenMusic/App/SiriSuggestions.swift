import Foundation
import Intents
import OpenMusicCore

/// Songless playlists played here are offered to Siri Suggestions and the Shortcuts app ("Play Road Trip in
/// Songless"): each play donates an activity that opens the app on songless://playlist?name=…, so a suggestion or a
/// shortcut made from it plays the playlist again. The Siri actions are in iOS/OpenMusic/Intents.
extension AppModel {
    static let playPlaylistActivity = "dev.songless.play-playlist"

    func donate(_ mix: Mix) {
        let activity = NSUserActivity(activityType: Self.playPlaylistActivity)
        activity.title = String(localized: "Play \(mix.title)", bundle: .app)
        activity.suggestedInvocationPhrase = String(localized: "Play \(mix.title)", bundle: .app)
        activity.userInfo = ["name": mix.title]
        activity.persistentIdentifier = "mix:" + mix.id.uuidString
        activity.isEligibleForSearch = true
        activity.isEligibleForPrediction = true
        activity.becomeCurrent()
        donatedActivity = activity
    }

    /// A suggestion or shortcut made from a donated activity was used.
    func continueActivity(_ activity: NSUserActivity) {
        guard activity.activityType == Self.playPlaylistActivity, let name = activity.userInfo?["name"] as? String,
              var components = URLComponents(string: "songless://playlist") else { return }
        components.queryItems = [URLQueryItem(name: "name", value: name)]
        if let url = components.url { handle(url: url) }
    }
}
