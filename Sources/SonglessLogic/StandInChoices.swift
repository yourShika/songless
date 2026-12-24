import Foundation

/// The copy the listener chose to stand in for a song (Now Playing's version picker), by the song's id (the original's,
/// a stand-in's `extra["substituteFor"]`): it plays instead of the one `StandInMatch` picks, without a search. Kept for
/// good on this device, at most 500. C#: `StandInChoices` in windows/src/OpenMusic.Core/Library, a file with the same
/// JSON (`{"spotify:…": <Track>}`).
public enum StandInChoices {
    public static let key = "standIn.choices.v1"
    static let limit = 500
    nonisolated(unsafe) public static var defaults: UserDefaults = .standard
    private static let lock = NSLock()

    public static func choice(for song: String) -> Track? {
        lock.lock(); defer { lock.unlock() }
        return all()[song]
    }

    /// Every choice, read once: for whoever asks about many songs.
    public static var everyChoice: [String: Track] {
        lock.lock(); defer { lock.unlock() }
        return all()
    }

    /// Sets the song's copy, or with nil forgets it (back to the one found by itself).
    public static func set(_ copy: Track?, for song: String) {
        lock.lock(); defer { lock.unlock() }
        var choices = all()
        choices[song] = copy
        // Plenty; the oldest choices aren't known, so any go (they are found again by themselves).
        while choices.count > limit, let any = choices.keys.first(where: { $0 != song }) { choices.removeValue(forKey: any) }
        if let data = try? JSONEncoder().encode(choices) { defaults.set(data, forKey: key) }
    }

    private static func all() -> [String: Track] {
        guard let data = defaults.data(forKey: key) else { return [:] }
        return (try? JSONDecoder().decode([String: Track].self, from: data)) ?? [:]
    }
}

extension StandInMatch {
    /// `copy` as the stand-in for `song`: the song's title and cover with the copy's id, artists and album, marked with
    /// `substituteFor`/`substituteFrom` (so Now Playing says where it comes from, and downloads and Canvas stay with the
    /// original) and `substituteTitle`, the copy's own title (so Now Playing shows which version plays).
    public static func standIn(_ copy: Track, for song: Track) -> Track {
        var extra = copy.extra
        extra["substituteFor"] = song.extra["substituteFor"] ?? song.id
        extra["substituteFrom"] = song.extra["substituteFrom"] ?? song.provider.rawValue
        extra["substituteTitle"] = copy.title
        // Copy Link and Share pass on the original (a Spotify song as its Spotify link).
        extra[WebLink.key] = song.extra["substituteFor"] != nil ? song.extra[WebLink.key] : song.webURL?.absoluteString
        let artists = copy.artists.isEmpty ? song.artists.map { ArtistRef(id: nil, name: $0.name) } : copy.artists
        return Track(providerID: copy.providerID, provider: copy.provider, title: song.title, artists: artists, album: copy.album,
                     duration: copy.duration ?? song.duration, artwork: song.artwork ?? copy.artwork, isExplicit: song.isExplicit,
                     isPlayable: true, extra: extra)
    }

    /// The song `copy` stands in for, as far as the copy tells: its title and cover, and the artists the titles name (those it
    /// lists are the copy's own). Its artists and length are the copy's only when that is the artist's own song of the same
    /// kind. Nil for a song that stands in for none.
    public static func original(of copy: Track) -> Track? {
        guard copy.extra["substituteFor"] != nil else { return nil }
        var song = copy.chosen
        guard song.id != copy.id else { return nil }
        let title = SongMatching.words(SongMatching.Upload.fold(song.title))
        song.artists = copy.artists.map { ArtistRef(name: $0.name) }.filter { artist in
            let name = SongMatching.words(SongMatching.Upload.fold(artist.name))
            return !name.isEmpty && SongMatching.contains(title, name)
        }
        if song.artists.isEmpty, let artist = StandInRules.artist(in: copy, of: song.title) { song.artists = [ArtistRef(name: artist)] }
        song.album = nil
        song.duration = nil
        return StandInRules.isUpload(copy) || StandInRules.isAnotherKind(copy, song) ? song : copy.chosen
    }

    /// The words on Now Playing's version mark for a stand-in: the versions of the copy that plays ("Live", "Remix"), as its
    /// title, its channel or its album say; nil for none (the original recording).
    /// - Parameter song: The song it plays for (`PlayerController.song(for:)`), whose own names don't count.
    public static func versionLabel(_ standIn: Track, for song: Track) -> String? {
        let labels = StandInRules.labels(standIn, for: song)
        return labels.isEmpty ? nil : labels.joined(separator: " · ")
    }

    /// Whether Now Playing shows the version mark: a copy from YouTube Music standing in for another service's song. Not for one
    /// of the listener's files: it has a match, and nothing like it is looked for.
    public static func hasVersions(_ track: Track?) -> Bool {
        guard let track, track.provider == .youtubeMusic, track.extra["substituteFor"] != nil, !OwnShare.isOwnOrFor(track),
              let from = track.extra["substituteFrom"] else { return false }
        return from != ProviderID.youtubeMusic.rawValue
    }
}
