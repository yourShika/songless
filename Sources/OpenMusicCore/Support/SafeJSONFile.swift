import Foundation

/// One of the app's own JSON files (the playlists, the play log, the downloads index, the queue), read and written so
/// that a damaged file is never silently replaced by an empty one:
/// - Saves first copy the file as it is to `<name>.bak` (through a temporary copy, so the last `.bak` stays until the new
///   one is complete), then write the new data atomically. The file itself is never missing in between.
/// - A file that can't be decoded is renamed to `<name>.broken-<yyyyMMdd-HHmmss>.json` and kept; the store then starts
///   from the `.bak` if that reads (and puts it back as the file), else from nothing.
/// - A decoder that leaves out entries it can't read keeps the rest; the file as it was is copied aside.
/// - A file that can't be opened at all (the iPhone still locked after a restart) may be fine: it is left where it is
///   and not written over until the next launch.
///
/// - A missing file with a good `.bak` beside it (a save stopped between its steps) is put back from the `.bak`.
///
/// A missing file without a `.bak` is no problem (nothing saved yet). A store that reports a partly read file writes what
/// it read back at once, so the next launch reads a clean file and doesn't tell again.
/// `Problem` says what happened, for the notice. Port: windows/src/OpenMusic.Core/Support/JsonFileStore.cs, the same
/// rules on both apps.
public enum SafeJSONFile {
    /// What went wrong reading a file at launch.
    public struct Problem: Sendable, Hashable {
        /// The file's name ("mixes.json").
        public let file: String
        /// The name the damaged file was put aside under, in the same folder. Nil: it couldn't be moved or copied, or
        /// couldn't be opened at all; it is left as it is then, and not written over until the next launch.
        public let brokenCopy: String?
        /// The data came from the last good version (`<name>.bak`) instead.
        public let fromBackup: Bool
        /// The file was read, but some entries in it couldn't be and were left out (the rest are there).
        public let partlyRead: Bool
        /// The file was gone but its `.bak` was there (a save stopped between its steps): the `.bak` was read and put
        /// back as the file.
        public let wasMissing: Bool
        /// Why, for the log.
        public let error: String

        /// The file is left alone until the next launch: saves to it are skipped.
        public var savesBlocked: Bool { brokenCopy == nil && !wasMissing }

        public init(file: String, brokenCopy: String?, fromBackup: Bool, partlyRead: Bool, wasMissing: Bool = false, error: String) {
            self.file = file
            self.brokenCopy = brokenCopy
            self.fromBackup = fromBackup
            self.partlyRead = partlyRead
            self.wasMissing = wasMissing
            self.error = error
        }
    }

    /// `<name>.bak` beside the file: what it held before the last save.
    public static func backupURL(for url: URL) -> URL {
        url.deletingLastPathComponent().appendingPathComponent(url.lastPathComponent + ".bak")
    }

    /// Reads `url`. `decode` returns the value and how many entries it left out, and throws when the data isn't a valid
    /// file. The value is nil when nothing is saved, or when the file is damaged and no good `.bak` exists (the problem
    /// says so).
    public static func read<Value>(_ url: URL, now: Date = Date(),
                                   decode: (Data) throws -> (value: Value, skipped: Int)) -> (value: Value?, problem: Problem?) {
        let manager = FileManager.default
        let name = url.lastPathComponent
        guard manager.fileExists(atPath: url.path) else {
            // Nothing saved yet, unless a .bak is there: then a save stopped between its steps and the last good version
            // is put back, so it isn't written over by the next save.
            guard manager.fileExists(atPath: backupURL(for: url).path), let kept = decodeBackup(of: url, decode) else { return (nil, nil) }
            try? manager.copyItem(at: backupURL(for: url), to: url)
            return (kept, Problem(file: name, brokenCopy: nil, fromBackup: true, partlyRead: false, wasMissing: true,
                                  error: "the file was missing; its .bak was read"))
        }
        let data: Data
        do {
            data = try Data(contentsOf: url)
        } catch {
            // Can't be opened: it may well be fine, so it stays as it is and isn't written over. The .bak, if it reads,
            // shows what was there meanwhile.
            let old = decodeBackup(of: url, decode)
            return (old, Problem(file: name, brokenCopy: nil, fromBackup: old != nil, partlyRead: false, error: error.localizedDescription))
        }
        let failure: String
        do {
            let decoded = try decode(data)
            guard decoded.skipped > 0 else { return (decoded.value, nil) }
            // The rest reads: keep it, and the file as it was beside it (the next save writes only what was read).
            let copy = setAside(url, keepOriginal: true, now: now)
            return (decoded.value, Problem(file: name, brokenCopy: copy?.lastPathComponent, fromBackup: false, partlyRead: true,
                                           error: "\(decoded.skipped) entries couldn't be read"))
        } catch {
            failure = String(describing: error)
        }
        let broken = setAside(url, keepOriginal: false, now: now)
        let restored = decodeBackup(of: url, decode)
        if restored != nil, broken != nil {
            // Back as the file, so the next launch finds it even if nothing is saved before then.
            try? manager.copyItem(at: backupURL(for: url), to: url)
        }
        return (restored, Problem(file: name, brokenCopy: broken?.lastPathComponent, fromBackup: restored != nil, partlyRead: false,
                                  error: failure))
    }

