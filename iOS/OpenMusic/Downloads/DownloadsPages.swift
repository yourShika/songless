import OpenMusicCore
import SwiftUI

enum DownloadsFormat {
    static func size(_ bytes: Int64) -> String {
        ByteCountFormatter.string(fromByteCount: bytes, countStyle: .file)
    }

    /// "12 songs · 84 MB".
    static func summary(_ count: Int, _ bytes: Int64) -> String {
        let songs = count == 1 ? String(localized: "1 song", bundle: .app) : String(localized: "\(count) songs", bundle: .app)
        return songs + " · " + size(bytes)
    }
}

/// Library's Downloads row: a green tile, the count and size.
struct DownloadsRow: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        NavigationLink(value: Route.downloads) { Self.label(model) }
            .listRowBackground(Color.clear)
    }

    static func label(_ model: AppModel) -> some View {
        let downloads = model.downloads
        let waiting = downloads.waiting.count
        return HStack(spacing: 14) {
            ColorTile(symbol: "arrow.down.circle.fill", color: .green)
            VStack(alignment: .leading, spacing: 1) {
                Text("Downloads").font(.title3.weight(.medium))
                if !downloads.songs.isEmpty || waiting > 0 {
                    Text(waiting == 0 ? DownloadsFormat.summary(downloads.songs.count, downloads.totalBytes)
                                                   : String(localized: "\(waiting) downloading", bundle: .app))
                        .font(.subheadline)
                        .foregroundStyle(.secondaryText)
                }
            }
            Spacer(minLength: 0)
            if downloads.isOffline {
                Image(systemName: "wifi.slash").foregroundStyle(.secondaryText).accessibilityLabel("Offline")
            }
        }
        .padding(.vertical, 3)
        .contentShape(.rect)
    }
}

/// Library › Downloads: the saved songs (they play offline), what is still downloading, swipe to remove.
struct DownloadsPage: View {
    @Environment(AppModel.self) private var model
    @Environment(\.colorScheme) private var scheme
    /// Cancel All was tapped, but a setting that is on would download the songs again: asks what to do with it.
    @State private var askCancelAll = false

