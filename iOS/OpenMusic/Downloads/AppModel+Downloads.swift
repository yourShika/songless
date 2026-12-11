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
    }

    /// Starts the saved downloads and Download Liked Songs once the services restored their sign-ins.
    func startDownloads() {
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
