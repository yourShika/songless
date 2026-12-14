import Foundation

/// Packs and played songs from device to device (hub/PROTOCOL.md 7e; PackExchange.cs in the C# apps): before a service is
/// asked for a song's lyrics, its clip, its audio, a playlist or an album, the listener's other devices are, and this one
/// gives them what it has. They go the way of downloaded songs: part by part, only at home and only encrypted.
public actor PackExchange {
    /// Another device that gives something now.
    public struct Giver: Sendable {
        public var id: String
        public var kind: String
        public init(id: String, kind: String) {
            self.id = id
            self.kind = kind
        }
    }

    /// A pack is made once for all its parts, and again when it is asked for later.
    private static let keeps: TimeInterval = 60
    /// A device that didn't answer in time (a phone asleep) isn't waited for again so soon.
    private static let rest: TimeInterval = 120

    private let folder: URL
    private let givers: @Sendable (_ gives: String) async -> [Giver]
    private let askOne: @Sendable (SongAsk) async throws -> SongPart
    private let find: @Sendable (String) async -> SongPack?
    private let log: @Sendable (String) -> Void
    private let now: @Sendable () -> TimeInterval
    private var given: [String: (file: URL, at: TimeInterval)] = [:]
    private var rests: [String: TimeInterval] = [:]
    /// The hub lets a device have four asks open, and downloads need two.
    private var turns = 2
    private var waiting: [CheckedContinuation<Void, Never>] = []
    private var emptied = false
    private var number = 0

    /// - Parameters:
    ///   - folder: for packs on their way; emptied at the start.
    ///   - givers: the devices that announce `gives` now, computers first; none while nothing may come (switched off, not at
    ///     home, a Private Session).
    ///   - ask: one `song.ask` (`HubClient.askSong`).
    ///   - find: what this device has under a key; nil also while nothing may go.
    public init(folder: URL, givers: @escaping @Sendable (_ gives: String) async -> [Giver], ask: @escaping @Sendable (SongAsk) async throws -> SongPart,
                find: @escaping @Sendable (String) async -> SongPack?, log: @escaping @Sendable (String) -> Void = { _ in },
                now: @escaping @Sendable () -> TimeInterval = { ProcessInfo.processInfo.systemUptime }) {
        self.folder = folder
        self.givers = givers
        askOne = ask
        self.find = find
        self.log = log
        self.now = now
    }

    public static func isPack(_ song: String) -> Bool { song.hasPrefix(SongPack.askPrefix) }

    // MARK: Giving

    /// The file of the pack another device asks for (`SongFileGiver`).
    public func give(_ song: String) async -> GivenSong? {
        let key = String(song.dropFirst(SongPack.askPrefix.count))
        if let kept = given[key], now() - kept.at < Self.keeps, FileManager.default.fileExists(atPath: kept.file.path) { return Self.given(kept.file) }
        guard let bytes = try? await find(key)?.data(), bytes.count <= SongPack.maxBytes else { return nil }
        for (old, gone) in given where now() - gone.at >= Self.keeps {
            given[old] = nil
            try? FileManager.default.removeItem(at: gone.file)
        }
        var hash = FileHash()
        hash.add(bytes)
        // The same content is the same file, also for parts asked for later.
        let file = desk().appendingPathComponent("give-\(hash.text().prefix(24)).\(SongPack.format)")
        if !FileManager.default.fileExists(atPath: file.path), (try? bytes.write(to: file, options: .atomic)) == nil { return nil }
        given[key] = (file, now())
        return Self.given(file)
    }

    private static func given(_ file: URL) -> GivenSong { GivenSong(file: file, format: SongPack.format) }

    // MARK: Taking

    public func hasGivers(_ gives: String) async -> Bool { await !awake(gives).isEmpty }

    private func awake(_ gives: String) async -> [Giver] {
        let all = await givers(gives)
        let time = now()
        return all.filter { rests[$0.id].map { time >= $0 } ?? true }
    }

    /// What `read` makes of the pack under `key` from another device, or nil; the next device is asked while it is nil.
    /// - Parameters:
    ///   - first: how long a device may take to begin.
    ///   - whole: and how long after that until all of it is here.
    public func ask<T: Sendable>(_ key: String, first: TimeInterval, whole: TimeInterval, read: @escaping @Sendable (SongPack) -> T?) async -> T? {
        await fetch(SongPack.gives, SongPack.askPrefix + key, [SongPack.format], first, whole) { _, file in
            guard let data = try? Data(contentsOf: file), let pack = SongPack(data), pack.key == key else { return nil }
            return read(pack)
        }
    }

    /// The audio of a song from another device, downloaded or played there. `take` moves the file where it belongs; nil: it
    /// isn't of use.
    public func askSong<T: Sendable>(_ song: String, formats: [String], take: @escaping @Sendable (FetchedSong, URL) -> T?) async -> T? {
        await fetch(SongFiles.gives, song, formats, 1.5, 12, take)
    }

    /// Whether a device has answered yet.
    private final class Answer: @unchecked Sendable {
        private let lock = NSLock()
        private var came = false
        var isHere: Bool { lock.withLock { came } }
        func arrive() { lock.withLock { came = true } }
    }

    private func fetch<T: Sendable>(_ gives: String, _ song: String, _ formats: [String], _ first: TimeInterval, _ whole: TimeInterval,
                                    _ take: @escaping @Sendable (FetchedSong, URL) -> T?) async -> T? {
        guard song.utf16.count <= 256, await hasGivers(gives) else { return nil }
        await begin()
        defer { end() }
        let what = Self.kind(song)
        for device in await awake(gives) {
            guard !Task.isCancelled else { return nil }
            number += 1
            let file = desk().appendingPathComponent("take-\(number).\(SongPack.format)")
            defer { try? FileManager.default.removeItem(at: file) }
            let answer = Answer(), askOne = askOne
            let work = Task {
                try await SongFileFetcher.fetch(from: device.id, song: song, formats: formats, to: file) { ask in
                    do {
                        let part = try await askOne(ask)
                        answer.arrive()
                        return part
                    } catch {
                        // Also a no is an answer.
                        if !Task.isCancelled { answer.arrive() }
                        throw error
                    }
                }
            }
            let clock = Task {
                try await Task.sleep(nanoseconds: UInt64(first * 1_000_000_000))
                if answer.isHere { try await Task.sleep(nanoseconds: UInt64(whole * 1_000_000_000)) }
                work.cancel()
            }
            defer { clock.cancel() }
            do {
                let got = try await withTaskCancellationHandler { try await work.value } onCancel: { work.cancel() }
                guard let taken = take(got, file) else { continue }
                log("\(what) came from another device (\(device.kind), \(got.bytes / 1000) kB)")
                return taken
            } catch let error as SongFileError {
                // The next device, and in the end the service.
                if error.reason != SongFileReason.notThere { log("\(what) didn't come from another device (\(error.reason))") }
            } catch is CancellationError {
                guard !Task.isCancelled else { return nil }
                if !answer.isHere { rests[device.id] = now() + Self.rest }
                log("\(what) took too long on another device (\(device.kind))")
            } catch {
                log("\(what) didn't come from another device (\(error.localizedDescription))")
            }
        }
        return nil
    }

    private func begin() async {
        if turns > 0 {
            turns -= 1
        } else {
            await withCheckedContinuation { waiting.append($0) }
        }
    }

    private func end() {
        if waiting.isEmpty { turns += 1 } else { waiting.removeFirst().resume() }
    }

    /// For the log: what it is, not which.
    private static func kind(_ song: String) -> String {
        isPack(song) ? "a pack (\(song.dropFirst(SongPack.askPrefix.count).prefix { $0 != ":" }))" : "a song"
    }

    private func desk() -> URL {
        if !emptied {
            emptied = true
            try? FileManager.default.removeItem(at: folder)
            try? FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        }
        return folder
    }

    /// A file name for a key.
    static func name(of key: String) -> String {
        var hash = FileHash()
        hash.add(Data(key.utf8))
        return String(hash.text().prefix(32))
    }
}