    var body: some View {
        let downloads = model.downloads
        let songs = downloads.songs
        let waiting = downloads.waiting
        List {
            header(songs)
                .listRowBackground(Color.clear)
                .listRowSeparator(.hidden)
                .listRowInsets(EdgeInsets(top: 8, leading: Metrics.gutter, bottom: 14, trailing: Metrics.gutter))
            if downloads.isOffline {
                Label("You're offline. Downloaded songs still play.", systemImage: "wifi.slash")
                    .font(.subheadline)
                    .foregroundStyle(.secondaryText)
                    .listRowBackground(Color.clear)
            }
            SmartDownloadsRow()
            if !waiting.isEmpty {
                Section {
                    ForEach(waiting) { track in
                        WaitingRow(track: track)
                            .listRowBackground(Color.clear)
                            .swipeActions {
                                Button("Cancel", role: .destructive) { downloads.cancel(track) }
                            }
                    }
                } header: {
                    HStack {
                        Text("Downloading")
                        Spacer()
                        if waiting.count > 1 {
                            Button("Cancel All") {
                                let again = downloads.queueAgain
                                if again.kept.isEmpty, !again.liked { cancelAll() } else { askCancelAll = true }
                            }
                                .font(.subheadline.weight(.semibold))
                                .textCase(nil)
                        }
                    }
                }
            }
            if !downloads.failures.isEmpty {
                Section {
                    ForEach(downloads.failures, id: \.track.id) { failure in
                        FailedRow(track: failure.track, message: failure.message)
                            .listRowBackground(Color.clear)
                            .swipeActions {
                                Button("Remove", systemImage: "xmark", role: .destructive) { downloads.dismissFailure(failure.track) }
                                Button("Try Again", systemImage: "arrow.clockwise") { downloads.download([failure.track]) }
                                    .tint(.green)
                            }
                    }
                } header: {
                    HStack {
                        Text("Couldn't Download")
                        Spacer()
                        Button("Try All Again") { downloads.download(downloads.failures.map(\.track)) }
                            .font(.subheadline.weight(.semibold))
                            .textCase(nil)
                    }
                }
            }
            if songs.isEmpty && waiting.isEmpty && downloads.failures.isEmpty {
                TileUnavailableView(title: "No Downloads", symbol: "arrow.down.circle.fill", color: .green,
                                    message: Text("Choose Download in a song's menu to save it on this iPhone. Downloaded songs play without a connection."))
                .frame(minHeight: 320)
                .listRowBackground(Color.clear)
                .listRowSeparator(.hidden)
            } else if !songs.isEmpty {
                Section {
                    ForEach(Array(songs.enumerated()), id: \.element.id) { index, song in
                        VStack(alignment: .leading, spacing: 2) {
                            SongRow(track: song.track, subtitle: song.track.artistLine, service: song.track.provider) { play(songs, from: index) }
                            if downloads.holdsAnotherVersion(song) {
                                // It isn't played. Download in the song's menu, or a swipe, gets the song itself.
                                Label("This download holds another version of the song.", systemImage: "exclamationmark.triangle")
                                    .font(.caption)
                                    .foregroundStyle(.secondaryText)
                                    .padding(.leading, 58)
                            } else if let source = song.source {
                                Label(DownloadedSong.sourceLabel(source), systemImage: "arrow.triangle.swap")
                                    .font(.caption)
                                    .foregroundStyle(.secondaryText)
                                    .padding(.leading, 58)
                            }
                            if downloads.smart.isSmart(song.track) {
                                Label("Smart Download", systemImage: "sparkles")
                                    .font(.caption)
                                    .foregroundStyle(.secondaryText)
                                    .padding(.leading, 58)
                            }
                            if let device = HubSession.fromDevice(song.fromDevice) {
                                Label(device, systemImage: "arrow.down.circle")
                                    .font(.caption)
                                    .foregroundStyle(.secondaryText)
                                    .padding(.leading, 58)
                            }
                        }
                        .listRowBackground(Color.clear)
                        .swipeActions {
                            Button("Remove", systemImage: "trash", role: .destructive) { downloads.remove(song.track) }
                            if downloads.holdsAnotherVersion(song), downloads.standing(song.track) != .waiting {
                                Button("Download", systemImage: "arrow.down.circle") { downloads.download([song.track]) }.tint(.green)
                            }
                        }
                    }
                }
            }
        }
        .listStyle(.plain)
        .scrollContentBackground(.hidden)
        .background { ColorWash(color: .green) }
        .collapsingTitle(String(localized: "Downloads", bundle: .app), after: 70)
        .navigationTitle("Downloads")
        .navigationBarTitleDisplayMode(.inline)
        .alert("Cancel All Downloads?", isPresented: $askCancelAll) {
            Button("Cancel and Turn Off", role: .destructive) { cancelAll(turnOff: true) }
            Button("Cancel Downloads Only") { cancelAll() }
            Button("Keep Downloading", role: .cancel) {}
        } message: {
            Text("This is on, so the songs would download again later: \(stillOn)")
        }
    }

    /// The settings that would queue the waiting songs again.
    private var stillOn: String {
        let again = model.downloads.queueAgain
        var names = again.kept.map { collection in
            let title = collection.item?.title ?? collection.mix.flatMap { model.mixes.mix($0)?.title } ?? ""
            let setting = collection.isAlbum ? String(localized: "Keep Offline", bundle: .app) : String(localized: "Keep Downloaded", bundle: .app)
            return title.isEmpty ? setting : "\(setting) (\(title))"
        }
        if again.liked { names.append(String(localized: "Download Liked Songs", bundle: .app)) }
        return names.joined(separator: ", ")
    }

