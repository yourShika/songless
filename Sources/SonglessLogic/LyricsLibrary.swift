import Foundation

/// The lyrics of the songs heard last, kept on this device: for Your Music's search, and so that a song heard again needs
/// no lookup. One small file a song; beyond `maxSongs` those go that weren't used for longest. Only the
/// listener's own devices are given them (`SongPacks`). Port:
/// windows/src/OpenMusic.Core/Library/LyricsLibrary.cs.
///
/// An actor: files are read and written off the main thread, one after the other.
public actor LyricsLibrary {
    /// About 4 KB a song.
    public static let maxSongs = 1000
    /// Synced lyrics are used again without a lookup for so long; others are asked for again, they may be better by now.
    public static let fresh: TimeInterval = 30 * 24 * 3600

    /// A song and its lyrics as the service has them (not moved).
    public struct Kept: Codable, Sendable {
        public var track: Track
        public var lyrics: Lyrics
        /// Which lyrics (`LyricsRecord.choice`); nil: the ones Songless found.
        public var choice: String?
        public var at: Date

        public init(track: Track, lyrics: Lyrics, choice: String? = nil, at: Date) {
            self.track = track
            self.lyrics = lyrics
            self.choice = choice
            self.at = at
        }
    }

    private let directory: URL
    private let maxSongs: Int
    private let now: @Sendable () -> Date
    /// The search's entries, once something was searched; let go with `forgetIndex`.
    private var index: [String: LyricsSearchEntry]?
    /// Newest first.
    private var order: [String] = []

    public init(directory: URL, maxSongs: Int = LyricsLibrary.maxSongs, now: @escaping @Sendable () -> Date = { Date() }) {
        self.directory = directory
        self.maxSongs = maxSongs
        self.now = now
    }

    private func file(_ id: String) -> URL { directory.appendingPathComponent(Self.name(id) + ".json") }

    /// A file name for any id.
    static func name(_ id: String) -> String {
        let safe = id.unicodeScalars.map { ($0.value < 128 && ($0.properties.isAlphabetic || $0.properties.numericType != nil)) || $0 == "-" || $0 == "_" ? Character($0) : "." }
        // Upper and lower case count in YouTube's ids, not in every file system.
        var hash: UInt64 = 0xcbf2_9ce4_8422_2325
        for byte in id.utf8 {
            hash ^= UInt64(byte)
            hash = hash &* 0x100_0000_01b3
        }
        return String(safe.prefix(80)) + "-" + String(hash, radix: 16)
    }

    // MARK: Keeping

    /// Keeps a song's lyrics; the ones it had go. Lyrics without any text aren't worth it.
    /// `at`: when they were found, if another device did.
    public func keep(_ track: Track, lyrics: Lyrics, choice: String? = nil, at: Date? = nil) {
        guard lyrics.lines.contains(where: { LyricsTranslation.key($0.text) != nil }) else { return remove(track.id) }
        var song = track
        // What plays it (a download, a stand-in) is found out again.
        song.extra = [:]
        guard let data = try? JSONEncoder().encode(Kept(track: song, lyrics: lyrics, choice: choice, at: at ?? now())) else { return }
        try? FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
        guard (try? data.write(to: file(track.id), options: .atomic)) != nil else { return }
        stamp(track.id)
        saved += 1
        if index != nil { put(track.id, lyrics) }
        // Not on every song: counting the files costs more than one too many.
        if saved % 20 == 1 { trim() }
    }

    private var saved = 0

    /// The file's date says when the song was heard last: the order of the search, and what goes first.
    private func stamp(_ id: String) {
        try? FileManager.default.setAttributes([.modificationDate: now()], ofItemAtPath: file(id).path)
    }

    private func use(_ id: String) {
        stamp(id)
        guard let place = order.firstIndex(of: id) else { return }
        order.remove(at: place)
        order.insert(id, at: 0)
    }

    public func remove(_ id: String) {
        try? FileManager.default.removeItem(at: file(id))
        index?[id] = nil
        order.removeAll { $0 == id }
    }

    /// The kept lyrics of a song, whatever their age.
    public func lyrics(_ id: String) -> Kept? { read(file(id)) }

    /// The lyrics to show without asking anyone: the ones chosen by hand whenever they were kept, else found ones that are
    /// synced and not older than `fresh`. `renews`: the song plays, so it counts
    /// among the last ones again (not in a Private Session).
    public func usable(_ id: String, choice: String?, renews: Bool = true) -> Lyrics? {
        guard let kept = lyrics(id), kept.choice == choice else { return nil }
        if choice == nil {
            let age = now().timeIntervalSince(kept.at)
            guard kept.lyrics.isSynced, age >= 0, age < Self.fresh else { return nil }
        }
        if renews { use(id) }
        return kept.lyrics
    }

    /// When nobody can be asked: whatever is kept of the song, of any age, with or without times.
    public func standIn(_ id: String, renews: Bool = true) -> Lyrics? {
        guard let kept = lyrics(id) else { return nil }
        if renews { use(id) }
        return kept.lyrics
    }

    private func read(_ url: URL) -> Kept? {
        guard let data = try? Data(contentsOf: url) else { return nil }
        return try? JSONDecoder().decode(Kept.self, from: data)
    }

    /// How many songs, and their size.
    public func size() -> (songs: Int, bytes: Int) {
        let files = self.files()
        return (files.count, files.reduce(0) { $0 + $1.bytes })
    }

    /// Everything goes.
    public func clear() {
        try? FileManager.default.removeItem(at: directory)
        index = nil
        elsewhere = [:]
        order = []
    }

    private func files() -> [(url: URL, date: Date, bytes: Int)] {
        let keys: [URLResourceKey] = [.contentModificationDateKey, .fileSizeKey]
        let urls = (try? FileManager.default.contentsOfDirectory(at: directory, includingPropertiesForKeys: keys)) ?? []
        return urls.filter { $0.pathExtension == "json" }.map { url in
            let values = try? url.resourceValues(forKeys: Set(keys))
            return (url, values?.contentModificationDate ?? .distantPast, values?.fileSize ?? 0)
        }
    }

    private func trim() {
        let files = self.files()
        guard files.count > maxSongs else { return }
        for old in files.sorted(by: { $0.date > $1.date }).dropFirst(maxSongs) {
            if index != nil, let id = read(old.url)?.track.id {
                index?[id] = nil
                order.removeAll { $0 == id }
            }
            try? FileManager.default.removeItem(at: old.url)
        }
    }

    // MARK: Searching

    private func put(_ id: String, _ lyrics: Lyrics) {
        index?[id] = LyricsSearchEntry(id: id, lyrics: lyrics)
        order.removeAll { $0 == id }
        if index?[id] != nil { order.insert(id, at: 0) }
    }

    /// Reads what is kept, newest first, with a pause after every few files, so a phone doesn't notice. Nothing the second
    /// time. Stops when the search was cancelled, and starts over with the next.
    private func buildIndex() async {
        guard index == nil else { return }
        var entries: [String: LyricsSearchEntry] = [:]
        var ids: [String] = []
        for (i, file) in files().sorted(by: { $0.date > $1.date }).enumerated() {
            if i % 25 == 24 {
                try? await Task.sleep(for: .milliseconds(4))
                if Task.isCancelled { return }
                // Another search built it meanwhile.
                if index != nil { return }
            }
            guard let kept = read(file.url), let entry = LyricsSearchEntry(id: kept.track.id, lyrics: kept.lyrics),
                  entries.updateValue(entry, forKey: kept.track.id) == nil else { continue }
            ids.append(kept.track.id)
        }
        index = entries
        order = ids
    }

    /// Low memory, or the search was left.
    public func forgetIndex() {
        index = nil
        elsewhere = [:]
        order = []
    }

    /// The entries of lyrics kept elsewhere (downloads), made once; `entry` nil: nothing to find in them.
    private var elsewhere: [String: (lyrics: Lyrics, entry: LyricsSearchEntry?)] = [:]

    /// Makes what is missing, with a pause after every few songs like `buildIndex`. A song that is gone from `others` goes
    /// here too, one whose lyrics changed is read again (the same array compares at once). False when the search was
    /// cancelled: what is made so far stays for the next.
    private func indexOthers(_ others: [(track: Track, lyrics: Lyrics)]) async -> Bool {
        var made = 0
        for (track, lyrics) in others where elsewhere[track.id]?.lyrics != lyrics {
            if made % 25 == 24 {
                try? await Task.sleep(for: .milliseconds(4))
                if Task.isCancelled { return false }
            }
            elsewhere[track.id] = (lyrics, LyricsSearchEntry(id: track.id, lyrics: lyrics))
            made += 1
        }
        if elsewhere.count > others.count {
            let there = Set(others.map(\.track.id))
            elsewhere = elsewhere.filter { there.contains($0.key) }
        }
        return true
    }

    /// A song found by a line of its lyrics.
    public struct Found: Sendable, Identifiable {
        public let track: Track
        public let text: String
        /// When the line is sung, as the source times it. Nil when the lyrics have no times.
        public let time: TimeInterval?

        public var id: String { track.id }

        public init(track: Track, text: String, time: TimeInterval?) {
            self.track = track
            self.text = text
            self.time = time
        }
    }

    /// The songs whose lyrics hold `query`. `others` are songs whose lyrics are kept elsewhere (downloads).
    public func search(_ query: String, others: [(track: Track, lyrics: Lyrics)] = []) async -> [Found] {
        guard LyricsSearch.isWorthIt(query) else { return [] }
        guard await indexOthers(others) else { return [] }
        await buildIndex()
        guard !Task.isCancelled, let index else { return [] }
        let known = order.compactMap { index[$0] }
        var byID: [String: (track: Track, lyrics: Lyrics)] = [:]
        var more: [LyricsSearchEntry] = []
        for song in others where index[song.track.id] == nil && byID[song.track.id] == nil {
            byID[song.track.id] = song
            if let entry = elsewhere[song.track.id]?.entry { more.append(entry) }
        }
        return LyricsSearch.hits(query, in: known + more).compactMap { hit in
            let song = byID[hit.id] ?? lyrics(hit.id).map { ($0.track, $0.lyrics) }
            guard let (track, lyrics) = song, lyrics.lines.indices.contains(hit.line) else { return nil }
            let line = lyrics.lines[hit.line]
            return Found(track: track, text: line.text.trimmingCharacters(in: .whitespaces), time: line.time)
        }
    }
}
