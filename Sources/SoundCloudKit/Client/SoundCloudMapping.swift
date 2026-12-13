import Foundation
import OpenMusicCore

/// api-v2 objects to OpenMusic's models.
///
/// Ids: a track's `providerID` is its numeric id, an artist's is the uploader's user id, a playlist's or album's is its
/// numeric id, or the URN of one of SoundCloud's own playlists (`soundcloud:system-playlists:…`).
enum SCMap {
    /// `Track.extra` key for the track's `policy`; "SNIP" is a 30-second Go+ preview.
    static let policyKey = "policy"

    static func track(_ t: SCTrack) -> Track? {
        guard let title = t.title else { return nil }
        let uploader = t.user.map { ArtistRef(id: $0.id.value, name: $0.username ?? "SoundCloud") }
        // Labels and distributors upload in the artist's name: name the artist first (YouTube stand-ins and lyrics
        // search by it), and keep the uploader, whose page Go to Artist opens.
        var artists: [ArtistRef] = []
        if let artist = t.publisherMetadata?.artist?.trimmingCharacters(in: .whitespaces), !artist.isEmpty,
           artist.caseInsensitiveCompare(uploader?.name ?? "") != .orderedSame {
            artists.append(ArtistRef(id: nil, name: artist))
        }
        if let uploader { artists.append(uploader) }
        let album = t.publisherMetadata?.albumTitle.flatMap { $0.isEmpty ? nil : AlbumRef(id: nil, title: $0) }
        var extra: [String: String] = [:]
        if let policy = t.policy { extra[policyKey] = policy }
        if let page = t.permalinkUrl { extra[WebLink.key] = page }
        // Only DRM-encrypted streams: plays (and previews) from YouTube Music.
        if let transcodings = t.media?.transcodings, SoundCloudStreamResolver.isProtected(transcodings) { extra[Track.protectedKey] = "1" }
        // A preview plays 30 s; the listing shows the song's own length (a stand-in plays all of it).
        // Of a song uploaded several times in one file, one pass.
        LoopCheck.later(t)
        return Track(
            providerID: t.id.value, provider: .soundcloud, title: title, artists: artists, album: album,
            duration: LoopCheck.length(t),
            artwork: artwork(t.artworkUrl ?? t.user?.avatarUrl),
            isExplicit: t.publisherMetadata?.explicit ?? false,
            isPlayable: t.streamable != false && t.policy != "BLOCK",
            extra: extra
        )
    }

    static func artist(_ u: SCUser) -> Artist {
        let followers = u.followersCount.map { $0 == 1 ? "1 follower" : "\(compact($0)) followers" }
        // The raw count and the blue check, so the artist page can pick the artist's own account among same-named ones.
        var extra = page(u.permalinkUrl)
        if let count = u.followersCount { extra[Artist.followersKey] = String(count) }
        if u.verified == true { extra[Artist.verifiedKey] = "1" }
        return Artist(providerID: u.id.value, provider: .soundcloud, name: u.username ?? "SoundCloud",
                      artwork: artwork(u.avatarUrl), subtitle: followers, extra: extra)
    }

    static func playlist(_ p: SCPlaylist) -> Playlist {
        Playlist(
            providerID: p.id.value, provider: .soundcloud, title: p.title ?? p.shortTitle ?? "Playlist",
            owner: p.user?.username ?? (p.kind == "system-playlist" ? "SoundCloud" : nil),
            artwork: playlistArtwork(p),
            trackCount: p.trackCount ?? p.tracks?.items.count,
            summary: (p.description ?? p.shortDescription).flatMap { $0.isEmpty ? nil : $0 },
            isEditable: false,
            extra: page(p.permalinkUrl)
        )
    }

    static func album(_ p: SCPlaylist) -> Album {
        let kind: AlbumKind = switch p.setType ?? "" {
        case "ep": .ep
        case "single": .single
        case "compilation": .compilation
        default: .album
        }
        return Album(
            providerID: p.id.value, provider: .soundcloud, title: p.title ?? "Album",
            artists: p.user.map { [ArtistRef(id: $0.id.value, name: $0.username ?? "SoundCloud")] } ?? [],
            year: year(p.releaseDate ?? p.displayDate), artwork: playlistArtwork(p), kind: kind,
            trackCount: p.trackCount,
            extra: page(p.permalinkUrl)
        )
    }

    /// `extra` with the item's web page (Copy Link, Share).
    static func page(_ url: String?) -> [String: String] {
        url.map { [WebLink.key: $0] } ?? [:]
    }

    /// An album (or EP, single) shows as an album; any other set as a playlist.
    static func item(_ p: SCPlaylist) -> MediaItem {
        isAlbum(p) ? .album(album(p)) : .playlist(playlist(p))
    }

    static func isAlbum(_ p: SCPlaylist) -> Bool {
        p.isAlbum == true || ["album", "ep", "single", "compilation"].contains(p.setType ?? "")
    }

    /// The set's own cover, else its first track's (most playlists have none of their own).
    static func playlistArtwork(_ p: SCPlaylist) -> Artwork? {
        artwork(p.artworkUrl ?? p.calculatedArtworkUrl ?? p.tracks?.items.first(where: { $0.artworkUrl != nil })?.artworkUrl)
    }

    /// SoundCloud's image URLs name their size ("-large" is 100 px); the same image comes in other sizes by name.
    static func artwork(_ raw: String?) -> Artwork? {
        guard let raw, !raw.isEmpty else { return nil }
        let sizes: [(String, Int)] = [("t67x67", 67), ("large", 100), ("t300x300", 300), ("t500x500", 500)]
        guard let marker = ["-large.", "-t500x500.", "-t300x300.", "-crop.", "-original."].first(where: raw.contains) else {
            return Artwork(url: URL(string: raw))
        }
        let images = sizes.compactMap { name, px in
            URL(string: raw.replacingOccurrences(of: marker, with: "-\(name).")).map { ArtworkImage(url: $0, width: px, height: px) }
        }
        return images.isEmpty ? nil : Artwork(images: images)
    }

    static func year(_ date: String?) -> Int? {
        guard let date, date.count >= 4 else { return nil }
        return Int(date.prefix(4))
    }

    static func compact(_ n: Int) -> String {
        switch n {
        case 1_000_000...: String(format: "%.1fM", Double(n) / 1_000_000).replacingOccurrences(of: ".0M", with: "M")
        case 10_000...: "\(n / 1000)K"
        default: "\(n)"
        }
    }
}
