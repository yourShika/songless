import Compression
import Foundation
import Observation
import OpenMusicCore

/// The listening histories imported from other services (`play-imports.json`), beside the play log: Stats and Recap count
/// both (`counted`), each import can be taken out again, and nothing of them goes to the hub. Read from disk only when
/// something asks for them. Windows: PlayImports.cs.
@Observable final class PlayImports {
    /// Nothing was imported: Stats shows the play log as it is.
    private(set) var isEmpty: Bool
    /// The imports, oldest first, once they were loaded.
    private(set) var all: [ImportedHistory] = []
    /// Counts every change, so what was worked out from the imports is worked out again.
    private(set) var version = 0
    @ObservationIgnored private let file: URL?
    @ObservationIgnored private var loading: Task<(list: [ImportedHistory], problem: SafeJSONFile.Problem?), Never>?
    /// The file couldn't be read nor put aside: it isn't written over until the next launch.
    @ObservationIgnored private var isBlocked = false
    @ObservationIgnored private var isLoaded = false
    @ObservationIgnored private var writing: Task<Void, Never>?
    /// Told when the file couldn't be read in full: it is only read when something asks for it, so after the launch's own
    /// check of the other files.
    @ObservationIgnored var onProblem: ((SafeJSONFile.Problem) -> Void)?

    init(file: URL?) {
        self.file = file
        isEmpty = file.map { !FileManager.default.fileExists(atPath: $0.path) && !FileManager.default.fileExists(atPath: SafeJSONFile.backupURL(for: $0).path) } ?? true
    }

    static var defaultURL: URL? { PlayLog.defaultURL?.deletingLastPathComponent().appendingPathComponent("play-imports.json") }

    func load() async {
        guard !isLoaded else { return }
        guard let file, !isEmpty else {
            isLoaded = true
            return
        }
        let task = loading ?? Task.detached(priority: .userInitiated) {
            let read = SafeJSONFile.read(file) { data in
                let list = try ImportedHistories.decode(data)
                return (list.imports, list.skipped)
            }
            return (read.value ?? [], read.problem)
        }
        loading = task
        let (list, problem) = await task.value
        guard !isLoaded else { return }
        isLoaded = true
        loading = nil
        isBlocked = problem?.savesBlocked == true
        all = list.sorted { $0.added < $1.added }
        isEmpty = all.isEmpty
        guard let problem else { return }
        // What was read is written back, so the next launch doesn't tell again.
        if problem.partlyRead { save(isRepair: true) }
        onProblem?(problem)
    }

    /// The play log and every import as one log, with what each import adds; worked out off the main thread.
    func counted(with log: PlayLog) async -> ImportedHistory.Joined {
        await load()
        return await Self.join(log.plays, all, log.removals)
    }

    /// How many plays `history` would add to what is here.
    func newPlays(_ history: ImportedHistory, with log: PlayLog) async -> Int {
        await load()
        var last = history
        // Behind the others, so what is here counts first.
        last.added = max(history.added, (all.map(\.added).max() ?? 0) + 1)
        return await Self.join(log.plays, all + [last], log.removals).added[history.id] ?? 0
    }

    @concurrent private nonisolated static func join(_ log: [PlayRecord], _ imports: [ImportedHistory], _ removals: PlayRemovals) async -> ImportedHistory.Joined {
        ImportedHistory.joined(log, imports, removals: removals)
    }

    // MARK: Changes

    func add(_ history: ImportedHistory) async {
        await load()
        var list = ImportedHistories(all)
        guard list.join([history]) > 0 else { return }
        take(list.imports)
    }

    func remove(_ id: UUID) {
        guard all.contains(where: { $0.id == id }) else { return }
        take(all.filter { $0.id != id })
    }

    /// Clear › History and Statistics: the imports go too.
    func clear() {
        guard !isEmpty else { return }
        isLoaded = true
        take([])
    }

    private func take(_ list: [ImportedHistory]) {
        all = list.sorted { $0.added < $1.added }
        isEmpty = all.isEmpty
        version += 1
        save()
    }

    /// - Parameter isRepair: the file could be read only in part; as it was it stays as the .bak.
    private func save(isRepair: Bool = false) {
        guard let file, !isBlocked else { return }
        let before = writing, snapshot = all
        writing = Task.detached(priority: .utility) {
            await before?.value
            if snapshot.isEmpty, !isRepair {
                try? FileManager.default.removeItem(at: file)
                try? FileManager.default.removeItem(at: SafeJSONFile.backupURL(for: file))
            } else if let data = try? ImportedHistories(snapshot).encoded() {
                // Also as the .bak: what was taken out doesn't come back from there.
                do { try SafeJSONFile.write(data, to: file, alsoAsBackup: !isRepair) } catch { diag("files", "couldn't save the imported plays: \(error.localizedDescription)") }
            }
        }
    }

    // MARK: Backup

    /// The imports as a backup carries them: the file's JSON as a text, nil when there are none. Always from what could be
    /// read: a damaged file's text would lose them in the backup too.
    func backupText() async -> String? {
        await load()
        return all.isEmpty ? nil : await Self.encode(all)
    }

    @concurrent private nonisolated static func encode(_ list: [ImportedHistory]) async -> String? {
        (try? ImportedHistories(list).encoded()).map { String(decoding: $0, as: UTF8.self) }
    }

    /// Joins a backup's imports; the ones that are here stay. `cleared`: when the statistics were cleared last.
    func restore(_ text: String?, cleared: Int64?) async {
        guard let text else { return }
        guard let list = await Self.decode(text) else { return diag("backup", "the backup's imported listening histories can't be read") }
        guard !list.isEmpty else { return }
        await load()
        var here = ImportedHistories(all)
        let joined = here.join(list.map { history in
            var history = history
            if let cleared, history.added <= cleared { history.added = cleared + 1 }
            return history
        })
        guard joined > 0 else { return }
        take(here.imports)
        diag("backup", "\(joined) imported listening histories restored")
    }

