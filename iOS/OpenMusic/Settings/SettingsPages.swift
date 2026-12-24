import OpenMusicCore
import SwiftUI

/// A settings row as in the Settings app: a small colored tile with a white symbol, then the title.
struct SettingsTile: View {
    let title: LocalizedStringKey
    let symbol: String
    let color: Color
    var value: Text?

    var body: some View {
        HStack(spacing: 12) {
            Image(systemName: symbol)
                .font(.system(size: 15, weight: .semibold))
                .foregroundStyle(.white)
                .frame(width: 29, height: 29)
                .background(color.gradient, in: .rect(cornerRadius: 7))
            Text(title)
            if let value {
                Spacer()
                value.foregroundStyle(.secondaryText)
            }
        }
    }
}

// MARK: Playback

struct PlaybackSettingsPage: View {
    /// Opened from a service's page (`SettingsRoute.cantPlay`): at When a Song Can't Play.
    var opensCantPlay = false
    @Environment(AppModel.self) private var model

    var body: some View {
        ScrollViewReader { proxy in
            form.task {
                guard opensCantPlay else { return }
                // Once the rows are laid out. A little below the top, so that the section's title is in view.
                try? await Task.sleep(for: .milliseconds(80))
                proxy.scrollTo(CantPlaySections.first, anchor: UnitPoint(x: 0.5, y: 0.25))
            }
        }
        .navigationTitle("Playback")
    }

    private var form: some View {
        @Bindable var settings = model.playback.settings
        return Form {
            Section {
                Toggle("Autoplay", isOn: $settings.autoplay)
            } footer: {
                Text("When the queue ends, keep playing similar music.")
            }
            Section {
                Toggle("Sound Check", isOn: $settings.normalizeVolume)
            } footer: {
                Text("Plays songs at a similar volume.")
            }
            MainServiceSection()
            CantPlaySections()
            PlayedSongsSection()
            Section {
                EmptyView()
            } footer: {
                Text("Songless only takes the same version, never a remix or an 8D edit in its place. If there is none, the song is skipped and stays in the queue.")
            }
            Section {
                Menu {
                    SleepTimerChoices()
                } label: {
                    LabeledContent { sleepLabel } label: { Text("Sleep Timer") }.foregroundStyle(.primary)
                }
            } footer: {
                Text("Stops the music after a while, or at the end of the song.")
            }
        }
    }

    private var sleepLabel: Text {
        switch model.player.sleepTimer {
        case .off: Text("Off")
        case .endOfTrack: Text("End of Song")
        case .endOfList: Text("End of Playlist or Album")
        case .at(let date): Text("Until \(date, style: .time)")
        }
    }
}

/// Main Service and Only This Service (`MainService`).
private struct MainServiceSection: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        @Bindable var model = model
        Section {
            Picker("Main Service", selection: $model.mainServiceSaved) {
                Text("All Services").tag(MainService.allServices)
                ForEach(model.providers.map(\.id)) { Text($0.displayName).tag($0.rawValue) }
            }
        } header: {
            Text("Where Songs Come From")
        } footer: {
            Text("A song that several services have shows as this one's.")
        }
        if let chosen = ProviderID(service: model.mainServiceSaved) {
            Section {
                Toggle("Only This Service", isOn: $model.onlyMainService)
            } footer: {
                VStack(alignment: .leading, spacing: 8) {
                    Text("Home, New, search and suggestions show only this service. Your playlists, library, history and downloads stay.")
                    if chosen == .spotify, model.songSources.shownOnly.contains(.spotify) {
                        Text("Every song plays from where it does now: Spotify's from YouTube Music, the others from their own service.")
                    } else if chosen == .spotify {
                        Text("Songs from YouTube Music and SoundCloud still play from there. Spotify needs Premium, and Flow, Crossfade and the equalizer don't reach it.")
                    } else {
                        Text("Songs from other services play from here when it has them, otherwise from their own service.")
                    }
                }
            }
        }
    }
}

