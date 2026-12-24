import Foundation

/// Songs saved for offline listening: the files in Application Support/OpenMusic/Downloads and an index of them.
/// `AVPlaybackEngine` asks it before resolving a stream, so a downloaded song plays from the phone, online or not.
/// Safe to use from any thread.
public final class DownloadStore: @unchecked Sendable {
    public static let shared = DownloadStore()

    public let folder: URL
    /// The index holds every song, its lyrics too: written once for songs that come close together, away from whoever saves.
    /// `flush` before the app may end.
    private let index: LateFile<[String: DownloadedSong]>
    private let listed: ListedDownloads
    private let lock = NSLock()
    private var songs: [String: DownloadedSong] = [:]
    /// The songs whose file holds another version, found when the index was read.
    private var anotherVersion: Set<String> = []
    /// What went wrong reading the index at launch (damaged and set aside, partly read, taken from index.json.bak), for
    /// the notice. The saved songs' files stay either way. Nil when it read fine or there was none.
    public let loadProblem: SafeJSONFile.Problem?

    init(folder: URL = DownloadStore.defaultFolder) {
        self.folder = folder
        let indexFile = folder.appendingPathComponent("index.json")
        try? FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        // Saved music can be downloaded again: keep it out of iCloud backups.
        var url = folder
        var values = URLResourceValues()
        values.isExcludedFromBackup = true
        try? url.setResourceValues(values)
        // An entry that can't be read is left out and the rest kept; a damaged index is set aside and the last good
        // version (index.json.bak) read instead. Nothing is written over unseen (SafeJSONFile).
        let read = SafeJSONFile.read(indexFile) { data in try DownloadStore.decodeIndex(data) }
        loadProblem = read.problem
        // An index that couldn't be opened at launch is left as it is until the next one.
        let isBlocked = read.problem?.savesBlocked == true
        let listed = ListedDownloads()
        self.listed = listed
        index = LateFile { songs in
            guard !isBlocked else { return }
            // Atomic, keeping the version it replaces as index.json.bak.
            try SafeJSONFile.write(try JSONEncoder().encode(Array(songs.values)), to: indexFile)
            listed.wrote(songs.values)
        }
        for song in read.value ?? [] where FileManager.default.fileExists(atPath: folder.appendingPathComponent(song.file).path) {
            songs[song.id] = song
        }
        anotherVersion = Set(songs.values.filter(\.holdsAnotherVersion).map(\.id))
        listed.wrote(songs.values)
        // Partly read: what was read is written back at once (the index as it was is kept aside), so the next launch
        // reads a clean file instead of copying it aside and telling again.
        if read.problem?.partlyRead == true {
            index.set(songs)
            index.flush()
        }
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
        // Sorted without the lock: the player asks for its songs meanwhile.
        lock.withLock { songs }.values.sorted { $0.date > $1.date }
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

    /// The download that may play for a song: not one that `holdsAnotherVersion`.
    public func playableSong(_ id: String) -> DownloadedSong? {
        lock.lock(); defer { lock.unlock() }
        return anotherVersion.contains(id) ? nil : songs[id]
    }

    /// Whether a saved song's file holds another version of it. It isn't played, and it stays until the song is downloaded again
    /// (`save`) or removed.
    public func holdsAnotherVersion(_ id: String) -> Bool {
        lock.lock(); defer { lock.unlock() }
        return anotherVersion.contains(id)
    }

    /// The download a playing track belongs to: the track's own, or the song it stands in for. Not one that
    /// `holdsAnotherVersion`.
    public func song(playing track: Track) -> DownloadedSong? {
        lock.lock(); defer { lock.unlock() }
        return DownloadedSong.lookup(playing: track, in: songs).flatMap { anotherVersion.contains($0.id) ? nil : $0 }
    }

    public func fileURL(_ name: String) -> URL { folder.appendingPathComponent(name) }

    /// A local stream for a downloaded track, nil when it isn't downloaded (or its file is gone).
    public func playableStream(for track: Track) -> PlayableStream? {
        guard let song = song(playing: track) else { return nil }
        let url = fileURL(song.file)
        guard FileManager.default.fileExists(atPath: url.path) else { return nil }
        return PlayableStream(url: url, loudnessDB: song.loudnessDB, mimeType: song.file.hasSuffix(".mp3") ? "audio/mpeg" : "audio/mp4",
                              duration: LoopedUploads.shared.pass(of: song.audioID ?? track.id) ?? song.duration, audioID: song.audioID)
    }

    public func save(_ song: DownloadedSong) {
        lock.withLock {
            songs[song.id] = song
            anotherVersion.remove(song.id)
            index.set(songs)
        }
    }

    /// Deletes a download's files and entry.
    public func remove(_ id: String) { remove([id]) }

    /// The files go at once and the index follows: should the app end in between, an entry without its file is left out at the
    /// next launch, so a removed song doesn't come back.
    public func remove(_ ids: [String]) {
        delete(lock.withLock {
            let gone = ids.compactMap { songs.removeValue(forKey: $0) }
            anotherVersion.subtract(ids)
            if !gone.isEmpty { index.set(songs) }
            return gone
        })
    }

    public func removeAll() {
        delete(lock.withLock {
            defer {
                songs = [:]
                anotherVersion = []
                index.set(songs)
            }
            return Array(songs.values)
        })
    }

    /// Everything saved and removed so far is in the index on the disk. False when it couldn't be written.
    @discardableResult public func flush() -> Bool { index.flush() }

    /// Why the index couldn't be written. It is tried again after a minute, with the next change and by `flush`.
    public var writeFailure: (any Error)? { index.failure }

    /// `told` is called when the index couldn't be written, and when it can be again. Any thread.
    public func watchWrites(_ told: @escaping @Sendable () -> Void) { index.watch(told) }

    /// The saved songs the index on the disk lacks, oldest first: whoever keeps the waiting downloads keeps these, too.
    public func unlisted(besides: Set<String> = []) -> [DownloadedSong] {
        listed.missing(from: lock.withLock { songs }.values, besides: besides)
    }

    /// Takes in songs that were saved but missed the index, when their files are there in full.
    public func adopt(_ missed: [DownloadedSong]) {
        let whole = missed.compactMap(\.checked).filter { $0.isWhole(in: folder) }
        lock.withLock {
            let new = whole.filter { songs[$0.id] == nil }
            guard !new.isEmpty else { return }
            for song in new {
                songs[song.id] = song
                if song.holdsAnotherVersion { anotherVersion.insert(song.id) }
            }
            index.set(songs)
        }
    }

    private func delete(_ gone: [DownloadedSong]) {
        for song in gone {
            try? FileManager.default.removeItem(at: fileURL(song.file))
            if let canvas = song.canvasFile { try? FileManager.default.removeItem(at: fileURL(canvas)) }
            SilenceAnalyzer.shared.forget("file:" + song.file)
        }
    }
}

/// An entry of the downloads index, or nil when it can't be read (the rest still load).
private struct LenientSong: Decodable {
    let song: DownloadedSong?

    init(from decoder: any Decoder) throws {
        song = (try? DownloadedSong(from: decoder))?.checked
    }
}
