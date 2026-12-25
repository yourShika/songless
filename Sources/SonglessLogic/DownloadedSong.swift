import Foundation

/// A song saved for offline listening.
public struct DownloadedSong: Codable, Sendable, Hashable, Identifiable {
    /// The song as the listener chose it (a Spotify, YouTube Music or SoundCloud track).
    public var track: Track
    /// The YouTube Music copy whose audio was saved, when the song's own service can't be saved (Spotify) or only
    /// previews it (SoundCloud Go+). Nil when the audio is the song's own.
    public var source: Track?
    /// File name in the Downloads folder.
    public var file: String
    public var bytes: Int64
    public var date: Date
    public var loudnessDB: Double?
    public var duration: TimeInterval?
    /// The lyrics saved with it; `lyricsSaved` tells "no lyrics" from "not looked up".
    public var lyrics: Lyrics?
    public var lyricsSaved: Bool
    /// The Canvas clip saved with it (a file in the Downloads folder).
    public var canvasFile: String?
    /// The kind of the listener's device the file came from over the hub (`pc`, `iphone`); nil when it was downloaded from its
    /// service.
    public var fromDevice: String?

    public var id: String { track.id }

    /// The id of the song whose audio the file holds.
    public var audioID: String? { Self.audioID(of: track, download: self) }

    /// The id of the audio that plays for a song, with its download if there is one (C#: `DownloadedSong.AudioIdOf`): a
    /// download's may be another service's copy. Nil for Spotify's own, which never plays here.
    public static func audioID(of track: Track, download: DownloadedSong?) -> String? {
        let audio = download.map { $0.source ?? $0.track } ?? track
        return audio.provider == .spotify ? nil : audio.id
    }

    public init(track: Track, source: Track?, file: String, bytes: Int64, date: Date = Date(), loudnessDB: Double? = nil,
                duration: TimeInterval? = nil, lyrics: Lyrics? = nil, lyricsSaved: Bool = false, canvasFile: String? = nil) {
        self.track = track
        self.source = source
        self.file = file
        self.bytes = bytes
        self.date = date
        self.loudnessDB = loudnessDB
        self.duration = duration
        self.lyrics = lyrics
        self.lyricsSaved = lyricsSaved
        self.canvasFile = canvasFile
    }

    /// Whether the file holds another recording than the song: an 8D edit saved for it by an older version. A copy whose own
    /// title wasn't kept counts as the right one, and so does the one the listener chose.
    public var holdsAnotherVersion: Bool {
        guard let copy = source, copy.extra["substituteTitle"] != nil || copy.title != track.title,
              StandInChoices.choice(for: track.id)?.id != copy.id else { return false }
        return !StandInRules.isSameRecording(copy, track)
    }

    /// The track that plays it: the song itself, or its YouTube Music copy marked as standing in for it.
    public var playableTrack: Track {
        guard var stand = source else { return track }
        stand.extra["substituteFor"] = track.id
        stand.extra["substituteFrom"] = track.provider.rawValue
        // Now Playing's version mark reads the copy's own title.
        stand.extra["substituteTitle"] = stand.extra["substituteTitle"] ?? stand.title
        stand.extra["downloaded"] = "1"
        stand.extra[WebLink.key] = track.webURL?.absoluteString
        stand.title = track.title
        stand.artwork = track.artwork ?? stand.artwork
        return stand
    }

    /// Whether the saved audio makes way for `chosen`, the version the listener picked for the song since: with a connection that
    /// one streams, without one the saved audio plays (C#: `MakesWayFor`).
    public func makesWay(for chosen: Track?, online: Bool) -> Bool {
        guard online, let chosen else { return false }
        return chosen.id != (source ?? track).id
    }

    /// What plays when `asked`, this song or a copy of it, is asked for. Its own audio: the engine finds the file. A copy from
    /// another service (Spotify, SoundCloud previews) plays when offline; online the song's own service plays it, and the copy
    /// steps in if that can't, unless `asked` is another version the listener picked since (`chosen`).
    public func played(for asked: Track, online: Bool, chosen: (String) -> Track?) -> Track {
        guard source != nil, !online || asked.extra["substituteFor"] != nil else { return asked }
        // (The choice is only read when another copy than the saved one is asked for.)
        if online, asked.id != source?.id, let chosen = chosen(id), chosen.id == asked.id, makesWay(for: chosen, online: online) { return asked }
        // For one of the listener's files it goes on standing in for that.
        return OwnShare.isOwnOrFor(asked) ? OwnShare.standIn(asked, copy: playableTrack, of: id) : playableTrack
    }

    /// The id a song's download is kept under: a stand-in's original song, else the song itself. What plays for a file of the
    /// listener's is kept as the file's match: own files are never downloaded (C#: `DownloadStore.SongId`).
    public static func keptID(of track: Track) -> String {
        if track.provider != .local, OwnShare.isOwnOrFor(track) { return track.extra[OwnShare.linkKey] ?? track.id }
        return track.extra["substituteFor"] ?? track.id
    }

    /// The download a playing track belongs to, from `songs` (by the id of the song as chosen): the track's own, or the
    /// song it stands in for when the track is the saved copy (another match for the same song may differ).
    public static func lookup(playing track: Track, in songs: [String: DownloadedSong]) -> DownloadedSong? {
        if let own = songs[track.id] { return own }
        if track.extra["substituteFor"] != nil, let song = songs[keptID(of: track)] {
            if song.source == nil || song.source?.providerID == track.providerID || track.extra["downloaded"] == "1" { return song }
        }
        return nil
    }

    /// The saved index (`index.json` in the Downloads folder): every entry that decodes and whose file `exists`.
    public static func index(from data: Data, exists: (String) -> Bool) -> [String: DownloadedSong] {
        guard let saved = try? JSONDecoder().decode([DownloadedSong].self, from: data) else { return [:] }
        var songs: [String: DownloadedSong] = [:]
        for song in saved where exists(song.file) { songs[song.id] = song }
        return songs
    }
}
