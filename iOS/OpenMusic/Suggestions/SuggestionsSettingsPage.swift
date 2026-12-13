import OpenMusicCore
import SwiftUI

/// Settings › Suggestions: what Songless shows on Home by itself, and the songs and artists it doesn't suggest any more.
/// Windows: SettingsPage.Suggestions.cs.
struct SuggestionsSettingsPage: View {
    @Environment(AppModel.self) private var model
    @State private var confirmAll = false

    var body: some View {
        @Bindable var suggestions = model.suggestions
        let (artists, songs) = suggestions.blockedList
        Form {
            Section {
                Toggle("Continue Listening", isOn: $suggestions.showsContinue)
            } header: {
                Text("On Home").foregroundStyle(.secondaryText)
            } footer: {
                Text("The last albums, playlists and queues, with the song and the place in it. Nothing is loaded for it.")
            }
            Section {
                Toggle("Your Mix", isOn: $suggestions.makesMix)
            } footer: {
                Text("New every day: songs you know, and about a third that are new to you, from every service. Made once a day with a few lookups.")
            }
            Section {
                Toggle("Finds", isOn: $suggestions.keepsFinds)
            } footer: {
                Text("Keeps songs that were suggested to you and that you heard to the end.")
            }
            Section {
                Toggle("Release Radar", isOn: $suggestions.watchesReleases)
                if suggestions.watchesReleases {
                    Toggle("Notify About New Releases", isOn: Binding(get: { suggestions.tellsReleases }, set: { suggestions.setTellsReleases($0) }))
                }
            } footer: {
                VStack(alignment: .leading, spacing: 4) {
                    Text("New albums and singles of the artists you hear and follow. Songless looks once a day, a few artists at a time.")
                    if suggestions.watchesReleases {
                        Text("The iPhone shows a notification when Release Radar found something, once a day at most.")
                    }
                }
            }
            Section {
                ForEach(artists) { row($0, title: $0.name ?? "", detail: String(localized: "Artist", bundle: .app)) }
                ForEach(songs) { row($0, title: $0.song?.displayTitle ?? "", detail: $0.song?.artistLine ?? "") }
                if artists.count + songs.count > 1 {
                    Button("Suggest All Again") { confirmAll = true }
                        .confirmationDialog("Suggest all of them again?", isPresented: $confirmAll, titleVisibility: .visible) {
                            Button("Suggest All Again") { suggestions.unblockAll() }
                            Button("Cancel", role: .cancel) {}
                        } message: {
                            Text("Every song and artist on the list can be suggested again, also on the devices that share a hub with this one.")
                        }
                }
            } header: {
                Text("Not Suggested").foregroundStyle(.secondaryText)
            } footer: {
                if artists.isEmpty && songs.isEmpty {
                    Text("Nothing here. Choose Don't Suggest Again in the menu of a song or an artist, and radio, Shuffle & Discover, Your Mix and Release Radar leave it out.")
                } else {
                    Text("Radio, Shuffle & Discover, Your Mix, Finds and Release Radar leave these out. Your own playlists play them as ever.")
                }
            }
        }
        .navigationTitle("Suggestions")
        .navigationBarTitleDisplayMode(.inline)
    }

    private func row(_ blocked: SuggestionCenter.Blocked, title: String, detail: String) -> some View {
        HStack(spacing: 12) {
            Group {
                if let song = blocked.song {
                    ArtworkView(artwork: song.artwork, points: 40)
                } else {
                    Image(systemName: "music.mic").foregroundStyle(.secondaryText).frame(width: 40, height: 40).background(.fill.tertiary)
                }
            }
            .frame(width: 40, height: 40)
            .clipShape(.rect(cornerRadius: 5))
            .accessibilityHidden(true)
            VStack(alignment: .leading, spacing: 1) {
                Text(title).lineLimit(1)
                Text(detail).font(.subheadline).foregroundStyle(.secondaryText).lineLimit(1)
            }
            Spacer(minLength: 8)
            Button("Suggest Again") { model.suggestions.unblock(blocked.id) }
                .font(.subheadline)
                .buttonStyle(.borderless)
                .frame(minHeight: 44)
                .accessibilityLabel(Text(verbatim: String(localized: "Suggest Again", bundle: .app) + ": " + title))
        }
    }
}
