import Foundation

/// One of the app's own JSON files (the playlists, the play log, the downloads index, the queue), read and written so
/// that a damaged file is never silently replaced by an empty one:
/// - Saves write a temporary file and swap it in (`FileManager.replaceItemAt`), keeping the version they replace as
///   `<name>.bak`.
/// - A file that can't be decoded is renamed to `<name>.broken-<yyyyMMdd-HHmmss>.json` and kept; the store then starts
///   from the `.bak` if that reads (and puts it back as the file), else from nothing.
/// - A decoder that leaves out entries it can't read keeps the rest; the file as it was is copied aside.
/// - A file that can't be opened at all (the iPhone still locked after a restart) may be fine: it is left where it is
///   and not written over until the next launch.
///
/// A missing file is no problem (nothing saved yet), and the `.bak` is only read when the file itself is damaged.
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
        /// Why, for the log.
        public let error: String

        /// The file is left alone until the next launch: saves to it are skipped.
        public var savesBlocked: Bool { brokenCopy == nil }

        public init(file: String, brokenCopy: String?, fromBackup: Bool, partlyRead: Bool, error: String) {
            self.file = file
            self.brokenCopy = brokenCopy
            self.fromBackup = fromBackup
            self.partlyRead = partlyRead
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
        guard manager.fileExists(atPath: url.path) else { return (nil, nil) }
        let name = url.lastPathComponent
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

    /// Writes `data` to `url` atomically (a temporary file beside it, swapped in) and keeps the version it replaces as
    /// `<name>.bak`. Never leaves a half-written file.
    public static func write(_ data: Data, to url: URL, options: Data.WritingOptions = []) throws {
        let manager = FileManager.default
        try manager.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
        guard manager.fileExists(atPath: url.path) else {
            try data.write(to: url, options: options.union(.atomic))
            return
        }
        let temp = url.deletingLastPathComponent().appendingPathComponent(".\(url.lastPathComponent).\(UUID().uuidString).tmp")
        try data.write(to: temp, options: options)
        let backup = backupURL(for: url)
        try? manager.removeItem(at: backup)
        do {
            _ = try manager.replaceItemAt(url, withItemAt: temp, backupItemName: backup.lastPathComponent,
                                          options: .withoutDeletingBackupItem)
        } catch {
            try? manager.removeItem(at: temp)
            throw error
        }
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
