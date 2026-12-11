import Foundation

/// Songs saved for offline listening: the files in Application Support/OpenMusic/Downloads and an index of them.
/// `AVPlaybackEngine` asks it before resolving a stream, so a downloaded song plays from the phone, online or not.
/// Safe to use from any thread.
public final class DownloadStore: @unchecked Sendable {
    public static let shared = DownloadStore()

    public let folder: URL
    private let indexFile: URL
    private let lock = NSLock()
    private var songs: [String: DownloadedSong] = [:]

    init(folder: URL = DownloadStore.defaultFolder) {
        self.folder = folder
        indexFile = folder.appendingPathComponent("index.json")
        try? FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        // Saved music can be downloaded again: keep it out of iCloud backups.
        var url = folder
        var values = URLResourceValues()
        values.isExcludedFromBackup = true
        try? url.setResourceValues(values)
        if let data = try? Data(contentsOf: indexFile) {
            songs = DownloadedSong.index(from: data) { FileManager.default.fileExists(atPath: folder.appendingPathComponent($0).path) }
        }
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
        return DownloadedSong.lookup(playing: track, in: songs)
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
        songs[song.id] = song
        let snapshot = Array(songs.values)
        lock.unlock()
        write(snapshot)
    }

    /// Deletes a download's files and entry.
    public func remove(_ id: String) {
        lock.lock()
        let song = songs.removeValue(forKey: id)
        let snapshot = Array(songs.values)
        lock.unlock()
        guard let song else { return }
        try? FileManager.default.removeItem(at: fileURL(song.file))
        if let canvas = song.canvasFile { try? FileManager.default.removeItem(at: fileURL(canvas)) }
        SilenceAnalyzer.shared.forget("file:" + song.file)
        write(snapshot)
    }

    public func removeAll() {
        lock.lock()
        let all = Array(songs.values)
        songs = [:]
        lock.unlock()
        for song in all {
            try? FileManager.default.removeItem(at: fileURL(song.file))
            if let canvas = song.canvasFile { try? FileManager.default.removeItem(at: fileURL(canvas)) }
            SilenceAnalyzer.shared.forget("file:" + song.file)
        }
        write([])
    }

    private func write(_ snapshot: [DownloadedSong]) {
        guard let data = try? JSONEncoder().encode(snapshot) else { return }
        try? data.write(to: indexFile, options: .atomic)
    }
}
