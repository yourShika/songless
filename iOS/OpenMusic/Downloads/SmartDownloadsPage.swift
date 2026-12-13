import OpenMusicCore
import SwiftUI

/// Settings › Downloads › Smart Downloads (also from Library › Downloads): the switch, what it's doing, the limit with
/// what is used of it, which songs, and the playlists. Windows: SettingsPage.Smart.cs.
struct SmartDownloadsPage: View {
    @Environment(AppModel.self) private var model
    @State private var confirmRemove = false

    var body: some View {
        @Bindable var smart = model.downloads.smart
        let songs = smart.songs
        Form {
            Section {
                Toggle("Smart Downloads", isOn: $smart.isOn)
            } footer: {
                Text("Saves songs you'll probably want to hear, one every few minutes: only on Wi-Fi, and only while the iPhone is charging or has at least 30% battery. When the limit is reached, songs saved this way make room for others. Songs you download yourself always stay.")
            }
            // Also while only a kept smart playlist is saved.
            if smart.runs {
                Section {
                    SmartDownloadsMeter()
                    Picker("Limit", selection: $smart.limit) {
                        ForEach(SmartDownloads.limits, id: \.self) { Text(verbatim: "\($0) GB").tag($0) }
                    }
                }
            }
            if smart.isOn {
                Section {
                    // Your Mix only while it is made (Settings › Suggestions).
                    ForEach(SmartDownloads.Source.allCases.filter { $0 != .dailyMix || model.suggestions.makesMix }, id: \.self) { source in
                        Toggle(isOn: Binding(get: { smart.sources.contains(source) }, set: { smart.set(source, $0) })) { Text(verbatim: name(of: source)) }
                    }
                } header: {
                    Text("Songs to Keep")
                }
                if smart.sources.contains(.playlists) {
                    Section {
                        ForEach(smart.playlists, id: \.key) { playlist in
                            VStack(alignment: .leading, spacing: 2) {
                                Text(verbatim: playlist.title)
                                Text(verbatim: playlist.provider?.displayName ?? String(localized: "Songless Playlist", bundle: .app))
                                    .font(.caption).foregroundStyle(.secondaryText)
                            }
                            .accessibilityElement(children: .combine)
                        }
                        .onDelete { offsets in
                            var left = smart.playlists
                            left.remove(atOffsets: offsets)
                            smart.set(left)
                        }
                        NavigationLink("Choose Playlists") { SmartPlaylistsPicker() }
                    } header: {
                        Text("Chosen Playlists")
                    } footer: {
                        Text("Their most played, liked and newest songs.")
                    }
                }
            }
            if !songs.isEmpty {
                Section {
                    Button("Remove Smart Downloads", role: .destructive) { confirmRemove = true }
                        .confirmationDialog("Remove Smart Downloads?", isPresented: $confirmRemove, titleVisibility: .visible) {
                            Button("Remove Smart Downloads", role: .destructive) { smart.removeAll() }
                        } message: {
                            Text("The songs saved this way are deleted, and Smart Downloads is turned off. Songs you downloaded yourself stay.")
                        }
                } footer: {
                    if !smart.runs { Text(verbatim: DownloadsFormat.summary(songs.count, songs.reduce(0) { $0 + $1.bytes })) }
                }
            }
        }
        .navigationTitle("Smart Downloads")
        .navigationBarTitleDisplayMode(.inline)
    }

    private func name(of source: SmartDownloads.Source) -> String {
        switch source {
        case .next: String(localized: "What Plays Next", bundle: .app)
        case .played: String(localized: "Most Played Songs", bundle: .app)
        case .dailyMix: String(localized: "Your Mix", bundle: .app)
        case .liked: String(localized: "Newest Liked Songs", bundle: .app)
        case .playlists: String(localized: "Chosen Playlists", bundle: .app)
        }
    }
}

