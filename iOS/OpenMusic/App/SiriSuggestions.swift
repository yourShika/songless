import Foundation
import Intents
import OpenMusicCore

/// What is played here is offered to Siri Suggestions and the Shortcuts app ("Play Road Trip in Songless"): each play
/// donates an activity that opens the app on a songless:// link, so a suggestion or a shortcut made from it plays the
/// same again. Nothing is donated during a Private Session. The Siri actions are in iOS/OpenMusic/Intents.
extension AppModel {
    static let playPlaylistActivity = "dev.songless.play-playlist"
    /// Everything else: the link is in `userInfo`.
    static let playLinkActivity = "dev.songless.play-link"

    func donate(_ mix: Mix) {
        donate(Self.playPlaylistActivity, title: mix.title, info: ["name": mix.title], id: "mix:" + mix.id.uuidString)
    }

    /// Liked songs, downloads, a service's playlist and an artist. Songless playlists come from `donate(_ mix:)`.
    func donate(_ context: PlaybackContext?) {
        guard let context, let link = DonatedLink.link(for: context.donatable) else { return }
        donate(Self.playLinkActivity, title: context.title, info: ["link": link], id: "link:" + link)
    }

    private func donate(_ type: String, title: String, info: [String: String], id: String) {
        guard !privateSession.isOn else { return }
        let activity = NSUserActivity(activityType: type)
        activity.title = String(localized: "Play \(title)", bundle: .app)
        activity.suggestedInvocationPhrase = String(localized: "Play \(title)", bundle: .app)
        activity.userInfo = info
        activity.persistentIdentifier = id
        activity.isEligibleForSearch = true
        activity.isEligibleForPrediction = true
        activity.becomeCurrent()
        donatedActivity = activity
    }

    /// A suggestion or shortcut made from a donated activity was used.
    func continueActivity(_ activity: NSUserActivity) {
        if activity.activityType == Self.playLinkActivity {
            // Only what Songless itself donates: a link that plays, nothing that opens a page or a web address.
            if let link = activity.userInfo?["link"] as? String, let url = URL(string: link), DonatedLink.isPlayable(url) { handle(url: url) }
            return
        }
        guard activity.activityType == Self.playPlaylistActivity, let name = activity.userInfo?["name"] as? String,
              var components = URLComponents(string: "songless://playlist") else { return }
        components.queryItems = [URLQueryItem(name: "name", value: name)]
        if let url = components.url { handle(url: url) }
    }
}

private extension PlaybackContext {
    var donatable: DonatedLink.Source? {
        switch kind {
        case .likedSongs: .liked
        case .library where id == "downloads": .downloads
        case .playlist: provider.map { .playlist(name: title, service: $0) }
        case .artist: .artist(name: title)
        default: nil
        }
    }
}
