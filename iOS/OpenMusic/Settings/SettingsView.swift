import OpenMusicCore
import SwiftUI
import YouTubeMusicKit

/// The pages Settings opens (`AppModel.settingsPath`).
enum SettingsRoute: Hashable {
    case provider(ProviderID)
    case diagnostics
    /// Playback, at When a Song Can't Play (the services' pages).
    case cantPlay
    case playback, crossfade, nowPlaying, about, backup, language, downloads, lyricsStyle, shortcuts, equalizer, accent, autoMode, suggestions
    /// What each version changed (About, or the update's "Show All Changes").
    case whatsNew
    /// Settings › Devices & Hub (Songless Hub).
    case hub
    /// Settings › Discord (status on the listener's Discord profile).
    case discord
}

struct SettingsView: View {
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    @State private var signingIn: ProviderID?

    var body: some View {
        @Bindable var model = model
        NavigationStack(path: $model.settingsPath) {
            Form {
                if let update = model.availableUpdate { UpdateSection(update: update) }
                Section {
                    ForEach(model.providers, id: \.id) { provider in
                        NavigationLink(value: SettingsRoute.provider(provider.id)) {
                            AccountRow(id: provider.id)
                        }
                    }
                } header: {
                    Text("Services").foregroundStyle(.secondaryText)
                } footer: {
                    // Only while it would help: signed in, the services' rows already say who is connected.
                    if !(model.provider(.youtubeMusic)?.isSignedIn ?? false) || !(model.provider(.soundcloud)?.isSignedIn ?? true) {
                        Text("YouTube Music and SoundCloud work without an account. Sign in to see your library and like songs.")
                            .foregroundStyle(.secondaryText)
                    }
                }
                Section {
                    NavigationLink(value: SettingsRoute.playback) {
                        SettingsTile(title: "Playback", symbol: "play.fill", color: .songless)
                    }
                    NavigationLink(value: SettingsRoute.crossfade) {
                        SettingsTile(title: "Transitions", symbol: "arrow.triangle.merge", color: .purple,
                                     value: transitionValue)
                    }
                    NavigationLink(value: SettingsRoute.equalizer) {
                        SettingsTile(title: "Equalizer", symbol: "slider.vertical.3", color: .indigo,
                                     value: Equalizer.shared.isOn ? Text(Equalizer.shared.preset.map { $0.title } ?? "Custom") : Text("Off"))
                    }
                    NavigationLink(value: SettingsRoute.nowPlaying) {
                        SettingsTile(title: "Now Playing", symbol: "play.rectangle.fill", color: .pink)
                    }
                    NavigationLink(value: SettingsRoute.autoMode) {
                        SettingsTile(title: "Auto Mode", symbol: "car.fill", color: .blue,
                                     value: model.autoMode.opens ? Text("On") : nil)
                    }
                    NavigationLink(value: SettingsRoute.suggestions) {
                        SettingsTile(title: "Suggestions", symbol: "wand.and.sparkles", color: .teal)
                    }
                    NavigationLink(value: SettingsRoute.downloads) {
                        SettingsTile(title: "Downloads", symbol: "arrow.down.circle.fill", color: .green,
                                     value: model.downloads.songs.isEmpty ? nil : Text(DownloadsFormat.size(model.downloads.totalBytes)))
                    }
                }
                Section {
                    PrivateSessionMenu()
                } footer: {
                    Text("While it's on, songs you play don't go to History, Stats or your Discord status.")
                        .foregroundStyle(.secondaryText)
                }
                Section {
                    NavigationLink(value: SettingsRoute.accent) {
                        SettingsTile(title: "Accent Color", symbol: "paintpalette.fill", color: .songless)
                    }
                    NavigationLink(value: SettingsRoute.language) {
                        SettingsTile(title: "Language", symbol: "globe", color: .blue,
                                     value: LanguageSettingsPage.name(of: model.language))
                    }
                }
                Section {
                    NavigationLink(value: SettingsRoute.backup) {
                        SettingsTile(title: "Backup", symbol: "externaldrive.fill", color: .orange)
                    }
                    NavigationLink(value: SettingsRoute.hub) {
                        SettingsTile(title: "Devices & Hub", symbol: "hifispeaker.2.fill", color: .teal,
                                     value: Text(model.hub?.isPaired == true ? "On" : "Off"))
                    }
                } footer: {
                    Text("Everything stays on this iPhone. Save a backup of your playlists and settings as a file, or pair with your own Songless Hub to see and control your other devices.")
                        .foregroundStyle(.secondaryText)
                }
                // Its own section: unlike the rows above, it sends what you play to Discord.
                if DiscordPresence.isAvailable {
                    Section {
                        NavigationLink(value: SettingsRoute.discord) {
                            SettingsTile(title: "Discord", symbol: "bubble.left.and.text.bubble.right.fill",
                                         color: Color(red: 0.345, green: 0.396, blue: 0.949),
                                         value: Text(model.discord?.isLinked == true ? "On" : "Off"))
                        }
                    } footer: {
                        Text("Shows the song you play on your Discord profile.")
                            .foregroundStyle(.secondaryText)
                    }
                }
                Section {
                    NavigationLink(value: SettingsRoute.shortcuts) {
                        SettingsTile(title: "Shortcuts & Action Button", symbol: "square.2.layers.3d.fill", color: .indigo)
                    }
                }
                Section {
                    // The Diagnostics Log is under About, with the other help.
                    NavigationLink(value: SettingsRoute.about) {
                        SettingsTile(title: "About \(ProductInfo.name)", symbol: "info", color: .gray)
                    }
                }
            }
            .navigationTitle("Settings")
            .navigationBarTitleDisplayMode(.inline)
            .navigationDestination(for: SettingsRoute.self) { route in
                switch route {
                case .hub: HubSettingsPage()
                case .discord: DiscordSettingsPage()
                case .provider(let id): ProviderSettingsPage(id: id, signIn: { signingIn = id })
                case .diagnostics: DiagnosticsPage()
                case .playback: PlaybackSettingsPage()
                case .cantPlay: PlaybackSettingsPage(opensCantPlay: true)
                case .crossfade: CrossfadeSettingsPage()
                case .nowPlaying: NowPlayingSettingsPage()
                case .about: AboutSettingsPage()
                case .whatsNew: ReleaseNotesPage()
                case .backup: BackupSettingsPage()
                case .language: LanguageSettingsPage()
                case .downloads: DownloadsSettingsPage()
                case .lyricsStyle: LyricsStyleSettingsPage()
                case .shortcuts: ShortcutsHelpPage()
                case .equalizer: EqualizerPage()
                case .accent: AccentSettingsPage()
                case .autoMode: AutoModeSettingsPage()
                case .suggestions: SuggestionsSettingsPage()
                }
            }
            .toolbar {
                ToolbarItem(placement: .confirmationAction) {
                    Button("Done", systemImage: "checkmark") { dismiss() }
                }
            }
        }
        .sheet(item: $signingIn) { id in
            if let provider = model.provider(id) {
                provider.makeSignInView {
                    signingIn = nil
                    model.signInFinished()
                }
                .sheetToasts()
                .presentationDetents(id == .spotify ? [.medium] : [.large])
            }
        }
    }
}