/// When a Song Can't Play: for each service, whether another one plays its songs (`SongSources`). The one place for it; the
/// services' own pages lead here.
private struct CantPlaySections: View {
    /// The first row, for `ScrollViewReader`.
    static let first = "cantPlay"
    @Environment(AppModel.self) private var model

    var body: some View {
        Section {
            SongSourceRow(service: .spotify).id(Self.first)
        } header: {
            VStack(alignment: .leading, spacing: 6) {
                Text("When a Song Can't Play")
                if let service = firstOfAll {
                    Text("“Only This Service” is on: songs play from \(service.displayName) first.")
                        .font(.footnote)
                        .foregroundStyle(.secondaryText)
                }
            }
        } footer: {
            Text("Playing from Spotify needs Premium and the open Spotify app.")
        }
        Section {
            SongSourceRow(service: .soundcloud)
        } footer: {
            Text("SoundCloud has only a preview of some songs, and some are protected or blocked there.")
        }
        Section {
            SongSourceRow(service: .youtubeMusic)
        } footer: {
            Text("Some songs are age-restricted, blocked or removed on YouTube.")
        }
    }

    /// Only This Service with one that other services' songs play from: it comes before what is chosen here.
    private var firstOfAll: ProviderID? {
        guard model.onlyMainService, let main = ProviderID(rawValue: model.mainServiceSaved), main != .spotify else { return nil }
        return main
    }
}

/// One service's choice. Its words are long ("SoundCloud, Then YouTube Music"): under the title, not beside it, so they fit in
/// every language and text size.
private struct SongSourceRow: View {
    let service: ProviderID
    @Environment(AppModel.self) private var model

    var body: some View {
        @Bindable var model = model
        Menu {
            Picker(selection: $model.songSources[service]) {
                ForEach(SongSources.choices(for: service), id: \.self) { words($0).tag($0) }
            } label: {
                title
            }
            .pickerStyle(.inline)
            .labelsHidden()
        } label: {
            HStack(spacing: 12) {
                VStack(alignment: .leading, spacing: 2) {
                    title.foregroundStyle(.primary)
                    words(model.songSources[service]).font(.subheadline).foregroundStyle(.secondaryText)
                }
                .multilineTextAlignment(.leading)
                Spacer(minLength: 0)
                Image(systemName: "chevron.up.chevron.down")
                    .font(.footnote.weight(.semibold))
                    .foregroundStyle(.secondaryText)
                    .accessibilityHidden(true)
            }
            .contentShape(.rect)
        }
        .accessibilityLabel(title)
        .accessibilityValue(words(model.songSources[service]))
    }

    private var title: Text {
        switch service {
        case .spotify: Text("Spotify Songs")
        case .soundcloud: Text("SoundCloud Songs")
        case .youtubeMusic: Text("YouTube Music Songs")
        case .local: Text("Your Files")
        }
    }

    private func words(_ choice: SongSources.Choice) -> Text {
        switch (service, choice) {
        case (_, .always): Text("Always YouTube Music")
        case (.spotify, .copyIfNeeded): Text("Spotify, Then YouTube Music")
        case (.spotify, .only): Text("Spotify Only")
        case (.soundcloud, .copyIfNeeded): Text("SoundCloud, Then YouTube Music")
        case (.soundcloud, .only): Text("SoundCloud Only")
        case (.youtubeMusic, .copyIfNeeded): Text("YouTube Music, Then SoundCloud")
        case (.youtubeMusic, .only): Text("YouTube Music Only")
        case (.local, _): Text("Your Files")
        }
    }
}

