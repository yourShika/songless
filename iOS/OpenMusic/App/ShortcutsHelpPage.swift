import AppIntents
import OpenMusicCore
import SwiftUI
import UIKit

/// Settings › Shortcuts & Action Button: what Siri understands, the songless:// links a Shortcut's "Open URL" action can use, and recipes:
/// with Songless's own actions when this build has them (they run with the iPhone locked), else with the links. Tapping a link copies it.
struct ShortcutsHelpPage: View {
    @Environment(AppModel.self) private var model

    private static let titles: [LocalizedStringKey] = ["Controls", "Play Music", "Switches"]

    private struct Recipe: Identifiable {
        let id: String
        let symbol: String
        let title: LocalizedStringKey
        let steps: LocalizedStringKey
        /// The same with a Songless action instead of the link: it runs with the iPhone locked, without opening the app
        /// (docs/siri.md). Used when this build has the actions (`hasSiriActions`).
        var withAction: LocalizedStringKey?
        var link: String { id }
    }

    private static let recipes = [
        Recipe(id: "songless://liked?shuffle=1", symbol: "alarm", title: "Wake up with music",
               steps: "In the Shortcuts app open Automation, tap + and choose Alarm, “Is Stopped” and “Run Immediately”. Add the action “Open URLs” with this link.",
               withAction: "In the Shortcuts app open Automation, tap + and choose Alarm, “Is Stopped” and “Run Immediately”. Add the Songless action “Play Liked Songs”."),
        Recipe(id: "songless://resume", symbol: "car", title: "Music when the car connects",
               steps: "Automation, +, Bluetooth, your car, “Is Connected” and “Run Immediately”. Add “Open URLs” with this link: the music goes on where you stopped.",
               withAction: "Automation, +, Bluetooth, your car, “Is Connected” and “Run Immediately”. Add the Songless action “Continue Playing”: the music goes on where you stopped."),
        // Auto Mode has to open the app: it keeps its link.
        Recipe(id: "songless://auto", symbol: "car.fill", title: "Auto Mode when the car connects",
               steps: "The same automation with this link: Songless opens with the large cover and buttons."),
        Recipe(id: "songless://sleep?minutes=30", symbol: "moon.zzz", title: "Fall asleep to music",
               steps: "Automation, +, Sleep Focus, “When Turning On” and “Run Immediately”. Add “Open URLs” with this link: the music stops after half an hour.",
               withAction: "Automation, +, Sleep Focus, “When Turning On” and “Run Immediately”. Add the Songless action “Set Sleep Timer” with 30 minutes: the music stops after half an hour."),
        Recipe(id: "songless://downloads?shuffle=1", symbol: "button.programmable", title: "Downloads on the Action Button",
               steps: "Make a shortcut with the action “Open URLs” and this link. Then choose it in the iPhone's Settings under Action Button.",
               withAction: "Make a shortcut with the Songless action “Play Downloads”. Then choose it in the iPhone's Settings under Action Button."),
    ]

    /// Some of the sentences in AppShortcuts.strings, in the language of the app.
    private static var sentences: [String] {
        ["Play music in ${applicationName}", "Play my liked songs in ${applicationName}", "Play my downloads in ${applicationName}",
         "Set the sleep timer in ${applicationName}", "Like this song in ${applicationName}", "What's playing in ${applicationName}"].map {
            Bundle.app.localizedString(forKey: $0, value: $0, table: "AppShortcuts").replacingOccurrences(of: "${applicationName}", with: "Songless")
        }
    }

    /// The index iOS finds the actions by is in this build (docs/siri.md).
    private static let hasSiriActions = Bundle.main.url(forResource: "Metadata", withExtension: "appintents") != nil

    var body: some View {
        @Bindable var search = model.systemSearch
        List {
            if Self.hasSiriActions {
                Section {
                    ForEach(Self.sentences, id: \.self) { Text(verbatim: "“\($0)”") }
                    ShortcutsLink().frame(maxWidth: .infinity)
                } header: {
                    Text("Siri")
                } footer: {
                    Text("Say it after “Hey Siri”, always with “Songless” in it. Asked to play music, Siri asks back what you want to hear: a song, an artist, an album or a playlist. Your Songless playlists and what you play most also work in one sentence. The language is the one Siri is set to.")
                }
            }
            Section {
                Toggle("Show in iPhone Search", isOn: $search.isOn)
            } footer: {
                Text("Swipe down on the Home Screen and type: your Songless playlists, downloaded albums and the artists you play most open right there. It stays on this iPhone, and is empty during a Private Session.")
            }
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
                        Text("In the Shortcuts app, make a shortcut with the action “Open URLs” and one of these links, then put it on the Action Button, the Home Screen or ask Siri for it by its name. Songless playlists you play also show up as Siri Suggestions.")
                    }
                }
            }
            Section {
                ForEach(Self.recipes) { recipe in
                    if Self.hasSiriActions, let withAction = recipe.withAction {
                        // Nothing to copy: the action is picked in the Shortcuts app.
                        Label {
                            VStack(alignment: .leading, spacing: 4) {
                                Text(recipe.title).foregroundStyle(.primary)
                                Text(withAction).font(.subheadline).foregroundStyle(.secondary)
                            }
                        } icon: {
                            Image(systemName: recipe.symbol)
                        }
                        .accessibilityElement(children: .combine)
                    } else {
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
                }
            } header: {
                Text("Recipes")
            } footer: {
                if Self.hasSiriActions {
                    Text("The Songless actions play with the iPhone locked, without opening the app. Auto Mode opens Songless, so the iPhone has to be unlocked for it.")
                } else {
                    Text("“Open URLs” opens Songless, so the iPhone has to be unlocked for it. Replace the link to play something else.")
                }
            }
        }
        .navigationTitle("Shortcuts & Action Button")
    }

    private func copy(_ link: String) {
        UIPasteboard.general.string = link
        model.show(AppModel.Toast(text: String(localized: "Copied", bundle: .app), symbol: "doc.on.doc"))
    }
}
