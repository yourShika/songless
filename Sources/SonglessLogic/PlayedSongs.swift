import Foundation

/// The audio of YouTube Music songs that were played. A song heard again comes from here: YouTube isn't asked for it, so
/// it blocks this network less often, and it also plays while it does. Holds up to `limit` bytes; the songs not heard for
/// the longest time make room. Not a download: it may go at any time, iOS empties the folder when it needs the space.
/// Port of windows/src/OpenMusic.Core/Library/PlayedSongs.cs, same rules. Thread-safe.
public final class PlayedSongs: @unchecked Sendable {
    /// One song. `duration` and `loudnessDB` as its stream had them.
    public struct Entry: Codable, Equatable, Sendable {
        public var id: String
        public var file: String
        public var bytes: Int64
        public var duration: Double?
        public var loudnessDB: Double?
        /// Last heard, seconds since 1970.
        public var used: Int64
    }

    /// What a fetch saved into the folder.
    public struct Fetched: Sendable {
        public var file: String
        public var bytes: Int64
        public var duration: Double?
        public var loudnessDB: Double?

        public init(file: String, bytes: Int64, duration: Double? = nil, loudnessDB: Double? = nil) {
            self.file = file
            self.bytes = bytes
            self.duration = duration
            self.loudnessDB = loudnessDB
        }
    }

    public static let megabyte: Int64 = 1_000_000
    /// The limits offered, in megabytes; 0: nothing is kept.
    public static let limits = [0, 500, 1000, 2000, 5000]
    public static let defaultLimit = 1000
    /// A long set isn't kept: it would push out a dozen songs.
    public static let longestSong: Double = 15 * 60
    /// This much stays free on the disk.
    public static let reserve = 1000 * megabyte
    /// A song that couldn't be fetched isn't tried again for this long (s).
    public static let rest: TimeInterval = 30 * 60
    private static let indexName = "played.json"
    static let limitKey = "playback.playedSongsLimit"

    public static let shared = PlayedSongs(
        folder: FileManager.default.urls(for: .cachesDirectory, in: .userDomainMask)[0].appendingPathComponent("PlayedSongs", isDirectory: true),
        limit: Int64(savedLimit) * megabyte)

    /// The limit chosen in Settings, in megabytes.
    public static var savedLimit: Int {
        get { UserDefaults.standard.object(forKey: limitKey) as? Int ?? defaultLimit }
        set {
            UserDefaults.standard.set(newValue, forKey: limitKey)
            shared.limit = Int64(newValue) * megabyte
        }
    }

    public let folder: URL
    private let lock = NSLock()
    private var songs: [String: Entry] = [:]
    private var failed: [String: Date] = [:]
    private var running: Set<String> = []
    private var asks: (@Sendable (Track) async -> Bool)?
    private var bound: Int64
    private let now: @Sendable () -> Date
    private let free: @Sendable (URL) -> Int64?

    public init(folder: URL, limit: Int64, now: @escaping @Sendable () -> Date = { Date() }, freeSpace: (@Sendable (URL) -> Int64?)? = nil) {
        self.folder = folder
        self.now = now
        bound = max(0, limit)
        free = freeSpace ?? Self.freeSpace
        if let data = try? Data(contentsOf: folder.appendingPathComponent(Self.indexName)),
           let entries = try? JSONDecoder().decode([Entry].self, from: data) {
            for entry in entries where !entry.file.isEmpty && !entry.file.contains("/")
                && FileManager.default.fileExists(atPath: folder.appendingPathComponent(entry.file).path) {
                songs[entry.id] = entry
            }
        }
        sweep()
        trim(for: 0)
    }

    /// Bytes to hold at most; 0 keeps nothing and empties it.
    public var limit: Int64 {
        get { lock.withLock { bound } }
        set {
            lock.withLock {
                bound = max(0, newValue)
                if trim(for: 0) { write() }
            }
        }
    }

    public var count: Int { lock.withLock { songs.count } }
    public var totalBytes: Int64 { lock.withLock { songs.values.reduce(0) { $0 + $1.bytes } } }
    public func has(_ track: Track) -> Bool { lock.withLock { songs[track.id] != nil } }

    /// Whether a file is one of these (not a download).
    public func holds(_ url: URL) -> Bool {
        url.isFileURL && url.deletingLastPathComponent().standardizedFileURL.path == folder.standardizedFileURL.path
    }

    /// The kept audio of a song, or nil. It counts as heard now.
    public func song(_ track: Track) -> (url: URL, entry: Entry)? {
        lock.withLock {
            guard var entry = songs[track.id] else { return nil }
            let url = folder.appendingPathComponent(entry.file)
            guard FileManager.default.fileExists(atPath: url.path) else {
                songs[track.id] = nil
                write()
                return nil
            }
            // Asked several times per song (opened, measured): written once a minute at most.
            let time = Int64(now().timeIntervalSince1970)
            if time - entry.used > 60 {
                entry.used = time
                songs[track.id] = entry
                write()
            }
            return (url, entry)
        }
    }