/// The sleep timer's lengths, End of Song and End of Playlist or Album: in Settings › Playback and in Now Playing's menu.
struct SleepTimerChoices: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        let player = model.player
        ForEach(PlaybackSettings.sleepTimerPresets, id: \.self) { minutes in
            Button("\(minutes) Minutes") {
                model.playback.settings.sleepTimerMinutes = minutes
                player.setSleepTimer(minutes: Double(minutes))
            }
        }
        Button("End of Song") { player.setSleepTimerEndOfTrack() }
            .disabled(player.current == nil)
        Button("End of Playlist or Album") { player.setSleepTimerEndOfList() }
            .disabled(player.current == nil)
        if player.sleepTimer != .off {
            Divider()
            Button("Turn Off", role: .destructive) { player.cancelSleepTimer() }
        }
    }
}

/// Now Playing's menu: Sleep Timer, and while it runs what is left ("Stops in 12 min") or when it stops.
struct SleepTimerMenu: View {
    @Environment(AppModel.self) private var model

    private var title: String {
        switch model.player.sleepTimer {
        case .off: String(localized: "Sleep Timer", bundle: .app)
        case .endOfTrack: String(localized: "Sleep Timer", bundle: .app) + ": " + String(localized: "End of Song", bundle: .app)
        case .endOfList: String(localized: "Sleep Timer", bundle: .app) + ": " + String(localized: "End of Playlist or Album", bundle: .app)
        case .at:
            String(localized: "Stops in \(Int(max(1, ((model.player.sleepTimerRemaining ?? 0) / 60).rounded(.up)))) min", bundle: .app)
        }
    }

    var body: some View {
        Menu {
            SleepTimerChoices()
        } label: {
            Label(title, systemImage: model.player.sleepTimer == .off ? "moon.zzz" : "moon.zzz.fill")
        }
    }
}

// MARK: Crossfade

extension PlaybackSettings {
    /// None, Crossfade or Flow, read from the two settings behind it. Reading changes nothing.
    var transitionMode: TransitionMode { TransitionMode(flow: flow, crossfadeSeconds: crossfadeSeconds) }

    /// Picks one. The crossfade's length comes back when it's picked again.
    func pick(_ mode: TransitionMode) {
        guard mode != transitionMode else { return }
        let defaults = UserDefaults.standard, lastKey = "playback.crossfadeLast"
        if crossfadeSeconds >= 1 { defaults.set(crossfadeSeconds, forKey: lastKey) }
        let next = mode.settings(crossfadeSeconds: crossfadeSeconds, last: defaults.double(forKey: lastKey))
        if next.crossfadeSeconds != crossfadeSeconds { crossfadeSeconds = next.crossfadeSeconds }
        if next.flow != flow { flow = next.flow }
    }
}

extension TransitionMode {
    var title: LocalizedStringKey {
        switch self {
        case .none: "None"
        case .crossfade: "Crossfade"
        case .flow: "Flow"
        }
    }

    var detail: LocalizedStringKey {
        switch self {
        case .none: "The next song starts when this one is over."
        case .crossfade: "The end of one song overlaps the start of the next."
        case .flow: "Songs flow into each other like a mix, on the beat."
        }
    }
}

