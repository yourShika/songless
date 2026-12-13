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
        donate(Self.playPlaylistActivity, title: mix.title, info: ["name": mix.title], id: "mix:" + mix.id.uuidString, from: nil)
    }

    /// Liked songs, downloads, a service's playlist and an artist. Songless playlists come from `donate(_ mix:)`.
    func donate(_ context: PlaybackContext?) {
        guard let context, let link = DonatedLink.link(for: context.donatable) else { return }
        donate(Self.playLinkActivity, title: context.title, info: ["link": link], id: "link:" + link, from: context.provider)
    }

    private func donate(_ type: String, title: String, info: [String: String], id: String, from provider: ProviderID?) {
        guard !privateSession.isOn, !player.isPrivate else { return }
        let activity = NSUserActivity(activityType: type)
        activity.title = String(localized: "Play \(title)", bundle: .app)
        activity.suggestedInvocationPhrase = String(localized: "Play \(title)", bundle: .app)
        activity.userInfo = info
        // Without this, iOS's search hands the activity back without its values.
        activity.requiredUserInfoKeys = Set(info.keys)
        activity.persistentIdentifier = id
        activity.isEligibleForSearch = systemSearch.isOn
        activity.isEligibleForPrediction = true
        activity.becomeCurrent()
        donatedActivity = activity
        if let provider { systemSearch.donated(id, from: provider) }
    }

    /// A suggestion or shortcut made from a donated activity was used.
    func continueActivity(_ activity: NSUserActivity) {
        if activity.activityType == Self.playLinkActivity {
            // Only what Songless itself donates: a link that plays, nothing that opens a page or a web address.
            guard let link = activity.userInfo?["link"] as? String, let url = URL(string: link), DonatedLink.isPlayable(url) else { return }
            if let playlist = DonatedLink.playlist(in: url) { Task { await play(donated: playlist, link: url) } } else { handle(url: url) }
            return
        }
        guard activity.activityType == Self.playPlaylistActivity, let name = activity.userInfo?["name"] as? String,
              let url = DonatedLink.link("playlist", ["name": name]).flatMap(URL.init(string:)) else { return }
        handle(url: url)
    }

    /// A service's playlist that was played before: that very one, and only when it can't be had one of its name.
    private func play(donated playlist: Playlist, link: URL) async {
        await readyToPlay()
        guard var answer = await start(.playlist(playlist), shuffled: false) else { return }
        if !answer.worked, downloads.isOnline, let command = SonglessCommand.parse(link) {
            guard let other = await run(command) else { return }
            if other.worked { answer = other }
        }
        show(Toast(text: answer.text, symbol: answer.symbol), seconds: answer.worked ? 2 : 4)
    }
}

private extension PlaybackContext {
    var donatable: DonatedLink.Source? {
        switch kind {
        case .likedSongs: .liked
        case .library where id == "downloads": .downloads
        case .playlist: provider.map { .playlist(name: title, service: $0, id: id) }
        case .artist: .artist(name: title)
        default: nil
        }
    }
}