    /// The green tile, "Downloads" large, how many and how big, and Play / Shuffle.
    private func header(_ songs: [DownloadedSong]) -> some View {
        let downloads = model.downloads
        let context = Self.context
        return VStack(alignment: .leading, spacing: 16) {
            HStack(spacing: 16) {
                ColorTile(symbol: "arrow.down.circle.fill", color: .green, size: 72)
                VStack(alignment: .leading, spacing: 4) {
                    Text("Downloads")
                        .font(.largeTitle.bold())
                        .lineLimit(1)
                        .minimumScaleFactor(0.7)
                        .accessibilityAddTraits(.isHeader)
                    if !songs.isEmpty {
                        Text(DownloadsFormat.summary(songs.count, downloads.totalBytes))
                            .font(.subheadline.weight(.semibold))
                            .foregroundStyle(.secondaryText)
                    }
                }
            }
            if !songs.isEmpty {
                TintedPlayButtons(
                    tint: PageTint(palette: nil, scheme: scheme),
                    isCurrentPlaying: model.player.currentContext == context && model.player.isPlaying,
                    play: {
                        if model.togglesHere(model.player.currentContext == context) { model.player.togglePlayPause() } else { play(songs) }
                    },
                    shuffle: { play(songs, shuffled: true) }
                )
            }
        }
    }

    private static var context: PlaybackContext {
        PlaybackContext(kind: .library, id: "downloads", title: String(localized: "Downloads", bundle: .app))
    }

    /// Stops every waiting download; Undo puts them back. `turnOff`: also what would queue them again.
    private func cancelAll(turnOff: Bool = false) {
        let downloads = model.downloads
        let again: (kept: [KeptCollection], liked: Bool) = turnOff ? downloads.queueAgain : ([], false)
        for collection in again.kept { downloads.stopKeeping(collection) }
        if again.liked { downloads.downloadLiked = false }
        let stopped = downloads.cancelAll()
        model.show(AppModel.Toast(text: String(localized: "Downloads cancelled", bundle: .app), symbol: "xmark.circle", undo: {
            downloads.putBack(stopped)
            for collection in again.kept { downloads.keep(collection, tracks: []) }
            if again.liked { downloads.downloadLiked = true }
        }))
    }

    private func play(_ songs: [DownloadedSong], from index: Int? = nil, shuffled: Bool? = nil) {
        model.play(songs.map(\.track), startAt: index, shuffled: shuffled, from: Self.context)
    }
}

private struct WaitingRow: View {
    let track: Track
    @Environment(AppModel.self) private var model

    var body: some View {
        HStack(spacing: 12) {
            ArtworkView(artwork: track.artwork, points: 48, placeholder: "music.note")
                .frame(width: 48, height: 48)
                .clipShape(.rect(cornerRadius: 6))
            VStack(alignment: .leading, spacing: 4) {
                Text(track.displayTitle).lineLimit(1)
                switch model.downloads.phase(track) {
                case .downloading(let fraction)?:
                    ProgressView(value: fraction).tint(.green)
                    if let device = model.downloads.comesFrom(track) {
                        Text(device).font(.caption).foregroundStyle(.secondaryText)
                    }
                case .failed(let message)?:
                    Text(message).font(.caption).foregroundStyle(.red).lineLimit(2)
                default:
                    Group {
                        if model.downloads.isOutOfSpace {
                            Text("Not enough space on this iPhone")
                        } else if let until = model.downloads.pausedUntil, until > .now {
                            Text("YouTube asked for a break: downloads go on at \(until.formatted(Date.FormatStyle(date: .omitted, time: .shortened, locale: AppLanguage.locale)))")
                        } else if model.downloads.isExpensive && !model.downloads.overCellular {
                            Text("Waiting for Wi-Fi")
                        } else {
                            Text("Waiting")
                        }
                    }
                    .font(.caption)
                    .foregroundStyle(.secondaryText)
                }
            }
            .frame(maxWidth: .infinity, alignment: .leading)
            .accessibilityElement(children: .combine)
            RowButton(symbol: "xmark", label: String(localized: "Cancel download of \(track.displayTitle)", bundle: .app)) { model.downloads.cancel(track) }
        }
        .padding(.vertical, 4)
    }
}

/// The button at the end of a Downloads row, so cancelling and trying again need no swipe.
private struct RowButton: View {
    let symbol: String
    let label: String
    let action: () -> Void

    var body: some View {
        Button(action: action) {
            Image(systemName: symbol)
                .font(.body.weight(.semibold))
                .foregroundStyle(.secondaryText)
                .frame(width: 44, height: 44)
                .contentShape(.rect)
        }
        // Only the button itself reacts, not the whole row.
        .buttonStyle(.borderless)
        .accessibilityLabel(Text(verbatim: label))
    }
}