/// Settings › Transitions: one choice, and below it only what belongs to that choice.
struct CrossfadeSettingsPage: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        @Bindable var settings = model.playback.settings
        let mode = settings.transitionMode
        Form {
            Section {
                ForEach(TransitionMode.allCases, id: \.self) { choice in
                    Button {
                        withAnimation { settings.pick(choice) }
                    } label: {
                        HStack(spacing: 14) {
                            VStack(alignment: .leading, spacing: 2) {
                                Text(choice.title).foregroundStyle(.primary)
                                Text(choice.detail).font(.footnote).foregroundStyle(.secondaryText)
                            }
                            Spacer()
                            if mode == choice {
                                Image(systemName: "checkmark").fontWeight(.semibold).foregroundStyle(.tint)
                            }
                        }
                        .contentShape(.rect)
                    }
                    .accessibilityAddTraits(mode == choice ? .isSelected : [])
                }
            } header: {
                Text("Transition")
            }
            if mode == .flow { FlowSettingsSection() }
            if mode == .crossfade {
                crossfadeSections(settings)
            }
            // (Flow Experimental has this switch among its advanced ones.)
            if mode != .none, mode != .flow || settings.flowVersion == .classic {
                Section {
                    Toggle(GaplessAlbumsText.title, isOn: $settings.gaplessAlbums)
                } footer: {
                    Text(GaplessAlbumsText.detail)
                }
            }
            Section {
                Toggle("Fade on Play & Pause", isOn: $settings.fadeOnPause)
            } footer: {
                Text("Softens starting and stopping.")
            }
            Section {
                Toggle("Skip Silence", isOn: $settings.skipSilence)
            } footer: {
                Text("Songs start where their sound starts, and the next song (or the crossfade) begins where a long quiet ending starts. Works for YouTube Music, SoundCloud and downloaded songs; songs playing in Spotify aren't affected.")
            }
            Section {
                Toggle("Soft Next", isOn: $settings.softNext)
            } footer: {
                Text(verbatim: softNextText(mode))
            }
        }
        .navigationTitle("Transitions")
    }

    private func softNextText(_ mode: TransitionMode) -> String {
        let text = String(localized: "Next fades the next song in over two seconds when it is already loaded. Otherwise it changes at once.", bundle: .app)
        guard mode == .flow else { return text }
        return text + " " + String(localized: "With Flow, the song you leave goes out through a filter while the next one opens up.", bundle: .app)
    }

    @ViewBuilder private func crossfadeSections(_ settings: PlaybackSettings) -> some View {
        @Bindable var settings = settings
        Section {
            VStack(alignment: .leading, spacing: 8) {
                LabeledContent("Length") {
                    Text("\(Int(settings.crossfadeSeconds)) s").monospacedDigit().foregroundStyle(.secondaryText)
                }
                Slider(value: $settings.crossfadeSeconds, in: 1...PlaybackSettings.crossfadeRange.upperBound, step: 1) {
                    Text("Crossfade")
                } minimumValueLabel: {
                    Text("1 s").font(.caption).foregroundStyle(.secondaryText)
                } maximumValueLabel: {
                    Text("12 s").font(.caption).foregroundStyle(.secondaryText)
                }
                .accessibilityValue("\(Int(settings.crossfadeSeconds)) seconds")
            }
            .padding(.vertical, 4)
        } footer: {
            Text("How long the end of one song overlaps the start of the next.")
        }
        Section {
            ForEach(CrossfadeCurve.allCases, id: \.self) { curve in
                Button {
                    settings.crossfadeCurve = curve
                } label: {
                    HStack(spacing: 14) {
                        CurvePreview(curve: curve)
                            .frame(width: 44, height: 28)
                        VStack(alignment: .leading, spacing: 2) {
                            Text(curve.title).foregroundStyle(.primary)
                            Text(curve.detail).font(.footnote).foregroundStyle(.secondaryText)
                        }
                        Spacer()
                        if settings.crossfadeCurve == curve {
                            Image(systemName: "checkmark").fontWeight(.semibold).foregroundStyle(.tint)
                        }
                    }
                }
                .accessibilityAddTraits(settings.crossfadeCurve == curve ? .isSelected : [])
            }
        } header: {
            Text("Style")
        }
    }
}

/// The curve drawn small: the outgoing song in gray, the incoming one in the accent color.
private struct CurvePreview: View {
    let curve: CrossfadeCurve

    var body: some View {
        Canvas { context, size in
            func path(_ value: (Double) -> Float) -> Path {
                var p = Path()
                for i in 0...24 {
                    let x = Double(i) / 24
                    let point = CGPoint(x: x * size.width, y: (1 - Double(value(x))) * (size.height - 3) + 1.5)
                    if i == 0 { p.move(to: point) } else { p.addLine(to: point) }
                }
                return p
            }
            context.stroke(path { curve.gains(at: $0).outgoing }, with: .color(.gray.opacity(0.7)), lineWidth: 2)
            context.stroke(path { curve.gains(at: $0).incoming }, with: .color(.songless), lineWidth: 2)
        }
        .accessibilityHidden(true)
    }
}

