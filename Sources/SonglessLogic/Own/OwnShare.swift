import Foundation

/// The service's song a file is matched to, where the file itself can't go (docs/own-files.md, "Matching").
/// Port: windows/src/OpenMusic.Core/Library/Own/OwnShare.cs; both run Fixtures/own-files.json, standIns and canvases.
public enum OwnShare {
    /// The match's id in an own song's `Track.extra`: what a device that knows nothing else falls back on.
    public static let linkKey = "own.link"

    /// What plays when the file isn't here: the match with the listener's title and cover, marked as every stand-in is. Nil
    /// without a match: nothing is looked for then.
    public static func standIn(_ song: Track, _ match: OwnMatch?) -> Track? { shared(match).map { StandInMatch.standIn($0, for: song) } }

    /// `copy`, the match or what plays in its place, standing in for one of the listener's files (or for what stands in for one
    /// already). It keeps the match's id (`linkKey`): a download of the match is found under that.
    public static func standIn(_ song: Track, copy: Track, of matchID: String) -> Track {
        var stand = StandInMatch.standIn(copy, for: song)
        stand.extra[linkKey] = matchID
        return stand
    }

    /// What links, `.songless` files, Discord and Overtone say: the service's song itself. Nil without a match: there is
    /// nothing to share.
    public static func shared(_ match: OwnMatch?) -> Track? { match?.song.flatMap { $0.provider == .local ? nil : $0 } }

    /// An own song plays from its match when, and only when, its file isn't here.
    public static func playsElsewhere(isHere: Bool, _ match: OwnMatch?) -> Bool { !isHere && shared(match) != nil }

    /// The match a song brought along (`linkKey`), with the song's own names: only its id is known.
    public static func brought(_ song: Track) -> OwnMatch? {
        guard song.provider == .local, let (service, id) = song.extra[linkKey].flatMap(serviceSong) else { return nil }
        let pictures = (song.artwork?.images ?? []).filter { OwnCover.isWeb($0.url) }
        return OwnMatch(song: Track(providerID: id, provider: service, title: song.title, artists: song.artists.map { ArtistRef(name: $0.name) },
                                    album: song.album.map { AlbumRef(title: $0.title) }, duration: song.duration,
                                    artwork: pictures.isEmpty ? nil : Artwork(images: pictures)), byHand: false, at: 0)
    }

    /// Where the Canvas of one of the listener's files (or of what stands in for one) may come from.
    public enum Canvas: String, Sendable {
        /// Nowhere: there is none.
        case none
        /// Only from this device: nobody is asked.
        case saved
        /// Looked for as for any song.
        case look
    }

    /// `isChosen`: the listener chose one. `hasArtist`: without one the video of any song of that name would be found.
    /// `isRemoved`: they took the match away. `looksUp`: Look Up Online is on.
    public static func canvas(isChosen: Bool, hasArtist: Bool, isRemoved: Bool, looksUp: Bool, isPrivate: Bool) -> Canvas {
        if !isChosen, !hasArtist || isRemoved { return .none }
        if isPrivate { return .saved }
        return isChosen || looksUp ? .look : .saved
    }

    /// One of the listener's files, or a service's song that stands in for one: neither is ever downloaded.
    public static func isOwnOrFor(_ track: Track) -> Bool {
        track.provider == .local || track.extra["substituteFor"]?.hasPrefix(OwnSong.idPrefix) == true
    }

    /// `<service>:<id>` in its parts; nil for a service this version doesn't know, and for `local`.
    static func serviceSong(_ id: String) -> (ProviderID, String)? {
        guard let colon = id.firstIndex(of: ":"), let service = ProviderID(service: String(id[..<colon])) else { return nil }
        let rest = String(id[id.index(after: colon)...])
        return rest.isEmpty ? nil : (service, rest)
    }
}