/// A song that couldn't be downloaded, and why, with Try Again.
private struct FailedRow: View {
    let track: Track
    let message: String
    @Environment(AppModel.self) private var model

    var body: some View {
        HStack(spacing: 12) {
            ArtworkView(artwork: track.artwork, points: 48, placeholder: "music.note")
                .frame(width: 48, height: 48)
                .clipShape(.rect(cornerRadius: 6))
            VStack(alignment: .leading, spacing: 4) {
                Text(track.displayTitle).lineLimit(1)
                Text(message).font(.caption).foregroundStyle(.red).lineLimit(2)
            }
            .frame(maxWidth: .infinity, alignment: .leading)
            .accessibilityElement(children: .combine)
            RowButton(symbol: "arrow.clockwise", label: String(localized: "Try downloading \(track.displayTitle) again", bundle: .app)) {
                model.downloads.download([track])
            }
        }
        .padding(.vertical, 4)
    }
}

/// Settings › Downloads.
struct DownloadsSettingsPage: View {
    @Environment(AppModel.self) private var model
    @State private var confirmRemoveAll = false

    var body: some View {
        @Bindable var downloads = model.downloads
        Form {
            Section {
                Toggle("Saved Only", isOn: $downloads.savedOnly)
            } footer: {
                Text("Only downloaded songs play, as when you're offline, and nothing downloads. For a flight, abroad or when data runs short.")
            }
            Section {
                Toggle("Download Liked Songs", isOn: $downloads.downloadLiked)
                Toggle("Download over Cellular", isOn: $downloads.overCellular)
            } footer: {
                Text("Download Liked Songs saves every song you like, and the ones you liked before, from all signed-in services, a few at a time. Without Download over Cellular they wait for Wi-Fi; songs you download yourself always start. Spotify songs are saved from YouTube Music, as Spotify's own audio can't be saved.")
            }
            Section {
                NavigationLink { SmartDownloadsPage() } label: {
                    LabeledContent("Smart Downloads") { Text(verbatim: String(localized: downloads.smart.isOn ? "On" : "Off", bundle: .app)) }
                }
            } footer: {
                Text("Keep what you'll probably hear next offline, up to a limit")
            }
            Section {
                LabeledContent("Storage Used", value: DownloadsFormat.size(downloads.totalBytes))
                LabeledContent("Songs", value: "\(downloads.songs.count)")
                NavigationLink("Show Downloads") { DownloadsPage() }
            }
            Section {
                Button("Remove All Downloads", role: .destructive) { confirmRemoveAll = true }
                    .disabled(downloads.songs.isEmpty && downloads.waiting.isEmpty)
            }
        }
        .navigationTitle("Downloads")
        .confirmationDialog("Remove All Downloads?", isPresented: $confirmRemoveAll, titleVisibility: .visible) {
            Button("Remove All Downloads", role: .destructive) { model.downloads.removeAll() }
        } message: {
            Text("The saved songs, their lyrics and Canvas clips are deleted from this iPhone. Your liked songs and playlists stay.")
        }
    }
}

/// A page that couldn't load. Offline it says so and points to the downloads, which still play.
struct LoadFailedView: View {
    let message: String
    let retry: () -> Void
    @Environment(AppModel.self) private var model

    var body: some View {
        if model.downloads.isOffline {
            TileUnavailableView(title: "You're Offline", symbol: "wifi.slash", color: .orange,
                                message: Text("Downloaded songs play without a connection.")) {
                if !model.downloads.songs.isEmpty {
                    Button { model.open(.downloads) } label: { Text("Show Downloads").onAccentLabel() }
                        .buttonStyle(.glassProminent)
                        .tint(Color.songless)
                }
                Button("Try Again", action: retry)
                    .buttonStyle(.glass)
            }
        } else {
            TileUnavailableView(title: "Couldn't Load", symbol: "wifi.exclamationmark", color: .red, message: Text(message)) {
                Button("Try Again", action: retry)
                    .buttonStyle(.glass)
            }
        }
    }
}
