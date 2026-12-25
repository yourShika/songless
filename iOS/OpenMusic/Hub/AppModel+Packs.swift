import Foundation
import OpenMusicCore
import SonglessHubKit
import YouTubeMusicKit

// What the listener's devices give each other before a service is asked (hub/PROTOCOL.md 7e): lyrics, Canvas clips,
// playlists, albums and played songs. AppServices.Packs.cs on Windows, AppModel.Packs.cs on Android.

extension AppModel {
    /// Before the first page loads.
    func startPacks() {
        guard !options.mock, packs == nil else { return }
        let caches = FileManager.default.urls(for: .cachesDirectory, in: .userDomainMask)[0]
        let packs = PackExchange(
            folder: caches.appendingPathComponent("Packs", isDirectory: true),
            givers: { [weak self] gives in await self?.packGivers(gives) ?? [] },
            ask: { [weak self] ask in
                // The next device, for one of the listener's files or what stands in for it, when a Private Session began meanwhile.
                if ask.offset == 0 {
                    try await OwnLookup.check()
                    if ask.song.contains(":" + OwnSong.idPrefix), await self?.isPrivateNow == true { throw HubError.disconnected }
                }
                guard let client = await self?.hub?.client else { throw HubError.disconnected }
                return try await client.askSong(ask)
            },
            find: { [weak self] key in await self?.findPack(key) },
            log: { diag("hub", $0) })
        self.packs = packs
        keptPages = KeptPages(folder: caches.appendingPathComponent("Pages", isDirectory: true), packs: packs)
        YouTubeMusicProvider.canvasElsewhere = { song, choice in await SongPacks.askCanvas(packs, song, choice: choice) }
        let elsewhere = PlayedElsewhere(songs: .shared, packs: packs, formats: ["m4a", "mp3", "wav"])
        playedElsewhere = elsewhere
        PlayedSongs.shared.elsewhere = { await elsewhere.fetch($0, patience: 5) }
    }

    private func packGivers(_ gives: String) -> [PackExchange.Giver] {
        guard !isPrivateNow, let hub else { return [] }
        return hub.givers(gives).map { .init(id: $0.id, kind: $0.kind) }
    }

    /// For another device.
    private func findPack(_ key: String) async -> SongPack? {
        guard !isPrivateNow, let colon = key.firstIndex(of: ":") else { return nil }
        let id = String(key[key.index(after: colon)...])
        switch key[..<colon] {
        case "lyrics":
            return await SongPacks.lyrics(lyricsTools.library, id)
        case "canvas":
            guard canvasEnabled else { return nil }
            return await Task.detached { SongPacks.canvas(YouTubeMusicProvider.savedCanvas(id), id) }.value
        case "playlist", "album":
            guard let pages = keptPages else { return nil }
            let account = KeptPages.service(of: key).flatMap(provider)?.keptAccount
            return await Task.detached { pages.give(key, account: account) }.value
        default:
            return nil
        }
    }

    // MARK: Pages

    /// The playlist as it was kept a moment ago, here or on another device, or else from its service. `fresh`: as the
    /// service has it now.
    func keptPlaylist(_ id: String, from provider: any MusicProvider, fresh: Bool = false) async throws -> PlaylistDetail {
        guard let pages = keptPages, !isPrivateNow else { return try await fresh ? provider.uncachedPlaylist(id: id) : provider.playlist(id: id) }
        return try await pages.playlist(provider.id, id, account: provider.keptAccount, fresh: fresh) {
            try await fresh ? provider.uncachedPlaylist(id: id) : provider.playlist(id: id)
        }
    }

    func keptTracks(_ token: String, from provider: any MusicProvider) async throws -> Page<Track> {
        guard let pages = keptPages, !isPrivateNow else { return try await provider.playlistTracks(continuation: token) }
        return try await pages.tracks(token) { try await provider.playlistTracks(continuation: token) }
    }

    func keptAlbum(_ id: String, from provider: any MusicProvider, fresh: Bool = false) async throws -> AlbumDetail {
        guard let pages = keptPages, !isPrivateNow else { return try await provider.album(id: id) }
        return try await pages.album(provider.id, id, fresh: fresh) { try await provider.album(id: id) }
    }

    /// The page was changed here: the copies in memory and on disk go.
    func forgetPage(_ playlist: Playlist) {
        cache.invalidate(prefix: "playlist:\(playlist.id)")
        keptPages?.forget(KeptPages.playlistKey(playlist.provider, playlist.providerID), account: provider(playlist.provider)?.keptAccount)
    }

    /// An album or playlist went into the library or out of it: its page says which.
    func forgetKept(_ item: MediaItem) {
        switch item {
        case .playlist(let p): keptPages?.forget(KeptPages.playlistKey(p.provider, p.providerID), account: provider(p.provider)?.keptAccount)
        case .album(let a): keptPages?.forget(KeptPages.albumKey(a.provider, a.providerID), account: nil)
        default: break
        }
    }
}

extension MusicProvider {
    /// Who is signed in, for `KeptPages`: "" for nobody, nil while it isn't known.
    var keptAccount: String? {
        switch session.identity {
        case .signedOut: ""
        case .account(let id): id.flatMap { $0.isEmpty ? nil : $0 }
        case .changing: nil
        }
    }
}