// MARK: Now Playing

struct NowPlayingSettingsPage: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        @Bindable var model = model
        Form {
            Section {
                Toggle("Canvas", isOn: $model.canvasEnabled)
            } footer: {
                Text("Loops a few seconds of the song's music video behind Now Playing. Each clip is kept on the phone, so it shows at once next time.")
            }
            SoundPictureSettingsSection()
            Section {
                NavigationLink(value: SettingsRoute.lyricsStyle) {
                    LabeledContent("Lyrics Style") { Text(model.lyricsStyle.title) }
                }
            } footer: {
                Text("How the full lyrics move from line to line.")
            }
            LyricsLookSection()
            LyricsSettingsSections()
            Section {
                Toggle("Lyrics on the Lock Screen", isOn: $model.lockScreenLyrics)
            } footer: {
                Text("The line being sung shows where the artist does: on the lock screen, in the Dynamic Island and on a car's display.")
            }
            Section {
                Toggle("Song-Colored Progress Bar", isOn: $model.songColoredProgress)
            } footer: {
                Text("The progress bar takes a color from the song's cover, bright enough to stand out. Off, it is white.")
            }
            Section {
                Toggle("Clean Up Song Titles", isOn: $model.cleanTitles)
            } footer: {
                Text("Hides tags such as (Official Video) or [Lyrics] in song titles. The songs themselves stay the same.")
            }
            Section {
                Picker("Keep Screen On", selection: $model.keepScreenOnMinutes) {
                    ForEach(ScreenKeeper.choices, id: \.self) { minutes in
                        Text(minutes == 0 ? "Off" : minutes == ScreenKeeper.always ? "Always" : minutes == 60 ? "1 Hour" : "\(minutes) Minutes").tag(minutes)
                    }
                }
                Toggle("Also While Lyrics Are Shown", isOn: $model.keepScreenOnWithLyrics)
            } footer: {
                Text(model.keepScreenOnMinutes == ScreenKeeper.always
                     ? "While music plays with Songless open, the screen stays on and never dims."
                     : "While music plays, the screen stays on for this long after your last touch, then dims, and a minute later Auto-Lock turns it off. With Now Playing open it stays on.")
            }
        }
        .navigationTitle("Now Playing")
    }
}

/// Lyrics Size and Lyrics Alignment of the full lyrics, as on Windows (`LyricsLook`).
private struct LyricsLookSection: View {
    @AppStorage(LyricsLook.sizeKey) private var size = "medium"
    @AppStorage(LyricsLook.alignKey) private var align = "left"

    var body: some View {
        Section {
            Picker("Lyrics Size", selection: $size) {
                Text("Small").tag("small")
                Text("Medium").tag("medium")
                Text("Large").tag("large")
                Text("Extra Large").tag("huge")
            }
            Picker("Lyrics Alignment", selection: $align) {
                Text("Left").tag("left")
                Text("Centered").tag("center")
            }
        }
    }
}

// MARK: Language

/// System, then each language named in its own language, with a checkmark on the choice (`AppLanguage`).
struct LanguageSettingsPage: View {
    @Environment(AppModel.self) private var model
    private static let choices = [""] + AppLanguage.codes

    /// The choice's name for Settings: System in the language in use, a language in its own.
    static func name(of code: String) -> Text {
        switch code {
        case "en": Text(verbatim: "English")
        case "de": Text(verbatim: "Deutsch")
        case "pl": Text(verbatim: "Polski")
        default: Text("System")
        }
    }

    var body: some View {
        Form {
            Section {
                ForEach(Self.choices, id: \.self) { code in
                    Button {
                        model.language = code
                    } label: {
                        HStack(spacing: 14) {
                            VStack(alignment: .leading, spacing: 2) {
                                Self.name(of: code).foregroundStyle(.primary)
                                if code.isEmpty {
                                    Text("Follows your iPhone's language.").font(.footnote).foregroundStyle(.secondaryText)
                                }
                            }
                            Spacer()
                            if model.language == code {
                                Image(systemName: "checkmark").fontWeight(.semibold).foregroundStyle(.tint)
                            }
                        }
                        .contentShape(.rect)
                    }
                    .accessibilityAddTraits(model.language == code ? .isSelected : [])
                }
            } footer: {
                Text("Some text changes after Songless restarts. You can also choose the language in the Settings app, under Apps › Songless.")
            }
        }
        .navigationTitle("Language")
    }
}