struct ServiceMark: View {
    let id: ProviderID
    var size: CGFloat = 30

    var body: some View {
        Image(systemName: id.markSymbol)
            .font(.system(size: size * 0.45, weight: .bold))
            .foregroundStyle(.white)
            .frame(width: size, height: size)
            .background(id.brandColor, in: .rect(cornerRadius: size * 0.24))
            .accessibilityHidden(true)
    }
}

extension SettingsView {
    /// What happens between songs now: Flow, the crossfade with its length, or nothing.
    fileprivate var transitionValue: Text {
        let settings = model.playback.settings
        return switch settings.transitionMode {
        case .none: Text("Off")
        case .crossfade: Text("Crossfade · \(Int(settings.crossfadeSeconds)) s")
        case .flow: settings.flowVersion == .experimental ? Text("\(Text("Flow")) · \(Text(verbatim: "Experimental"))") : Text("Flow")
        }
    }
}

private struct AccountRow: View {
    let id: ProviderID
    @Environment(AppModel.self) private var model

    var body: some View {
        HStack(spacing: 12) {
            ServiceMark(id: id)
            VStack(alignment: .leading, spacing: 1) {
                Text(id.displayName)
                status.font(.subheadline).foregroundStyle(.secondaryText).lineLimit(1)
            }
            if needsCheck {
                Spacer()
                Image(systemName: "exclamationmark.circle.fill")
                    .foregroundStyle(.orange)
                    .accessibilityLabel("Check your sign-in")
            }
        }
    }

