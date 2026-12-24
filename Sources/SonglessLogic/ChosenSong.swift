import Foundation

extension Track {
    /// The id of the song the listener chose (`chosen`).
    public var chosenID: String { extra["substituteFor"] ?? id }

    /// The song the listener chose. A song that can't play where it was chosen plays as a copy from another service (a
    /// stand-in, `extra["substituteFor"]`); likes, playlists and downloads are about the song itself, only playing, its
    /// radio and its lyrics are about the copy. The copy's artist and album links are its own service's, so they are
    /// left out. A song that is nobody's stand-in is itself.
    public var chosen: Track {
        guard let id = extra["substituteFor"], let colon = id.firstIndex(of: ":"),
              let service = ProviderID(rawValue: String(id[..<colon])) else { return self }
        let own = service == provider
        var song = Track(providerID: String(id[id.index(after: colon)...]), provider: service, title: title,
                         artists: own ? artists : artists.map { ArtistRef(name: $0.name) },
                         album: own ? album : album.map { AlbumRef(title: $0.title) },
                         duration: duration, artwork: artwork, isExplicit: isExplicit)
        if let page = extra[WebLink.key] { song.extra[WebLink.key] = page }
        return song
    }
}

extension MediaItem {
    /// `Track.chosen` for a song; anything else is itself.
    public var chosen: MediaItem {
        if case .track(let track) = self { .track(track.chosen) } else { self }
    }
}