// MARK: About

struct AboutSettingsPage: View {
    @Environment(AppModel.self) private var model
    @State private var checking = false
    @State private var result: UpdateCheck.Result?

    var body: some View {
        Form {
            if let update = model.availableUpdate { UpdateSection(update: update) }
            Section {
                VStack(spacing: 10) {
                    SonglessSymbol().frame(width: 84, height: 84)
                    Text(ProductInfo.name).font(.title2.weight(.semibold))
                    Text("Version \(Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "1.0")")
                        .font(.subheadline).foregroundStyle(.secondaryText)
                }
                .frame(maxWidth: .infinity)
                .padding(.vertical, 8)
            }
            Section {
                Button(action: check) {
                    HStack {
                        SettingsTile(title: "Check for Updates", symbol: "arrow.triangle.2.circlepath", color: .blue)
                        Spacer()
                        if checking { ProgressView() }
                    }
                    .contentShape(.rect)
                }
                .buttonStyle(.plain)
                .disabled(checking)
                NavigationLink(value: SettingsRoute.whatsNew) {
                    SettingsTile(title: "What's New", symbol: "sparkles", color: .purple)
                }
            } footer: {
                VStack(alignment: .leading, spacing: 4) {
                    switch result {
                    case .upToDate?: Text("Songless is up to date.")
                    case .failed?: Text("Couldn't check for updates")
                    case .found(let version)?: Text("Songless \(version) is available")
                    case nil: EmptyView()
                    }
                    if let checked = model.updateCheckedAt {
                        Text("Last checked \(checked.formatted(.dateTime.day().month().hour().minute().locale(model.locale)))")
                    }
                }
                .foregroundStyle(.secondaryText)
            }
            Section {
                Text("YouTube Music, Spotify and SoundCloud in one player, with your own playlists across all of them. No account of ours, no server of ours: everything stays on your phone, or on a server you run yourself.")
            }
            Section {
                // The person behind Songless.
                Link(destination: URL(string: "https://github.com/yourShika")!) {
                    SettingsTile(title: "Made by yourShika", symbol: "person.crop.circle.fill", color: .songless)
                }
            }
            Section {
                NavigationLink(value: SettingsRoute.diagnostics) {
                    SettingsTile(title: "Diagnostics Log", symbol: "list.bullet.rectangle.fill", color: .gray)
                }
            } footer: {
                Text("The Diagnostics Log shows what Songless asked Spotify, YouTube and SoundCloud and what came back, to find out why a song didn't play.")
            }
            Section {
                Link(destination: URL(string: "https://github.com/yourShika/songless")!) {
                    SettingsTile(title: "Source Code", symbol: "chevron.left.forwardslash.chevron.right", color: .gray)
                }
            } footer: {
                Text("Open source under the MIT License. Songless began as a fork of OpenMusic (© 2026 The OpenMusic Authors, MIT). Lyrics come from the services or LRCLIB.")
            }
        }
        .navigationTitle("About")
    }

    private func check() {
        checking = true
        Task {
            result = await model.checkForUpdate(force: true)
            checking = false
            switch result {
            case .upToDate?: AccessibilityNotification.Announcement(String(localized: "Songless is up to date.", bundle: .app)).post()
            case .failed?: AccessibilityNotification.Announcement(String(localized: "Couldn't check for updates", bundle: .app)).post()
            case .found(let version)?: AccessibilityNotification.Announcement(String(localized: "Songless \(version) is available", bundle: .app)).post()
            case nil: break
            }
        }
    }
}