    private var needsCheck: Bool { (model.provider(id) as? YouTubeMusicProvider)?.signInNeedsCheck == true }

    private var status: Text {
        switch model.provider(id)?.authStatus ?? .signedOut {
        case .signedIn(let info): Text(info.name)
        case .signingIn: Text("Signing in…")
        case .failed: Text("Couldn't sign in")
        case .signedOut: Text("Not signed in")
        }
    }
}

private struct ProviderSettingsPage: View {
    let id: ProviderID
    let signIn: () -> Void
    @Environment(AppModel.self) private var model
    @State private var checking = false
    @State private var asksToSignOut = false

    var body: some View {
        if let provider = model.provider(id) {
            Form {
                Section {
                    HStack(spacing: 14) {
                        ServiceMark(id: id, size: 48)
                        VStack(alignment: .leading, spacing: 2) {
                            if case .signedIn(let info) = provider.authStatus {
                                Text(info.name).font(.headline)
                                if let detail = info.detail { Text(detail).font(.subheadline).foregroundStyle(.secondaryText) }
                            } else {
                                Text(id.displayName).font(.headline)
                                Text("Not signed in").font(.subheadline).foregroundStyle(.secondaryText)
                            }
                        }
                    }
                    .padding(.vertical, 4)
                    if !provider.isSignedIn {
                        Button(signInTitle, action: signIn)
                    }
                    if case .failed(let message) = provider.authStatus {
                        Text(message).font(.footnote).foregroundStyle(.secondaryText)
                    }
                }
                // The sign-in stays after an answer that says nothing about it.
                if let youtube = provider as? YouTubeMusicProvider, youtube.signInNeedsCheck {
                    Section {
                        Button {
                            checking = true
                            Task {
                                await youtube.checkSignInAgain()
                                checking = false
                            }
                        } label: {
                            HStack {
                                Text("Check Again")
                                if checking { Spacer(); ProgressView() }
                            }
                        }
                        .disabled(checking)
                        if !youtube.signInCheckUnreadable { Button("Sign In Again", action: signIn) }
                    } header: {
                        Text("Check your sign-in").foregroundStyle(.secondaryText)
                    } footer: {
                        VStack(alignment: .leading, spacing: 4) {
                            if youtube.signInCheckUnreadable {
                                Text("YouTube changed something. Songless needs an update.")
                                Text("Your sign-in stays saved.")
                            } else {
                                Text("YouTube didn't confirm this sign-in. It stays saved. Check again, or sign in again if your library doesn't load.")
                            }
                        }
                        .foregroundStyle(.secondaryText)
                    }
                }
                provider.makeSettingsView()
                Section {
                    NavigationLink("When a Song Can't Play", value: SettingsRoute.cantPlay)
                }
                // Last and on its own, so it isn't tapped by accident; it asks first.
                if provider.isSignedIn {
                    Section {
                        Button("Sign Out", role: .destructive) { asksToSignOut = true }
                            .frame(maxWidth: .infinity)
                            .confirmationDialog("Sign out of \(id.displayName)?", isPresented: $asksToSignOut, titleVisibility: .visible) {
                                Button("Sign Out", role: .destructive) { model.signOut(id) }
                                Button("Cancel", role: .cancel) {}
                            } message: {
                                Text("Your Songless playlists and downloads stay.")
                            }
                    }
                }
            }
            .navigationTitle(id.displayName)
            .navigationBarTitleDisplayMode(.inline)
        }
    }

    private var signInTitle: LocalizedStringKey {
        switch id {
        case .youtubeMusic: "Sign In with Google"
        case .spotify: "Sign In to Spotify"
        case .soundcloud: "Sign In to SoundCloud"
        // Nothing to sign in to.
        case .local: ""
        }
    }
}


