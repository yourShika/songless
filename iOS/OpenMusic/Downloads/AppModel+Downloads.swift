import Foundation
import OpenMusicCore
import SoundCloudKit
import SwiftUI
import YouTubeMusicKit

extension AppModel {
    /// Connects the download center to the services and the player: what to download, where a downloaded song
    /// plays from, and what happens offline.
    func installDownloads() {
        player.beforeLoad = { [weak self] track in
            guard let self else { return .play(track) }
            let downloads = self.downloads
            if let song = DownloadStore.shared.song(DownloadCenter.songID(track)) {
                // Its own audio: the engine plays the file. A YouTube Music copy (Spotify, SoundCloud previews) plays
                // when offline; online the song's own service plays it, and the copy steps in if it can't.
                if song.source != nil, !downloads.isOnline || track.extra["substituteFor"] != nil {
                    return .play(song.playableTrack)
                }
                return .play(track)
            }
            if !downloads.isOnline {
                return .unavailable(String(localized: "You're offline, and this song isn't downloaded.", bundle: .app))
            }
            return .play(track)
        }
        // Without a network a song that isn't downloaded waits where it is, and goes on once there is one again.
        player.connectionChanged(online: downloads.isOnline)
        downloads.onPathChange = { [weak self] online in self?.player.connectionChanged(online: online) }
        player.onAutoplayFailure = { [weak self] in
            guard let self else { return }
            let player = self.player
            self.show(Toast(text: String(localized: "Autoplay couldn't load more songs.", bundle: .app), symbol: "exclamationmark.triangle.fill",
                            undo: { player.retryAutoplay() }, action: String(localized: "Try Again", bundle: .app)), seconds: 10)
        }
    }

    /// Starts the saved downloads and Download Liked Songs once the services restored their sign-ins.
    func startDownloads() {
        // Songs added to a kept Songless playlist (here or on another device) download too.
        mixes.onSaved = { [weak self] in
            guard let self, self.downloads.kept.contains(where: { $0.mix != nil }) else { return }
            self.downloads.syncKept(force: true)
        }
        downloads.start(hooks: DownloadCenter.Hooks(
            plan: { [weak self] track in
                guard let self else { throw CancellationError() }
                return try await self.downloadPlan(for: track)
            },
            lyrics: { [weak self] track in
                guard let self else { return nil }
                do { return .some(try await self.lyrics(for: track)) } catch { return nil }
            },
            canvas: { [weak self] track in
                if case .file(let url)? = await self?.canvas(for: track) { return url }
                return nil
            },
            likedSongs: { [weak self] in await self?.allLikedSongs() ?? [] },
            keptTracks: { [weak self] collection in await self?.keptTracks(collection) },
            report: { [weak self] text in
                self?.show(Toast(text: text, symbol: "exclamationmark.triangle.fill"), seconds: 4)
            }
        ))
    }

    /// The audio to save for a song: its own (YouTube Music, SoundCloud), or its YouTube Music copy (Spotify, whose
    /// audio is protected, and SoundCloud songs it only previews, only has protected, or can't play here), or its
    /// SoundCloud copy (YouTube Music songs YouTube refuses for good: age-restricted, removed).
    private func downloadPlan(for track: Track) async throws -> (DownloadPlan, Track?) {
        let youtube = providers.first { $0.id == .youtubeMusic } as? YouTubeMusicProvider
        switch track.provider {
        case .youtubeMusic:
            guard let youtube else { throw ProviderError.notSupported("YouTube Music") }
            do {
                return (try await youtube.streamResolver.downloadPlan(for: track), nil)
            } catch {
                // Age-restricted or removed on YouTube: the SoundCloud copy, if there is one.
                guard let copy = try await soundCloudDownload(of: track, error: error) else { throw error }
                return (copy.0, copy.1)
            }
        case .soundcloud:
            if let soundcloud = providers.first(where: { $0.id == .soundcloud }) as? SoundCloudProvider {
                do {
                    return (try await soundcloud.streamResolver.downloadPlan(for: track), nil)
                } catch where !Self.soundCloudNeedsStandIn(track, error) {
                    throw error
                } catch {}
            }
        case .spotify:
            break
        }
        guard let youtube, let match = await youtube.matchSong(track) else {
            throw ProviderError.unplayable(String(localized: "No YouTube Music copy of this song was found.", bundle: .app))
        }
        let source = DownloadCenter.original(of: match).1 ?? match
        return (try await youtube.streamResolver.downloadPlan(for: source), source)
    }

    /// Every liked song of every signed-in service, page by page (at most 50 pages each).
    private func allLikedSongs() async -> [Track] {
        var all: [Track] = []
        for provider in libraryProviders where provider.capabilities.contains(.like) {
            var continuation: String?
            var pages = 0
            repeat {
                guard let page = try? await provider.library(.likedSongs, continuation: continuation) else { break }
                for case .track(let track) in page.items { all.append(track) }
                continuation = page.continuation
                pages += 1
            } while continuation != nil && pages < 50
        }
        return all
    }

