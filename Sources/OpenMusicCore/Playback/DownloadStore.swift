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

    public var id: String { track.id }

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

    /// The track that plays it: the song itself, or its YouTube Music copy marked as standing in for it.
    public var playableTrack: Track {
        guard var stand = source else { return track }
        stand.extra["substituteFor"] = track.id
        stand.extra["substituteFrom"] = track.provider.rawValue
        stand.extra["downloaded"] = "1"
        stand.extra[WebLink.key] = track.webURL?.absoluteString
        stand.title = track.title
        stand.artwork = track.artwork ?? stand.artwork
        return stand
    }
}

/// Songs saved for offline listening: the files in Application Support/OpenMusic/Downloads and an index of them.
/// `AVPlaybackEngine` asks it before resolving a stream, so a downloaded song plays from the phone, online or not.
/// Safe to use from any thread.
public final class DownloadStore: @unchecked Sendable {
    public static let shared = DownloadStore()

    public let folder: URL
    private let indexFile: URL
    private let lock = NSLock()
    private var songs: [String: DownloadedSong] = [:]
    /// What went wrong reading the index at launch (damaged and set aside, partly read, taken from index.json.bak), for
    /// the notice. The saved songs' files stay either way. Nil when it read fine or there was none.
    public let loadProblem: SafeJSONFile.Problem?

    init(folder: URL = DownloadStore.defaultFolder) {
        self.folder = folder
        indexFile = folder.appendingPathComponent("index.json")
        try? FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        // Saved music can be downloaded again: keep it out of iCloud backups.
        var url = folder
        var values = URLResourceValues()
        values.isExcludedFromBackup = true
        try? url.setResourceValues(values)
        // An entry that can't be read is left out and the rest kept; a damaged index is set aside and the last good
        // version (index.json.bak) read instead. Nothing is written over unseen (SafeJSONFile).
        let read = SafeJSONFile.read(folder.appendingPathComponent("index.json")) { data in try DownloadStore.decodeIndex(data) }
        loadProblem = read.problem
        for song in read.value ?? [] where FileManager.default.fileExists(atPath: folder.appendingPathComponent(song.file).path) {
            songs[song.id] = song
        }
        // Partly read: what was read is written back at once (the index as it was is kept aside), so the next launch
        // reads a clean file instead of copying it aside and telling again.
        if let problem = loadProblem, problem.partlyRead, !problem.savesBlocked { writeLocked() }
    }

    private static func decodeIndex(_ data: Data) throws -> (value: [DownloadedSong], skipped: Int) {
        let entries = try JSONDecoder().decode([LenientSong].self, from: data)
        let list = entries.compactMap(\.song)
        return (list, entries.count - list.count)
    }

    public static var defaultFolder: URL {
        let support = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask).first
            ?? FileManager.default.temporaryDirectory
        return support.appendingPathComponent("OpenMusic", isDirectory: true).appendingPathComponent("Downloads", isDirectory: true)
    }

    /// Newest first.
    public var all: [DownloadedSong] {
        lock.lock(); defer { lock.unlock() }
        return songs.values.sorted { $0.date > $1.date }
    }

    public var totalBytes: Int64 {
        lock.lock(); defer { lock.unlock() }
        return songs.values.reduce(0) { $0 + $1.bytes }
    }

    public var count: Int {
        lock.lock(); defer { lock.unlock() }
        return songs.count
    }

    /// The download of a song, by the id of the song as chosen.
    public func song(_ id: String) -> DownloadedSong? {
        lock.lock(); defer { lock.unlock() }
        return songs[id]
    }

    /// The download a playing track belongs to: the track's own, or the song it stands in for.
    public func song(playing track: Track) -> DownloadedSong? {
        lock.lock(); defer { lock.unlock() }
        if let own = songs[track.id] { return own }
        if let original = track.extra["substituteFor"], let song = songs[original] {
            // A stand-in plays the saved file only when it is the saved copy (another match may differ).
            if song.source == nil || song.source?.providerID == track.providerID || track.extra["downloaded"] == "1" { return song }
        }
        return nil
    }

    public func fileURL(_ name: String) -> URL { folder.appendingPathComponent(name) }

    /// A local stream for a downloaded track, nil when it isn't downloaded (or its file is gone).
    public func playableStream(for track: Track) -> PlayableStream? {
        guard let song = song(playing: track) else { return nil }
        let url = fileURL(song.file)
        guard FileManager.default.fileExists(atPath: url.path) else { return nil }
        return PlayableStream(url: url, loudnessDB: song.loudnessDB, mimeType: song.file.hasSuffix(".mp3") ? "audio/mpeg" : "audio/mp4",
                              duration: song.duration)
    }

    public func save(_ song: DownloadedSong) {
        lock.lock()
        defer { lock.unlock() }
        songs[song.id] = song
        writeLocked()
    }

    /// Deletes a download's files and entry.
    public func remove(_ id: String) {
        lock.lock()
        let song = songs.removeValue(forKey: id)
        if song != nil { writeLocked() }
        lock.unlock()
        guard let song else { return }
        try? FileManager.default.removeItem(at: fileURL(song.file))
        if let canvas = song.canvasFile { try? FileManager.default.removeItem(at: fileURL(canvas)) }
        SilenceAnalyzer.shared.forget("file:" + song.file)
    }

    public func removeAll() {
        lock.lock()
        let all = Array(songs.values)
        songs = [:]
        writeLocked()
        lock.unlock()
        for song in all {
            try? FileManager.default.removeItem(at: fileURL(song.file))
            if let canvas = song.canvasFile { try? FileManager.default.removeItem(at: fileURL(canvas)) }
            SilenceAnalyzer.shared.forget("file:" + song.file)
        }
    }

    /// Writes the index; call with `lock` held, so two downloads finishing together write one after the other and the
    /// last write holds both (as Windows' DownloadStore.WriteLocked).
    private func writeLocked() {
        // An index that couldn't be opened at launch is left as it is until the next one.
        guard loadProblem?.savesBlocked != true, let data = try? JSONEncoder().encode(Array(songs.values)) else { return }
        // Atomic, keeping the version it replaces as index.json.bak.
        try? SafeJSONFile.write(data, to: indexFile)
    }
}

/// An entry of the downloads index, or nil when it can't be read (the rest still load).
private struct LenientSong: Decodable {
    let song: DownloadedSong?

    init(from decoder: any Decoder) throws {
        song = try? DownloadedSong(from: decoder)
    }
}
