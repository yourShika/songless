import OpenMusicCore
import SwiftUI
import UIKit

/// Settings › Shortcuts & Action Button: the songless:// links a Shortcut's "Open URL" action can use, and recipes with
/// them. Tapping a link copies it.
struct ShortcutsHelpPage: View {
    @Environment(AppModel.self) private var model

    private static let titles: [LocalizedStringKey] = ["Controls", "Play Music", "Switches"]

    private struct Recipe: Identifiable {
        let id: String
        let symbol: String
        let title: LocalizedStringKey
        let steps: LocalizedStringKey
        var link: String { id }
    }

    private static let recipes = [
        Recipe(id: "songless://liked?shuffle=1", symbol: "alarm", title: "Wake up with music",
               steps: "In the Shortcuts app open Automation, tap + and choose Alarm, “Is Stopped” and “Run Immediately”. Add the action “Open URLs” with this link."),
        Recipe(id: "songless://resume", symbol: "car", title: "Music when the car connects",
               steps: "Automation, +, Bluetooth, your car, “Is Connected” and “Run Immediately”. Add “Open URLs” with this link: the music goes on where you stopped."),
        Recipe(id: "songless://sleep?minutes=30", symbol: "moon.zzz", title: "Fall asleep to music",
               steps: "Automation, +, Sleep Focus, “When Turning On” and “Run Immediately”. Add “Open URLs” with this link: the music stops after half an hour."),
        Recipe(id: "songless://downloads?shuffle=1", symbol: "button.programmable", title: "Downloads on the Action Button",
               steps: "Make a shortcut with the action “Open URLs” and this link. Then choose it in the iPhone's Settings under Action Button."),
    ]

    var body: some View {
        List {
            ForEach(Array(SonglessCommand.help.enumerated()), id: \.offset) { index, section in
                Section {
                    ForEach(section, id: \.link) { item in
                        Button { copy(item.link) } label: {
                            VStack(alignment: .leading, spacing: 3) {
                                Text(LocalizedStringKey(item.what)).foregroundStyle(.primary)
                                Text(verbatim: item.link).font(.footnote.monospaced()).foregroundStyle(.secondary)
                            }
                        }
                        .accessibilityHint("Copies the link")
                    }
                } header: {
                    Text(Self.titles[index])
                } footer: {
                    if index == SonglessCommand.help.count - 1 {
                        Text("In the Shortcuts app, make a shortcut with the action “Open URL” and one of these links, then put it on the Action Button, the Home Screen or ask Siri for it by its name. Songless playlists you play also show up as Siri Suggestions.")
                    }
                }
            }
            Section {
                ForEach(Self.recipes) { recipe in
                    Button { copy(recipe.link) } label: {
                        Label {
                            VStack(alignment: .leading, spacing: 4) {
                                Text(recipe.title).foregroundStyle(.primary)
                                Text(recipe.steps).font(.subheadline).foregroundStyle(.secondary)
                                Text(verbatim: recipe.link).font(.footnote.monospaced()).foregroundStyle(.secondary)
                            }
                        } icon: {
                            Image(systemName: recipe.symbol)
                        }
                    }
                    .accessibilityHint("Copies the link")
                }
            } header: {
                Text("Recipes")
            } footer: {
                Text("“Open URLs” opens Songless, so the iPhone has to be unlocked for it. Replace the link to play something else.")
            }
        }
        .navigationTitle("Shortcuts & Action Button")
    }

    private func copy(_ link: String) {
        UIPasteboard.general.string = link
        model.show(AppModel.Toast(text: String(localized: "Copied", bundle: .app), symbol: "doc.on.doc"))
    }
}
