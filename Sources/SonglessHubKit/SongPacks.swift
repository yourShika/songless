import Foundation
import SonglessLogic

/// What is in the packs of a song (hub/PROTOCOL.md 7e; SongPacks.cs in the C# apps): its lyrics, its Canvas, and its audio
/// when it was played.
public enum SongPacks {
    private static let soon: TimeInterval = 1.5
    /// More isn't taken or given (8 s of 1080p is about 4 MB).
    public static let maxCanvasBytes = 48 * 1024 * 1024

    // MARK: Lyrics

    public static func lyricsKey(_ song: String) -> String { "lyrics:" + song }

    public static func lyrics(_ library: LyricsLibrary, _ song: String) async -> SongPack? {
        guard let kept = await library.lyrics(song), let data = try? JSONEncoder().encode(kept.lyrics) else { return nil }
        var info: [String: String] = [:]
        if let choice = kept.choice { info["choice"] = choice }
        // Only iPhones read word times: the others would keep these without them.
        if kept.lyrics.lines.contains(where: { $0.words != nil }) { info["words"] = "1" }
        return SongPack(key: lyricsKey(song), items: [PackItem(kind: PackKind.lyrics, bytes: data, info: info, at: Int64(kept.at.timeIntervalSince1970 * 1000))])
    }

    /// Another device's lyrics of the song, when they'd be good enough if they were kept here: the same choice, or found
    /// ones that are synced and not old. And when they were found.
    public static func askLyrics(_ packs: PackExchange?, _ song: String, choice: String?) async -> (lyrics: Lyrics, at: Date)? {
        await packs?.ask(lyricsKey(song), first: soon, whole: 3) { readLyrics($0, choice: choice, now: Date()) }
    }

    static func readLyrics(_ pack: SongPack, choice: String?, now: Date) -> (lyrics: Lyrics, at: Date)? {
        guard let item = pack.item(PackKind.lyrics), let at = item.at, item.info["choice"] == choice,
              let lyrics = try? JSONDecoder().decode(Lyrics.self, from: item.bytes), !lyrics.lines.isEmpty else { return nil }
        let found = min(now, Date(timeIntervalSince1970: Double(at) / 1000))
        guard choice != nil || lyrics.isSynced && now.timeIntervalSince(found) < LyricsLibrary.fresh else { return nil }
        return (lyrics, found)
    }

    // MARK: Canvas

    public static func canvasKey(_ song: String) -> String { "canvas:" + song }

    public static func canvas(_ saved: SavedCanvas?, _ song: String) -> SongPack? {
        guard let saved, let size = try? FileManager.default.attributesOfItem(atPath: saved.file.path)[.size] as? NSNumber,
              size.intValue <= maxCanvasBytes, let bytes = try? Data(contentsOf: saved.file) else { return nil }
        var info = ["video": saved.videoID]
        if let choice = saved.choice { info["choice"] = choice }
        if saved.isCropped { info["cropped"] = "1" }
        return SongPack(key: canvasKey(song), items: [PackItem(kind: PackKind.canvas, bytes: bytes, info: info)])
    }

    /// `choice`: the name of the stretch the listener chose; nil: the clip Songless finds.
    public static func askCanvas(_ packs: PackExchange?, _ song: String, choice: String?) async -> CanvasPiece? {
        await packs?.ask(canvasKey(song), first: soon, whole: 15) { readCanvas($0, choice: choice) }
    }

    static func readCanvas(_ pack: SongPack, choice: String?) -> CanvasPiece? {
        guard let item = pack.item(PackKind.canvas), item.info["choice"] == choice, let video = item.info["video"], isVideoID(video),
              item.bytes.count >= 1000, item.bytes.count <= maxCanvasBytes, item.bytes.dropFirst(4).prefix(4) == Data("ftyp".utf8) else { return nil }
        func number(_ name: String) -> Double? {
            guard let value = item.info[name].flatMap(Double.init), value >= 0, value < 600 else { return nil }
            return value
        }
        return CanvasPiece(videoID: video, video: item.bytes, start: number("start"), length: number("length"), isCropped: item.info["cropped"] != nil)
    }

