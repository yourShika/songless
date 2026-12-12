import Foundation
import Intents
import OpenMusicCore

/// Songless playlists played here are offered to Siri Suggestions and the Shortcuts app ("Play Road Trip in
/// Songless"): each play donates an activity that opens the app on songless://playlist?name=…, so a suggestion or a
/// shortcut made from it plays the playlist again. (App Intents need a Mac build step this app's Linux build lacks.)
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

import SwiftUI
import UIKit

/// Settings › Shortcuts & Action Button: the songless:// links a Shortcut's "Open URL" action can use. Tapping one
/// copies it.
struct ShortcutsHelpPage: View {
    @Environment(AppModel.self) private var model

    private let commands: [(String, LocalizedStringKey)] = [
        ("songless://toggle", "Play or pause"),
        ("songless://play", "Play"),
        ("songless://pause", "Pause"),
        ("songless://next", "Next song"),
        ("songless://previous", "Previous song"),
        ("songless://like", "Like the song that's playing"),
        ("songless://playlist?name=Road%20Trip", "Play a Songless playlist by name (add &shuffle=1 to shuffle)"),
        ("songless://open?url=", "Open a Spotify, YouTube or SoundCloud link (put the link after url=)"),
    ]

    var body: some View {
        List {
            Section {
                ForEach(commands, id: \.0) { link, what in
                    Button {
                        UIPasteboard.general.string = link
                        model.show(AppModel.Toast(text: String(localized: "Copied", bundle: .app), symbol: "doc.on.doc"))
                    } label: {
                        VStack(alignment: .leading, spacing: 3) {
                            Text(what).foregroundStyle(.primary)
                            Text(verbatim: link).font(.footnote.monospaced()).foregroundStyle(.secondary)
                        }
                    }
                }
            } footer: {
                Text("In the Shortcuts app, make a shortcut with the action “Open URL” and one of these links, then put it on the Action Button, the Home Screen or ask Siri for it by its name. Songless playlists you play also show up as Siri Suggestions.")
            }
        }
        .navigationTitle("Shortcuts & Action Button")
    }
}
