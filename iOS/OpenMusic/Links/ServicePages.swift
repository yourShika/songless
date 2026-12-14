import Foundation
import OpenMusicCore
import SoundCloudKit

/// The same song or album on the other services, for Share Links: found by the matching Convert Playlist and the album
/// page use, asked when the sheet opens, and remembered, so a service is asked once a month. Windows: ServicePages.cs.
@MainActor
enum ServicePages {
    private static let songs = ServiceLinkStore<Track>(defaultsKey: "songLinks.v1")
    /// Not the album page's own (`AlbumLinks`): that one asks more exactly.
    private static let albums = ServiceLinkStore<Album>(defaultsKey: "shareAlbumLinks.v1")

    /// The service the item's own page is on (a stand-in's is the song's it stands in for).
    static func ownService(of item: MediaItem) -> ProviderID {
        if case .track(let track) = item, let original = track.extra["substituteFor"], let colon = original.firstIndex(of: ":"),
           let service = ProviderID(rawValue: String(original[..<colon])) { return service }
        return item.provider
    }

    /// The item's own page (a stand-in's is the song's it stands in for). One saved before its page was kept (a SoundCloud
    /// song in an older playlist) is asked for again.
    static func own(_ item: MediaItem, model: AppModel) async throws -> URL? {
        if let url = item.webURL { return url }
        guard ownService(of: item) == .soundcloud, let service = model.provider(.soundcloud) else { return nil }
        switch item {
        case .track(let track): return try await service.track(id: track.chosen.providerID).webURL
        case .album(let album): return try await service.album(id: album.providerID).album.webURL
        case .playlist(let playlist): return try await service.playlist(id: playlist.providerID).playlist.webURL
        case .artist: return nil
        }
    }

    /// The item's link on `service`, or nil when it has none. Throws when it can't be asked.
    static func find(_ item: MediaItem, on service: any MusicProvider, model: AppModel) async throws -> ShareLinks.Link? {
        switch item {
        case .track(let track):
            guard let match = try await song(track, on: service), let url = match.track.webURL else { return nil }
            return ShareLinks.Link(service: service.id, url: url, isSure: match.isSure)
        case .album(let album):
            guard let match = try await self.album(album, on: service, model: model), let url = match.album.webURL else { return nil }
            return ShareLinks.Link(service: service.id, url: url, isSure: match.isSure)
        case .playlist, .artist:
            return nil
        }
    }

    private static func song(_ song: Track, on service: any MusicProvider) async throws -> (track: Track, isSure: Bool)? {
        // Chosen by hand in a conversion: that one.
        if let chosen = ConvertMemory.shared.choice(for: song, on: service.id)?.track { return (chosen, true) }
        switch songs.lookup(song.id, on: service.id) {
        case .found(let found, let score): return (found, score >= 100)
        case .missing: return nil
        case .unknown: break
        }
        // The stand-in that plays is the song there: its own page, not the original's.
        if song.provider == service.id {
            var itself = song
            itself.extra["substituteFor"] = nil
            itself.extra[WebLink.key] = nil
            // SoundCloud's pages are names, not ids: it has to say this one's.
            if itself.webURL == nil {
                itself = try await service.track(id: song.providerID)
                songs.save((itself, 100), for: song.id, on: service.id)
            }
            return (itself, true)
        }
        let hits = try await service.search(SongMatching.query(for: song), scope: .songs).tracks
        var result = SongMatching.rank(hits, for: song)
        if result.confidence != .confident {
            let query = SongMatching.secondQuery(for: song, nothingFound: result.confidence == .notFound)
            result = SongMatching.rank(hits + (try await service.search(query, scope: .songs).tracks), for: song)
        }
        guard result.confidence != .notFound, let best = result.ranked.first?.track else {
            songs.save(nil, for: song.id, on: service.id)
            return nil
        }
        let isSure = result.confidence == .confident
        songs.save((best, isSure ? 100 : 50), for: song.id, on: service.id)
        return (best, isSure)
    }

    private static func album(_ album: Album, on service: any MusicProvider, model: AppModel) async throws -> (album: Album, isSure: Bool)? {
        // The album page has looked already, song by song.
        if case .found(let known, _) = AlbumLinks.lookup(album, on: service.id) { return (known, true) }
        switch albums.lookup(album.id, on: service.id) {
        case .found(let found, let score): return (found, score >= 100)
        case .missing: return nil
        case .unknown: break
        }
        let results = try await service.search(ShareLinks.query(for: album), scope: .albums)
        let open: AlbumDetail? = model.cachedValue("album:\(album.id)")
        let match = ShareLinks.album(results.albums, for: album, trackCount: open?.tracks.count)
        albums.save(match.map { ($0.album, $0.isSure ? 100 : 50) }, for: album.id, on: service.id)
        return match
    }
}

extension AppModel {
    /// A songless:// link of Share Links: plays the song, album or playlist it's about. Where its service can't (nobody is
    /// signed in there, it isn't available), the best match for `words` plays. Not if something else was chosen meanwhile.
    func play(link: ServiceLink, words: String) {
        isSettingsPresented = false
        let ticket = takePlayTicket()
        Task {
            let item = await item(of: link, ticket)
            guard isCurrent(ticket) else { return }
            if let item {
                play(item)
            } else if !words.isEmpty, let request = MusicRequest(words) {
                guard let answer = await play(request) else { return }
                show(Toast(text: answer.text, symbol: answer.symbol), seconds: answer.worked ? 2 : 4)
            } else {
                // Says what's the matter.
                open(link: link)
            }
        }
    }

    /// What a service's link is about, with its songs' list kept for playing it; nil when that can't be had.
    private func item(of link: ServiceLink, _ ticket: PlayTickets.Ticket) async -> MediaItem? {
        guard let provider = browseProviders(.search).first(where: { $0.id == link.provider }) else { return nil }
        return try? await withLoadingHint(ticket) {
            // Albums and playlists as the link names them, kept where `play` looks: it finds their names and songs there.
            switch link {
            case .track(_, let id): return .track(try await provider.track(id: id))
            case .album(_, let id):
                let album = Album(providerID: id, provider: provider.id, title: "")
                let _: AlbumDetail = try await cached("album:\(album.id)") { try await keptAlbum(id, from: provider) }
                return .album(album)
            case .playlist(_, let id):
                let playlist = Playlist(providerID: id, provider: provider.id, title: "")
                let _: PlaylistDetail = try await cached("playlist:\(playlist.id)") { try await keptPlaylist(id, from: provider) }
                return .playlist(playlist)
            case .soundcloud(let url): return try await (provider as? SoundCloudProvider)?.resolve(link: url)
            case .artist, .short: return nil
            }
        }
    }
}