    /// The kept audio of a song for another device; it doesn't count as heard here.
    public func giving(_ id: String) -> (url: URL, entry: Entry)? {
        lock.withLock {
            guard let entry = songs[id] else { return nil }
            let url = folder.appendingPathComponent(entry.file)
            return FileManager.default.fileExists(atPath: url.path) ? (url, entry) : nil
        }
    }

    /// Asks the listener's other devices for a song before YouTube is asked, and says whether it is kept here now. Set by
    /// the app.
    public var elsewhere: (@Sendable (Track) async -> Bool)? {
        get { lock.withLock { asks } }
        set { lock.withLock { asks = newValue } }
    }

    /// Whether the song is worth fetching now: YouTube's, not too long, not here, and not just failed.
    public func wants(_ track: Track) -> Bool {
        guard track.provider == .youtubeMusic, (track.duration ?? 0) <= Self.longestSong else { return false }
        return lock.withLock { wantsLocked(track.id) }
    }

    private func wantsLocked(_ id: String) -> Bool {
        bound > 0 && songs[id] == nil && !running.contains(id) && !(failed[id].map { now().timeIntervalSince($0) < Self.rest } ?? false)
    }

    /// Fetches the song: `fetch` saves a file into `folder`. False when it wasn't wanted or couldn't be had.
    @discardableResult
    public func keep(_ track: Track, fetch: @Sendable (URL) async throws -> Fetched) async -> Bool {
        guard wants(track), lock.withLock({ running.insert(track.id).inserted }) else { return false }
        defer { lock.withLock { _ = running.remove(track.id) } }
        try? FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        if let left = free(folder), left < Self.reserve { return false }
        do {
            let got = try await fetch(folder)
            return lock.withLock {
                // Nobody had it there: it may be fetched from elsewhere.
                guard !got.file.isEmpty else { return false }
                guard got.bytes > 0, got.bytes <= bound else {
                    // Too big, or turned off meanwhile.
                    try? FileManager.default.removeItem(at: folder.appendingPathComponent(got.file))
                    return false
                }
                trim(for: got.bytes)
                songs[track.id] = Entry(id: track.id, file: got.file, bytes: got.bytes, duration: got.duration ?? track.duration,
                                        loudnessDB: got.loudnessDB, used: Int64(now().timeIntervalSince1970))
                write()
                return true
            }
        } catch {
            lock.withLock {
                if failed.count > 300 { failed.removeAll() }
                failed[track.id] = now()
            }
            return false
        }
    }

    /// A kept file didn't play: it goes, and the song streams. False when `url` isn't its file.
    @discardableResult
    public func drop(_ track: Track, _ url: URL) -> Bool {
        guard holds(url) else { return false }
        return lock.withLock {
            guard let entry = songs[track.id], entry.file == url.lastPathComponent else { return false }
            songs[track.id] = nil
            failed[track.id] = now()
            try? FileManager.default.removeItem(at: url)
            write()
            return true
        }
    }

    public func clear() {
        lock.withLock {
            for entry in songs.values { try? FileManager.default.removeItem(at: folder.appendingPathComponent(entry.file)) }
            songs.removeAll()
            failed.removeAll()
            write()
        }
    }

    /// Makes room for `coming` bytes, the longest unheard first. Under the lock (or from `init`).
    @discardableResult
    private func trim(for coming: Int64) -> Bool {
        var total = songs.values.reduce(coming) { $0 + $1.bytes }
        guard total > bound else { return false }
        for entry in songs.values.sorted(by: { ($0.used, $0.id) < ($1.used, $1.id) }) where total > bound {
            songs[entry.id] = nil
            // (A song that plays right now plays on: its file is open.)
            try? FileManager.default.removeItem(at: folder.appendingPathComponent(entry.file))
            total -= entry.bytes
        }
        return true
    }

    /// Files nothing lists any more: a fetch the app was closed in.
    private func sweep() {
        let known = Set(songs.values.map(\.file))
        for name in (try? FileManager.default.contentsOfDirectory(atPath: folder.path)) ?? [] where name != Self.indexName && !known.contains(name) {
            try? FileManager.default.removeItem(at: folder.appendingPathComponent(name))
        }
    }

    private func write() {
        guard let data = try? JSONEncoder().encode(songs.values.sorted { $0.used < $1.used }) else { return }
        try? FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        try? data.write(to: folder.appendingPathComponent(Self.indexName), options: .atomic)
    }

    private static func freeSpace(_ folder: URL) -> Int64? {
        #if canImport(Darwin)
        let values = try? folder.resourceValues(forKeys: [.volumeAvailableCapacityForImportantUsageKey])
        return values?.volumeAvailableCapacityForImportantUsage.flatMap { $0 > 0 ? $0 : nil }
        #else
        return nil
        #endif
    }
}