    private static func decodeBackup<Value>(of url: URL, _ decode: (Data) throws -> (value: Value, skipped: Int)) -> Value? {
        guard let data = try? Data(contentsOf: backupURL(for: url)), let decoded = try? decode(data) else { return nil }
        return decoded.value
    }

    /// Writes `data` to `url` atomically and keeps the version it replaces as `<name>.bak`. The file is never missing or
    /// half-written: the old one is copied to the `.bak` first (through a temporary copy, so the last `.bak` stays until
    /// the new one is complete), then the new data is written to a temporary file and renamed over it. Callers write one
    /// file from one place at a time (a lock or an actor).
    /// - Parameter alsoAsBackup: write the `.bak` with the same data: after something was removed on purpose (History
    ///   cleared), so the last version doesn't keep it and bring it back.
    public static func write(_ data: Data, to url: URL, options: Data.WritingOptions = [], alsoAsBackup: Bool = false) throws {
        let manager = FileManager.default
        try manager.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
        let backup = backupURL(for: url)
        if alsoAsBackup {
            try data.write(to: url, options: options.union(.atomic))
            try? data.write(to: backup, options: options.union(.atomic))
            return
        }
        if manager.fileExists(atPath: url.path) {
            let temp = url.deletingLastPathComponent().appendingPathComponent(".\(url.lastPathComponent).\(UUID().uuidString).bak")
            do {
                try manager.copyItem(at: url, to: temp)
                try? manager.removeItem(at: backup)
                try manager.moveItem(at: temp, to: backup)
            } catch {
                // No new .bak this time (the old one may still be there); the save itself goes on.
                try? manager.removeItem(at: temp)
            }
        }
        try data.write(to: url, options: options.union(.atomic))
    }

    // MARK: What an older version put aside

    /// The files `setAside` put beside `url` that weren't looked into yet, oldest first. An older version puts a file aside that
    /// has something it doesn't know, and a newer one can read it.
    public static func unreadCopies(of url: URL) -> [URL] {
        let folder = url.deletingLastPathComponent(), stem = url.deletingPathExtension().lastPathComponent
        let read = Set(readNames(url))
        return ((try? FileManager.default.contentsOfDirectory(atPath: folder.path)) ?? [])
            .filter { $0.hasPrefix("\(stem).broken-") && !read.contains($0) }.sorted().map { folder.appendingPathComponent($0) }
    }

    /// They needn't be looked into again (`<name>.copies-read.json` keeps their names). They stay where they are.
    public static func markRead(_ copies: [URL], of url: URL) {
        let names = Set(readNames(url)).union(copies.map(\.lastPathComponent)).sorted()
        guard !copies.isEmpty, let data = try? JSONEncoder().encode(names) else { return }
        try? data.write(to: readList(url), options: .atomic)
    }

    private static func readList(_ url: URL) -> URL {
        url.deletingLastPathComponent().appendingPathComponent(url.deletingPathExtension().lastPathComponent + ".copies-read.json")
    }

    private static func readNames(_ url: URL) -> [String] {
        (try? Data(contentsOf: readList(url))).flatMap { try? JSONDecoder().decode([String].self, from: $0) } ?? []
    }

    /// Moves (or copies) a damaged file to `<name>.broken-<yyyyMMdd-HHmmss>.json` beside it. Returns the new location,
    /// nil when that failed.
    @discardableResult
    public static func setAside(_ url: URL, keepOriginal: Bool, now: Date = Date()) -> URL? {
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: "en_US_POSIX")
        formatter.dateFormat = "yyyyMMdd-HHmmss"
        let stamp = formatter.string(from: now)
        let folder = url.deletingLastPathComponent()
        let stem = url.deletingPathExtension().lastPathComponent
        let ext = url.pathExtension.isEmpty ? "json" : url.pathExtension
        let manager = FileManager.default
        var target = folder.appendingPathComponent("\(stem).broken-\(stamp).\(ext)")
        var n = 2
        while manager.fileExists(atPath: target.path) {
            target = folder.appendingPathComponent("\(stem).broken-\(stamp)-\(n).\(ext)")
            n += 1
        }
        do {
            if keepOriginal {
                try manager.copyItem(at: url, to: target)
            } else {
                try manager.moveItem(at: url, to: target)
            }
            return target
        } catch {
            return nil
        }
    }
}
