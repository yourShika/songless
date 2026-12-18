import SwiftUI

/// Settings › Discord: link the listener's Discord account to show what Songless plays on their profile.
struct DiscordSettingsPage: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        Form {
            if let discord = model.discord, DiscordPresence.isAvailable {
                Section {
                    LabeledContent("Status") { Text(Self.label(for: discord.phase, linked: discord.isLinked)) }
                    if case .failed(let message) = discord.phase {
                        Text(verbatim: message).font(.footnote).foregroundStyle(.secondaryText)
                    }
                    if discord.isLinked {
                        Button("Disconnect Discord", role: .destructive) { discord.unlink() }
                    } else {
                        Button("Connect Discord") { discord.link() }
                            .disabled(discord.phase == .signingIn)
                    }
                } footer: {
                    Text("While Songless plays, your Discord profile shows the song, its artist and cover, and the time left. You sign in through the Discord app; Songless may only set your status there. Songless sends Discord nothing while it's paused.")
                        .foregroundStyle(.secondaryText)
                }
                if discord.isLinked {
                    Section {
                        Toggle("Lyrics in the Status", isOn: Binding(get: { discord.showsLyrics }, set: { discord.showsLyrics = $0 }))
                    } footer: {
                        Text("When a song has synced lyrics, the line being sung shows under the title, short lines a few at a time. The artist then shows on the cover.")
                            .foregroundStyle(.secondaryText)
                    }
                }
            } else {
                Section {
                    Text("Discord isn't part of this build of Songless.")
                }
            }
        }
        .navigationTitle("Discord")
    }

    static func label(for phase: DiscordPresence.Phase, linked: Bool) -> LocalizedStringKey {
        switch phase {
        case .off: linked ? "Connecting…" : "Not connected"
        case .signingIn: "Signing in…"
        case .connecting: "Connecting…"
        case .ready: "Connected"
        case .failed: "Not connected"
        }
    }
}