/// What Smart Downloads use of their limit, as a bar, and what they're doing.
struct SmartDownloadsMeter: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        let smart = model.downloads.smart
        let songs = smart.songs
        let bytes = songs.reduce(0) { $0 + $1.bytes }
        let limit = "\(smart.limit) GB"
        VStack(alignment: .leading, spacing: 6) {
            ProgressView(value: min(1, Double(bytes) / Double(smart.limitBytes))).tint(Color.songless).accessibilityHidden(true)
            Text(verbatim: String(localized: "\(DownloadsFormat.size(bytes)) of \(limit) used", bundle: .app)
                 + (songs.isEmpty ? "" : " · " + (songs.count == 1 ? String(localized: "1 song", bundle: .app) : String(localized: "\(songs.count) songs", bundle: .app))))
                .font(.subheadline)
            if let words = Self.words(smart.state) {
                Text(verbatim: words).font(.caption).foregroundStyle(.secondaryText)
            }
        }
        .padding(.vertical, 4)
        .accessibilityElement(children: .combine)
    }

    /// What it's doing or waiting for; nil when it's off.
    static func words(_ state: SmartDownloader.State) -> String? {
        func clock(_ date: Date) -> String { date.formatted(Date.FormatStyle(date: .omitted, time: .shortened, locale: AppLanguage.locale)) }
        return switch state {
        case .off: nil
        case .offline: String(localized: "Waiting for the internet connection", bundle: .app)
        case .cellular: String(localized: "Waiting for Wi-Fi", bundle: .app)
        case .battery: String(localized: "Waits until the battery is charging or above 30%", bundle: .app)
        case .busy: String(localized: "Your own downloads go first", bundle: .app)
        case .upToDate: String(localized: "Everything is up to date", bundle: .app)
        case .nothing: String(localized: "Nothing to save yet. Play or like songs, or choose playlists.", bundle: .app)
        case .noSpace: String(localized: "Not enough free storage. 2 GB always stay free.", bundle: .app)
        case .botCheck(let until): String(localized: "YouTube asked for a break. It goes on at \(clock(until)) or later.", bundle: .app)
        case .resting(let until): String(localized: "Paused until \(clock(until))", bundle: .app)
        case .waiting(let next?): String(localized: "Next song at \(clock(next))", bundle: .app)
        case .waiting(nil): String(localized: "Getting ready", bundle: .app)
        case .loading(let title): String(localized: "Saving “\(title)”", bundle: .app)
        }
    }
}

/// The listener's Songless playlists and the ones on the services, with a check mark each.
private struct SmartPlaylistsPicker: View {
    @Environment(AppModel.self) private var model
    @State private var found: [(service: ProviderID, playlists: [KeptReference])] = []
    @State private var loading = true

    var body: some View {
        let smart = model.downloads.smart
        let mixes = model.mixes.sorted.filter { model.lists.canStayDownloaded($0.id) }.map { KeptReference(kind: .mix, providerID: $0.id.uuidString, title: $0.title) }
        let listed = Set((mixes + found.flatMap(\.playlists)).map(\.key))
        // Chosen ones that aren't listed (a service couldn't be asked) can still be taken out.
        let others = loading ? [] : smart.playlists.filter { !listed.contains($0.key) }
        List {
            if !mixes.isEmpty {
                Section { rows(mixes, smart) } header: { Text("Songless Playlists") }
            }
            ForEach(found, id: \.service) { group in
                Section { rows(group.playlists, smart) } header: { Text(verbatim: group.service.displayName) }
            }
            if !others.isEmpty {
                Section { rows(others, smart) } header: { Text("Chosen Playlists") }
            }
            if loading { ProgressView().frame(maxWidth: .infinity, minHeight: 44) }
            if !loading, mixes.isEmpty, found.isEmpty, others.isEmpty { Text("No Playlists").foregroundStyle(.secondaryText) }
        }
        .navigationTitle("Choose Playlists")
        .navigationBarTitleDisplayMode(.inline)
        .task {
            guard loading else { return }
            for provider in model.libraryProviders {
                let playlists = await model.libraryPlaylists(provider).filter { !$0.isLikedSongs }
                    .map { KeptReference(kind: .playlist, provider: $0.provider, providerID: $0.providerID, title: $0.title) }
                if !playlists.isEmpty { found.append((provider.id, playlists)) }
            }
            loading = false
        }
    }

    private func rows(_ playlists: [KeptReference], _ smart: SmartDownloader) -> some View {
        ForEach(playlists, id: \.key) { playlist in
            let chosen = smart.playlists.contains { $0.key == playlist.key }
            Button {
                smart.set(chosen ? smart.playlists.filter { $0.key != playlist.key } : smart.playlists + [playlist])
            } label: {
                HStack {
                    Text(verbatim: playlist.title).foregroundStyle(.primary)
                    Spacer()
                    if chosen { Image(systemName: "checkmark").foregroundStyle(Color.songless).fontWeight(.semibold) }
                }
                .frame(minHeight: 32)
                .contentShape(.rect)
            }
            .accessibilityAddTraits(chosen ? .isSelected : [])
        }
    }
}

/// Library › Downloads: Smart Downloads, what they use and what they're doing, or what they are while they're off.
struct SmartDownloadsRow: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        let smart = model.downloads.smart
        NavigationLink {
            SmartDownloadsPage()
        } label: {
            VStack(alignment: .leading, spacing: 4) {
                Label("Smart Downloads", systemImage: "sparkles").fontWeight(.medium)
                if smart.runs || !smart.record.songs.isEmpty {
                    SmartDownloadsMeter()
                } else {
                    Text("Keep what you'll probably hear next offline, up to a limit").font(.subheadline).foregroundStyle(.secondaryText)
                }
            }
        }
        .listRowBackground(Color.clear)
    }
}