    /// Every song of a kept collection as it is now (playlists loaded fresh, past the page cache).
    private func keptTracks(_ collection: KeptCollection) async -> [Track]? {
        if let id = collection.mix { return mixes.mix(id)?.tracks }
        guard let item = collection.item, let provider = provider(item.provider) else { return nil }
        do {
            switch item {
            case .playlist(let p):
                let detail = try await provider.uncachedPlaylist(id: p.providerID)
                var tracks = detail.tracks
                var next = detail.continuation
                var pages = 0
                while let token = next, pages < Self.maxPlaylistPages {
                    let page = try await provider.uncachedPlaylistTracks(continuation: token)
                    tracks += page.items
                    next = page.continuation
                    pages += 1
                }
                return tracks
            case .album(let a):
                return try await provider.album(id: a.providerID).tracks
            default:
                return await tracks(for: item)?.0
            }
        } catch {
            diag("downloads", "kept \(collection.id): \(error.localizedDescription)")
            return nil
        }
    }

    /// Downloads the tracks behind an album, playlist or artist (its top songs).
    func download(_ item: MediaItem) {
        Task {
            guard let (tracks, _) = await tracks(for: item), !tracks.isEmpty else { return }
            downloads.download(tracks)
            show(Toast(text: tracks.count == 1 ? String(localized: "Downloading 1 song", bundle: .app)
                                               : String(localized: "Downloading \(tracks.count) songs", bundle: .app),
                       symbol: "arrow.down.circle"))
        }
    }
}

// MARK: Album and playlist pages

/// Under Play / Shuffle on an album or playlist page: whether its songs are on this iPhone, and Download or
/// Remove Downloads for all of them at once.
struct CollectionDownloadRow: View {
    let tracks: [Track]
    /// The album or playlist, for Keep Downloaded (new songs download by themselves).
    var collection: KeptCollection? = nil
    @Environment(AppModel.self) private var model
    @State private var confirmRemove = false

    var body: some View {
        let downloads = model.downloads
        let playable = tracks.filter(\.isPlayable)
        let done = playable.filter(downloads.isDownloaded).count
        let busy = playable.filter { downloads.phase($0) != nil && !downloads.isDownloaded($0) }.count
        if !playable.isEmpty {
          VStack(alignment: .leading, spacing: 4) {
            HStack(spacing: 8) {
                if done == playable.count {
                    Label("Downloaded", systemImage: "arrow.down.circle.fill").foregroundStyle(Color.songless)
                    Spacer()
                    Button("Remove Downloads", role: .destructive) { confirmRemove = true }
                        .font(.subheadline)
                } else if busy > 0 {
                    ProgressView().controlSize(.small)
                    Text("Downloading: \(done) of \(playable.count)").foregroundStyle(.secondaryText)
                    Spacer()
                } else {
                    Button {
                        downloads.download(playable)
                    } label: {
                        Label(done == 0 ? "Download" : "Download the Rest", systemImage: "arrow.down.circle")
                    }
                    if done > 0 {
                        Text("\(done) of \(playable.count) on this iPhone").foregroundStyle(.secondaryText)
                    }
                    Spacer()
                }
            }
            .font(.subheadline.weight(.semibold))
            if let collection {
                let kept = downloads.isKept(collection)
                Toggle(isOn: Binding(get: { kept }, set: { on in
                    if on { downloads.keep(collection, tracks: tracks) } else { downloads.stopKeeping(collection) }
                })) {
                    Label("Keep Downloaded", systemImage: "arrow.down.circle.dotted")
                }
                .font(.subheadline)
                .tint(Color.songless)
            }
          }
            .confirmationDialog("Remove these downloads?", isPresented: $confirmRemove, titleVisibility: .visible) {
                Button("Remove Downloads", role: .destructive) {
                    if let collection { downloads.stopKeeping(collection) }
                    for track in playable where downloads.isDownloaded(track) { downloads.remove(track) }
                }
            } message: {
                Text("The songs stay in the album or playlist and play online.")
            }
        }
    }
}

// MARK: Menu items

/// Download, Cancel Download (with progress) or Remove Download, for a song's menu.
struct DownloadMenuItem: View {
    let track: Track
    @Environment(AppModel.self) private var model

    var body: some View {
        let downloads = model.downloads
        if downloads.isDownloaded(track) {
            Button("Remove Download", systemImage: "trash", role: .destructive) { downloads.remove(track) }
        } else {
            switch downloads.phase(track) {
            case .queued?:
                Button("Cancel Download (Waiting)", systemImage: "xmark.circle") { downloads.cancel(track) }
            case .downloading(let fraction)?:
                let percent = fraction.formatted(.percent.precision(.fractionLength(0)).locale(AppLanguage.locale))
                Button(String(localized: "Cancel Download (\(percent))", bundle: .app), systemImage: "xmark.circle") {
                    downloads.cancel(track)
                }
            default:
                if track.isPlayable || track.extra["substituteFor"] != nil {
                    Button("Download", systemImage: "arrow.down.circle") { downloads.download([track]) }
                }
            }
        }
    }
}
