import Foundation
import OpenMusicCore
import SonglessHubKit
import SoundCloudKit
import SwiftUI
import YouTubeMusicKit

extension AppModel {
    /// Connects the download center to the services and the player: what to download, where a downloaded song
    /// plays from, and what happens offline.
    func installDownloads() {
        player.beforeLoad = { [weak self] track in
            guard let self else { return .play(track) }
            if track.provider == .local { return self.loadsOwn(track) }
            let downloads = self.downloads
            if let song = DownloadStore.shared.playableSong(DownloadCenter.songID(track)) {
                // Its own audio: the engine plays the file. A YouTube Music copy (Spotify, SoundCloud previews) plays
                // when offline; online the song's own service plays it, and the copy steps in if it can't.
                if song.source != nil, !downloads.isOnline || track.extra["substituteFor"] != nil {
                    return .play(song.playableTrack)
                }
                return .play(track)
            }
            if !downloads.isOnline {
                return .unavailable(downloads.savedOnly
                                    ? String(localized: "Saved Only is on, and this song isn't downloaded.", bundle: .app)
                                    : String(localized: "You're offline, and this song isn't downloaded.", bundle: .app))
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
            guard let self else { return }
            self.systemSearch.refreshSoon(self)
            self.downloads.syncKeptMixes()
        }
        // A kept one became a smart playlist, or a normal one again: its songs are saved the other way then.
        sharedRecords[.rule].onChange { [weak self] _ in self?.downloads.syncKeptMixes() }
        downloads.onReconnect = { [weak self] in self?.cameOnline() }
        downloads.start(hooks: DownloadCenter.Hooks(
            plan: { [weak self] track in
                guard let self else { throw CancellationError() }
                return try await self.downloadPlan(for: track)
            },
            lyrics: { [weak self] track in
                guard let self else { return nil }
                do { return .some(try await self.foundLyrics(for: track, heard: false).lyrics) } catch { return nil }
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
        downloads.smart.start(center: downloads, model: self)
    }

    /// Keep Played Songs: a YouTube Music song that was heard stays on the iPhone, so playing it again doesn't ask YouTube
    /// (`PlayedSongs`). Over mobile data only when downloads may use it: it's the song's second transfer. In the
    /// background: it never takes the one try YouTube gets during a bot-check pause, and the links are the ones the song
    /// played from.
    func keepPlayed(_ track: Track) {
        let cellular = downloads.overCellular
        guard PlayedSongs.shared.wants(track), !downloads.isDownloaded(track), !downloads.isOffline, cellular || !downloads.isMetered,
              let youtube = providers.first(where: { $0.id == .youtubeMusic }) as? YouTubeMusicProvider else { return }
        let resolver = youtube.streamResolver
        Task {
            if await playedElsewhere?.fetch(track) == true { return }
            await YouTubeBotCheck.$background.withValue(true) {
                _ = await PlayedSongs.shared.keep(track, cellular: cellular) { try await resolver.downloadPlan(for: track) }
            }
        }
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
        case .local:
            // Never queued (`DownloadCenter.download`).
            throw ProviderError.notSupported(track.provider.displayName)
        }
        // Not found because YouTube couldn't be asked: that error, and the song is tried again sooner.
        guard let youtube, let match = try await youtube.findSong(track) else {
            throw ProviderError.unplayable(String(localized: "No YouTube Music copy of this song was found.", bundle: .app))
        }
        let source = DownloadCenter.original(of: match).1 ?? match
        return (try await youtube.streamResolver.downloadPlan(for: source), source)
    }

    /// Every liked song of every signed-in service, page by page (at most 50 pages each); one that several have once, the
    /// downloaded copy before the one Liked Songs shows.
    func allLikedSongs() async -> [Track] {
        var all: [Track] = []
        for provider in libraryProviders where provider.capabilities.contains(.like) {
            // The hearts' index just read them.
            if let known = await likedSongs.current(provider.id) { all += known; continue }
            var continuation: String?
            var pages = 0
            repeat {
                guard let page = try? await provider.library(.likedSongs, continuation: continuation) else { break }
                for case .track(let track) in page.items { all.append(track) }
                continuation = page.continuation
                pages += 1
            } while continuation != nil && pages < 50
        }
        // A copy that can't be saved doesn't stand for the others.
        let resting = downloads.restingIDs
        let songs = all.filter { $0.isPlayable && !resting.contains($0.id) }
        let main = mainService, elsewhere = playingElsewhere(songs), saved = downloads.downloadedIDs
        let copies = await Task.detached(priority: .utility) {
            SameSongs.leftOut(songs) { main.worth($0, playsElsewhere: elsewhere.contains($0.id), isDownloaded: saved.contains($0.id)) }
        }.value
        return all.filter { !copies.contains($0.id) }
    }

    /// Every song of a kept collection as it is now (playlists loaded fresh, past the page cache).
    private func keptTracks(_ collection: KeptCollection) async -> [Track]? {
        // A smart playlist has other songs every day: Smart Downloads save them, up to their limit (`SmartDownloader.keptSmart`).
        if let id = collection.mix { return lists.takesSongs(id) ? mixes.mix(id)?.tracks : nil }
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

    // MARK: Keep Downloaded for a Songless playlist

    /// A smart playlist has other songs every day: Smart Downloads save them bit by bit, and older ones make room.
    func keepDownloaded(_ mix: Mix) {
        guard !lists.takesSongs(mix.id) else { return downloads.keep(.mix(mix.id), tracks: mix.tracks) }
        downloads.keep(.mix(mix.id), tracks: [])
        show(Toast(text: String(localized: "Its songs are saved as smart downloads: one every few minutes, up to their limit.", bundle: .app),
                   symbol: "sparkles"), seconds: 5)
    }

    /// Downloads the tracks behind an album, playlist or artist (its top songs).
    func download(_ item: MediaItem) {
        Task {
            guard let list = await allTracks(for: item), !list.tracks.isEmpty, await confirmed(list) else { return }
            let tracks = list.tracks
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
    /// Pages of the list aren't loaded yet: Download loads them first (`rest`).
    var isPartial = false
    /// The songs the service counts in the whole list.
    var total: Int? = nil
    /// Loads the pages left and returns every song; nil when they can't be had. With `asking`, the listener may take the
    /// part that loaded.
    var rest: ((_ asking: Bool) async -> [Track]?)? = nil
    @Environment(AppModel.self) private var model
    @State private var confirmRemove = false
    /// The pages left are loading, for Download or Keep Downloaded.
    @State private var loadingRest = false
    @State private var lookedFurther = false

    var body: some View {
        let downloads = model.downloads
        // The listener's own files don't count: a playlist of nothing else has no row.
        let playable = CollectionDownloads.downloadable(tracks.filter(\.isPlayable))
        let row = CollectionDownloads(playable.map(downloads.standing), isPartial: isPartial, total: total)
        let done = row.done
        // Smart Downloads may take these away again.
        let smartIDs = Set(downloads.smart.record.songs)
        let smart = smartIDs.isEmpty ? [] : playable.filter { smartIDs.contains(DownloadCenter.songID($0)) }
        if !playable.isEmpty {
          VStack(alignment: .leading, spacing: 4) {
            HStack(spacing: 8) {
                if loadingRest {
                    ProgressView().controlSize(.small)
                    Text("Loading the whole list…").foregroundStyle(.secondaryText)
                    Spacer()
                } else if row.state == .downloaded {
                    Label("Downloaded", systemImage: "arrow.down.circle.fill").foregroundStyle(Color.songless)
                    Spacer()
                    Button("Remove Downloads", role: .destructive) { confirmRemove = true }
                        .font(.subheadline)
                } else if row.state == .downloading {
                    ProgressView().controlSize(.small)
                    Text("Downloading: \(done) of \(row.count ?? playable.count)").foregroundStyle(.secondaryText)
                    Spacer()
                } else {
                    if row.state == .open {
                        Button {
                            withEverySong { downloads.download($0.filter(\.isPlayable)) }
                        } label: {
                            Label(done == 0 ? "Download" : "Download the Rest", systemImage: "arrow.down.circle")
                        }
                    }
                    if done > 0 {
                        Group {
                            if !isPartial {
                                Text("\(done) of \(playable.count) on this iPhone")
                            } else if let count = row.count {
                                Text("\(done) of about \(count) on this iPhone")
                            } else {
                                Text("\(done) on this iPhone so far")
                            }
                        }
                        .foregroundStyle(.secondaryText)
                    }
                    Spacer()
                }
            }
            .font(.subheadline.weight(.semibold))
            if !smart.isEmpty {
                HStack(spacing: 8) {
                    Label(smart.count == 1 ? String(localized: "1 song is a smart download and may be removed again", bundle: .app)
                                           : String(localized: "\(smart.count) songs are smart downloads and may be removed again", bundle: .app),
                          systemImage: "sparkles")
                        .foregroundStyle(.secondaryText)
                    Spacer()
                    Button("Keep Download") {
                        downloads.smart.claim(smart)
                        let what = smart.count == 1 ? smart[0].displayTitle : String(localized: "\(smart.count) songs", bundle: .app)
                        model.show(AppModel.Toast(text: String(localized: "“\(what)” stays downloaded", bundle: .app), symbol: "arrow.down.circle.fill"))
                    }
                        .fontWeight(.semibold)
                        .frame(minHeight: 44)
                        .contentShape(.rect)
                }
                .font(.subheadline)
            }
            if row.failed > 0 {
                HStack(spacing: 8) {
                    Label(row.failed == 1 ? String(localized: "1 song couldn't be downloaded", bundle: .app)
                                          : String(localized: "\(row.failed) songs couldn't be downloaded", bundle: .app),
                          systemImage: "exclamationmark.triangle.fill")
                        .foregroundStyle(.secondaryText)
                    Spacer()
                    Button("Try Again") { downloads.download(playable.filter { downloads.standing($0) == .failed }) }
                        .fontWeight(.semibold)
                        .frame(minHeight: 44)
                        .contentShape(.rect)
                }
                .font(.subheadline)
            }
            if let collection {
                let kept = downloads.isKept(collection)
                Toggle(isOn: Binding(get: { kept }, set: { on in
                    if on { withEverySong { downloads.keep(collection, tracks: $0) } } else { downloads.stopKeeping(collection) }
                })) {
                    // An album gets no new songs: there the switch keeps the whole album on this iPhone.
                    Label(collection.isAlbum ? LocalizedStringKey("Keep Offline") : LocalizedStringKey("Keep Downloaded"), systemImage: "arrow.down.circle.dotted")
                }
                .font(.subheadline)
                .tint(Color.songless)
            }
          }
            // Every song so far is saved, so the rest probably is too: load it, to say Downloaded when that's true.
            .task(id: isPartial && done == row.loaded) {
                guard isPartial, done == row.loaded, !lookedFurther, !loadingRest else { return }
                lookedFurther = true
                _ = await rest?(false)
            }
            .confirmationDialog("Remove these downloads?", isPresented: $confirmRemove, titleVisibility: .visible) {
                Button("Remove Downloads", role: .destructive) {
                    if let collection { downloads.stopKeeping(collection) }
                    downloads.remove(playable.filter(downloads.isDownloaded))
                }
            } message: {
                Text("The songs stay in the album or playlist and play online.")
            }
        }
    }

    /// Runs `action` with every song of the list, loading the pages left first.
    private func withEverySong(_ action: @escaping @MainActor ([Track]) -> Void) {
        guard isPartial, let rest else { return action(tracks) }
        guard !loadingRest else { return }
        loadingRest = true
        Task {
            let all = await rest(true)
            loadingRest = false
            if let all { action(all) }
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
        if OwnShare.isOwnOrFor(track) {
            EmptyView()
        } else if downloads.isDownloaded(track) {
            if downloads.smart.isSmart(track) {
                Button("Keep Download", systemImage: "arrow.down.circle") {
                    downloads.smart.claim([track])
                    model.show(AppModel.Toast(text: String(localized: "“\(track.displayTitle)” stays downloaded", bundle: .app), symbol: "arrow.down.circle.fill"))
                }
            }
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