    /// Eleven of YouTube's letters: it becomes a file's name.
    private static func isVideoID(_ id: String) -> Bool {
        id.utf8.count == 11 && id.utf8.allSatisfy { (48...57).contains($0) || (65...90).contains($0) || (97...122).contains($0) || $0 == 45 || $0 == 95 }
    }

    // MARK: Audio

    /// A played song's audio for another device.
    public static func played(_ songs: PlayedSongs, _ song: String) -> GivenSong? {
        songs.giving(song).map {
            GivenSong(file: $0.url, format: $0.url.pathExtension.lowercased(), durationMs: $0.entry.duration.map { Int64($0 * 1000) }, loudnessDb: $0.entry.loudnessDB)
        }
    }
}

/// A song that was played or downloaded on another device comes from there before YouTube is asked for it, and is kept with
/// this one's played songs (`PlayedSongs`).
public actor PlayedElsewhere {
    /// A song nobody had isn't asked for again so soon (the player, Flow and the silence ask one after the other).
    private static let miss: TimeInterval = 300

    private let songs: PlayedSongs
    private let packs: PackExchange
    private let formats: [String]
    private let now: @Sendable () -> TimeInterval
    private var running: [String: Task<Bool, Never>] = [:]
    private var missed: [String: TimeInterval] = [:]

    /// `formats`: file extensions this device plays.
    public init(songs: PlayedSongs, packs: PackExchange, formats: [String], now: @escaping @Sendable () -> TimeInterval = { ProcessInfo.processInfo.systemUptime }) {
        self.songs = songs
        self.packs = packs
        self.formats = formats
        self.now = now
    }

    /// Whether the song is kept here now, after at most `patience` seconds: YouTube takes about one. It goes on coming.
    public func fetch(_ track: Track, patience: TimeInterval) async -> Bool {
        guard let work = await start(track) else { return false }
        return await withCheckedContinuation { continuation in
            let first = First(continuation)
            let clock = Task {
                try? await Task.sleep(nanoseconds: UInt64(patience * 1_000_000_000))
                first.answer(false)
            }
            Task {
                first.answer(await work.value)
                clock.cancel()
            }
        }
    }

    /// Whether the song is kept here now.
    public func fetch(_ track: Track) async -> Bool { await start(track)?.value ?? false }

    /// The first answer counts.
    private final class First: @unchecked Sendable {
        private let lock = NSLock()
        private var continuation: CheckedContinuation<Bool, Never>?
        init(_ continuation: CheckedContinuation<Bool, Never>) { self.continuation = continuation }
        func answer(_ value: Bool) {
            let waiting = lock.withLock { () -> CheckedContinuation<Bool, Never>? in
                defer { continuation = nil }
                return continuation
            }
            waiting?.resume(returning: value)
        }
    }

    private func start(_ track: Track) async -> Task<Bool, Never>? {
        let id = track.id
        if let work = running[id] { return work }
        guard songs.wants(track), missed[id].map({ now() - $0 >= Self.miss }) ?? true, await packs.hasGivers(SongFiles.gives) else { return nil }
        // Another one may have begun meanwhile.
        if let work = running[id] { return work }
        let songs = songs, packs = packs, formats = formats
        let work = Task { () -> Bool in
            let kept = await songs.keep(track) { folder in
                await packs.askSong(id, formats: formats) { got, file -> PlayedSongs.Fetched? in
                    // Another song's audio (the copy of one the service can't play) isn't this one.
                    guard got.source == nil else { return nil }
                    let name = PackExchange.name(of: id) + "." + got.format
                    let target = folder.appendingPathComponent(name)
                    try? FileManager.default.removeItem(at: target)
                    guard (try? FileManager.default.moveItem(at: file, to: target)) != nil else { return nil }
                    return PlayedSongs.Fetched(file: name, bytes: got.bytes, duration: got.durationMs.map { Double($0) / 1000 }, loudnessDB: got.loudnessDb)
                } ?? PlayedSongs.Fetched(file: "", bytes: 0)
            }
            ended(id, kept)
            return kept
        }
        running[id] = work
        return work
    }

    private func ended(_ id: String, _ kept: Bool) {
        running[id] = nil
        guard !kept else { return }
        if missed.count > 500 { missed = [:] }
        missed[id] = now()
    }
}