    @concurrent private nonisolated static func decode(_ text: String) async -> [ImportedHistory]? {
        (try? ImportedHistories.decode(Data(text.utf8)))?.imports
    }
}

/// Reads the files somebody picked for `ListeningImport`: .json and .html as they are, the listening histories in a .zip,
/// and everything of that in a folder (Files unpacks a .zip into one). A file is somebody's download: sizes are limited,
/// and one that can't be read is named instead of stopping the rest. Windows: ListeningFiles.cs.
nonisolated enum HistoryFiles {
    struct Reading: Sendable {
        var counts: ListeningImport
        var history: ImportedHistory?
        /// Names of files that couldn't be read or aren't a listening history.
        var failed: [String]
        /// Names of histories in a .zip that are damaged or too large.
        var unread: [String]
        /// Plays under 30 seconds, YouTube's skipped ones with them.
        var short = 0
    }

    /// One file unpacked. A file that isn't packed is read from the disk as it goes, so that one may be larger.
    static let maxUnpacked = 400 * 1024 * 1024
    static let maxBytes = 2 * 1024 * 1024 * 1024

    /// - Parameter privateTimes: Songless' own private sessions (`PrivateSession.times`).
    /// - Parameter progress: 0…1, on any thread.
    @concurrent static func read(_ urls: [URL], privateTimes: [(start: Double, end: Double)], progress: @Sendable (Double) -> Void) async -> Reading {
        var reading = ListeningImport(privateTimes: privateTimes)
        var names: [String] = [], failed: [String] = [], unread: [String] = []
        for (i, url) in urls.enumerated() where !reading.isFull && !Task.isCancelled {
            let scoped = url.startAccessingSecurityScopedResource()
            defer { if scoped { url.stopAccessingSecurityScopedResource() } }
            let before = reading.files
            var coordination: NSError?
            NSFileCoordinator().coordinate(readingItemAt: url, options: .withoutChanges, error: &coordination) { url in
                let files = contents(url)
                for (j, file) in files.enumerated() where !reading.isFull && !Task.isCancelled {
                    add(file, to: &reading, unread: &unread) { progress((Double(i) + (Double(j) + $0) / Double(files.count)) / Double(urls.count)) }
                }
            }
            if reading.files > before { names.append(url.lastPathComponent) } else { failed.append(url.lastPathComponent) }
            progress(Double(i + 1) / Double(urls.count))
        }
        // Spotify hands out a dozen files for a dozen years.
        let name = names.count <= 2 ? names.joined(separator: ", ") : "\(names[0]) (+\(names.count - 1))"
        guard !Task.isCancelled else { return Reading(counts: reading, history: nil, failed: failed, unread: unread) }
        return Reading(counts: reading, history: reading.history(name: name), failed: failed, unread: unread, short: reading.short + reading.skippedSoon)
    }

    /// The file itself, or what a folder holds.
    private static func contents(_ url: URL) -> [URL] {
        guard (try? url.resourceValues(forKeys: [.isDirectoryKey]))?.isDirectory == true else { return [url] }
        let all = FileManager.default.enumerator(at: url, includingPropertiesForKeys: [.fileSizeKey], options: [.skipsHiddenFiles])?.compactMap { $0 as? URL } ?? []
        return ZipFiles.histories(all, name: \.path) { (try? $0.resourceValues(forKeys: [.fileSizeKey]))?.fileSize ?? 0 }
    }

    private static func add(_ url: URL, to reading: inout ListeningImport, unread: inout [String], progress: (Double) -> Void) {
        do {
            let size = try url.resourceValues(forKeys: [.fileSizeKey]).fileSize ?? 0
            guard url.pathExtension.lowercased() == "zip" else {
                if size <= maxBytes { _ = reading.add(try Data(contentsOf: url, options: .mappedIfSafe)) }
                return
            }
            let zip = try ZipFiles(size: size, bytes: { offset, count in
                guard offset >= 0, count >= 0 else { throw ZipFiles.ReadError.damaged }
                let handle = try FileHandle(forReadingFrom: url)
                defer { try? handle.close() }
                try handle.seek(toOffset: UInt64(offset))
                return try handle.read(upToCount: count) ?? Data()
            }, inflate: inflate)
            let entries = zip.histories
            for (i, entry) in entries.enumerated() where !reading.isFull && !Task.isCancelled {
                // One that is damaged or too large doesn't cost the others.
                if let data = try? zip.data(entry, limit: maxUnpacked) {
                    _ = reading.add(data)
                } else {
                    unread.append(entry.name.split(separator: "/").last.map(String.init) ?? entry.name)
                }
                progress(Double(i + 1) / Double(entries.count))
            }
        } catch {
            diag("import", "a file couldn't be read: \(error.localizedDescription)")
        }
    }

    /// Raw deflate into exactly `size` bytes: a zip that unpacks to more than it says is cut off there.
    private static let inflate: @Sendable (Data, Int) -> Data? = { packed, size in
        guard size > 0 else { return Data() }
        guard !packed.isEmpty else { return nil }
        var data = Data(count: size)
        let count = data.withUnsafeMutableBytes { out in
            packed.withUnsafeBytes { raw in
                compression_decode_buffer(out.bindMemory(to: UInt8.self).baseAddress!, size, raw.bindMemory(to: UInt8.self).baseAddress!, packed.count, nil, COMPRESSION_ZLIB)
            }
        }
        return count == size ? data : nil
    }
}
