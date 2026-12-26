import Foundation
import SonglessLogic

/// Everything small that is the same on every device and has no store of its own: one collection of records each (a song,
/// a playlist or a folder by its id, with a little data), kept in `<directory>/<collection>.json`, shared through the
/// Songless Hub (hub/PROTOCOL.md 7a, "Further collections") and in the backup file (`shared`, docs/backup.md).
///
/// A feature declares its collection (`SharedSpec`, in `declared`) and reads and writes `store[.itsSpec]`; everything else
/// happens here: the time of each change, removals, "the newest wins", the caps, saving (a moment later, off the main
/// thread, never half a file), catching up with a hub, and Private Session. The app's `HubLibrarySync` carries the
/// records: it needs `adopt`, `catchUp`, `hubStartedOver`, `apply`, `send` and `whenSaved`.
///
/// Port: `SharedRecordStore` in windows/src/OpenMusic.Core/Library/SharedRecordStore.cs.
@MainActor
public final class SharedRecordStore {
    /// Every collection this version knows. A name never gets another meaning.
    public nonisolated static let declared: [any AnySharedSpec] = [
        // shared-collections:begin
        SharedSpec<FolderRecord>.folder,
        SharedSpec<PlaceRecord>.place,
        SharedSpec<BlockRecord>.block,
        SharedSpec<FindRecord>.find,
        SharedSpec<DailyMixRecord>.daily,
        SharedSpec<SmartRules>.rule,
        SharedSpec<PlaylistLink>.link,
        SharedSpec<LyricsRecord>.lyrics, SharedSpec<TranslationRecord>.translation,
        SharedSpec<TrimRecord>.trim,
        SharedSpec<SpeedRecord>.speed,
        SharedSpec<HubJSON>.canvas,
        SharedSpec<EqualizerRecord>.setting,
        SharedSpec<BeatsRecord>.beats,
        SharedSpec<SilenceRecord>.silence,
        SharedSpec<OwnLink>.own,
        // shared-collections:end
    ]

    /// Records in one message to the hub, fewer when they are big (`bytesPerPut`).
    public static let recordsPerPut = 400
    /// The hub closes the connection over a message of more than 1 MiB.
    public static let bytesPerPut = LinePace.fullPut

    private(set) var collections: [AnySharedCollection] = []
    private var byName: [String: AnySharedCollection] = [:]
    let now: @MainActor () -> Int64
    /// A Private Session is on (`SharedSpec.isAutomatic`).
    public var isPrivate: @MainActor () -> Bool = { false }
    /// Something changed here that the hub should get.
    public var onLocalChange: (@MainActor () -> Void)?
    /// For the log.
    public var onDiagnostic: (@MainActor (String) -> Void)?

    private let files: any SharedRecordFiles
    private let saveDelay: (_ records: Int) -> TimeInterval
    private let retryDelay: TimeInterval
    private let writer = DispatchQueue(label: "songless.shared-records", qos: .utility)
    private var unsaved: Set<String> = []
    private var saveTask: Task<Void, Never>?
    /// Wait for the next write.
    private var waiting: [@MainActor () -> Void] = []
    /// The writes on their way, in their order, and what waits for each.
    private var writing: [(write: Write, done: [@MainActor () -> Void])] = []

    /// - Parameters:
    ///   - directory: nil keeps everything in memory (sample-data runs).
    ///   - now: this device's clock, unix ms.
    ///   - saveDelay: how long after a change its file is written, by the number of records in it. Changes meanwhile go
    ///     into the same write.
    ///   - retryDelay: how long until a file that couldn't be written is tried again.
    public init(directory: URL?, files: any SharedRecordFiles = PlainRecordFiles(), specs: [any AnySharedSpec] = SharedRecordStore.declared,
                now: @escaping @MainActor () -> Int64 = { Int64((Date().timeIntervalSince1970 * 1000).rounded()) },
                saveDelay: @escaping (Int) -> TimeInterval = { $0 > 1000 ? 5 : 1 }, retryDelay: TimeInterval = 30) {
        self.files = files
        self.now = now
        self.saveDelay = saveDelay
        self.retryDelay = retryDelay
        for spec in specs {
            let collection = spec.makeCollection(in: self, url: directory?.appendingPathComponent(spec.name + ".json"), files: files)
            collections.append(collection)
            byName[spec.name] = collection
        }
    }

    /// The collection a spec declares.
    public subscript<Value>(_ spec: SharedSpec<Value>) -> SharedCollection<Value> {
        guard let collection = byName[spec.name] as? SharedCollection<Value> else {
            preconditionFailure("\(spec.name) isn't in SharedRecordStore.declared")
        }
        return collection
    }

    /// Files that couldn't be read in full at launch.
    public var problems: [SharedFileProblem] { collections.compactMap(\.problem) }

    // MARK: Backup

    /// The collections that go into a backup and have records: data by id, by collection.
    public func backup() -> HubJSON? {
        var all: [String: HubJSON] = [:]
        for collection in collections where collection.isInBackup {
            let records = collection.backup()
            if !records.isEmpty { all[collection.name] = .object(records) }
        }
        return all.isEmpty ? nil : .object(all)
    }

    /// A backup's records join the ones here, the backup's wins for the same id. Returns how many changed.
    @discardableResult
    public func restore(_ backup: HubJSON?) -> Int {
        guard case .object(let all)? = backup else { return 0 }
        var count = 0
        for (name, records) in all {
            guard let collection = byName[name], collection.isInBackup, case .object(let records) = records else { continue }
            count += collection.restore(records)
        }
        return count
    }

    // MARK: The hub

    /// Whether records of this collection belong here.
    public func takes(_ collection: String) -> Bool { byName[collection] != nil }

    /// On every connection, before records go to or come from this hub.
    /// - Parameter revision: the hub's revision this device has seen, where the usual catch-up starts.
    /// - Returns: true when the hub may have records from before that revision in collections this device didn't take part
    ///   in then: `catchUp` gets them, after the usual catch-up.
    @discardableResult
    public func adopt(hub id: String, seen revision: Int64) -> Bool {
        var isBehind = false
        for collection in collections {
            collection.load()
            if collection.ledger.hub != id || collection.ledger.missing != nil { _ = collection.syncState { $0.adopt(hub: id, seen: revision) } }
            if collection.ledger.missing != nil { isBehind = true }
        }
        return isBehind
    }

    /// Reads what `adopt` found missing. The records may be spread over the whole library, so it is fetched once from the
    /// start, and only these collections are applied. That can take a while, so it comes after the usual catch-up and
    /// nothing else waits for it; broken off, the next call goes on from the last page that came.
    /// - Parameter fetch: `library.sync` from a revision. It throws when this hub isn't the one to sync with any more.
    public func catchUp(hub id: String, fetch: @MainActor (Int64) async throws -> HubLibraryPage) async throws {
        func behind() -> [AnySharedCollection] { collections.filter { $0.ledger.hub == id && $0.ledger.missing != nil } }
        while let from = behind().compactMap(\.ledger.missing?.from).min() {
            let page = try await fetch(from)
            apply(page.records)
            let read = page.more == true && page.revision > from ? page.revision : .max
            for collection in behind() { collection.syncState { $0.read(to: read) } }
        }
    }

    /// Sends what the hub doesn't have. Returns how many records it took.
    /// - Parameters:
    ///   - hubNow: the hub's clock, unix ms.
    ///   - put: `library.put`; returns the records the hub took. The rest is left for the next time.
    ///   - putBytes: what the line carries in one put (`HubClient.putBytes`).
    public func send(hubNow: @MainActor () -> Int64, putBytes: @MainActor () -> Int = { SharedRecordStore.bytesPerPut },
                     put: @MainActor ([HubLibraryRecord]) async throws -> [HubLibraryRecord]) async throws -> Int {
        var refused: Set<String> = []
        var count = 0
        while true {
            let records = pending(hubNow: hubNow(), except: refused, maxBytes: putBytes())
            guard !records.isEmpty else { return count }
            let taken = try await put(records)
            sent(taken)
            count += taken.count
            refused.formUnion(Set(records.map(Self.key)).subtracting(taken.map(Self.key)))
        }
    }

    /// So many measurements go at once, with a pause in between (`bulkPause`): a hub on a small computer takes them beside
    /// everything else.
    public static let bulkPerPut = 100
    public static let bulkPause: Duration = .seconds(10)

    /// Whether measurements wait to be sent.
    public var hasBulk: Bool {
        collections.contains { collection in
            guard collection.isBulk else { return false }
            collection.load()
            return !collection.ledger.pending.isEmpty
        }
    }

    /// Whether anything else (not measurements) waits to be sent.
    public var hasUnsent: Bool {
        collections.contains { collection in
            guard !collection.isBulk else { return false }
            collection.load()
            return !collection.ledger.pending.isEmpty
        }
    }

    /// Sends the next few measurements the hub doesn't have. True when more wait: call it again after `bulkPause`. Ones the
    /// hub refuses wait for the next connection.
    public func sendBulk(hubNow: @MainActor () -> Int64, putBytes: @MainActor () -> Int = { SharedRecordStore.bytesPerPut },
                         put: @MainActor ([HubLibraryRecord]) async throws -> [HubLibraryRecord]) async throws -> Bool {
        let records = pending(hubNow: hubNow(), limit: Self.bulkPerPut, bulk: true, maxBytes: putBytes())
        guard !records.isEmpty else { return false }
        let taken = try await put(records)
        sent(taken)
        return !taken.isEmpty && hasBulk
    }

    /// The hub answered with a lower revision than the one asked for: its library was started again.
    public func hubStartedOver() {
        for collection in collections { collection.syncState { $0.hubStartedOver() } }
    }

    /// Records from the hub, the newer ones win. Collections this version doesn't know are skipped.
    public func apply(_ records: [HubLibraryRecord]) {
        for (name, some) in Dictionary(grouping: records, by: \.collection) { byName[name]?.receive(some) }
    }

    /// The next records the hub doesn't have, as many as fit into a message: collection by collection in the order of
    /// `declared`, the oldest change first. Call `sent` with what it took.
    /// - Parameters:
    ///   - hubNow: the hub's clock, unix ms.
    ///   - except: what it refused (`key(_:)`).
    ///   - bulk: the collections that wait for the local network (`SharedSpec.isBulk`) instead of the others.
    ///   - maxBytes: less than usual on a slow line.
    func pending(hubNow: Int64, except refused: Set<String> = [], limit: Int = SharedRecordStore.recordsPerPut, bulk: Bool = false,
                 maxBytes: Int = SharedRecordStore.bytesPerPut) -> [HubLibraryRecord] {
        var records: [HubLibraryRecord] = []
        var bytes = 0
        // As `HubEnvelope` writes them.
        let encoder = JSONEncoder()
        encoder.outputFormatting = [.withoutEscapingSlashes]
        for collection in collections {
            guard collection.isBulk == bulk else { continue }
            collection.load()
            guard !collection.ledger.pending.isEmpty else { continue }
            collection.syncState { $0.correctDates(hubNow: hubNow) }
            for record in collection.ledger.toSend(collection.name) where !refused.contains(Self.key(record)) {
                // One that fills a message by itself (another app's, written differently here) would only cut the connection.
                guard let size = try? encoder.encode(record).count + 1, size < HubProtocol.maxMessageBytes - 1024 else { continue }
                if records.count >= limit || (!records.isEmpty && bytes + size > maxBytes) { return records }
                records.append(record)
                bytes += size
            }
        }
        return records
    }

    /// The hub took these (or has them already, or newer ones).
    func sent(_ records: [HubLibraryRecord]) {
        for (name, some) in Dictionary(grouping: records, by: \.collection) {
            byName[name]?.syncState { ledger in
                for record in some { ledger.sent(record.id, at: record.updatedAt) }
            }
        }
    }

    static func key(_ record: HubLibraryRecord) -> String { record.collection + "/" + record.id }

    // MARK: Saving

    /// Runs `body` once everything applied so far is on disk: the hub's revision is only kept then, so closing Songless in
    /// between loses nothing. While a file is left alone because it couldn't be opened, it doesn't run in this launch.
    public func whenSaved(_ body: @escaping @MainActor () -> Void) {
        if unsaved.isEmpty, writing.isEmpty { body() } else { waiting.append(body) }
    }

    func changed(_ collection: AnySharedCollection) {
        guard collection.url != nil else { return }
        unsaved.insert(collection.name)
        guard saveTask == nil else { return }
        let delay = saveDelay(collection.ledger.records.count)
        saveTask = Task { [weak self] in
            try? await Task.sleep(for: .seconds(delay))
            guard !Task.isCancelled else { return }
            self?.save()
        }
    }

    private struct Job: Sendable {
        var name: String
        var url: URL
        var ledger: SharedLedger
    }

    /// What is to be written now. A file that couldn't be opened at launch stays as it is (and unsaved).
    private func jobs() -> [Job] {
        collections.compactMap { collection in
            guard unsaved.contains(collection.name), let url = collection.url, collection.problem?.savesBlocked != true else { return nil }
            return Job(name: collection.name, url: url, ledger: collection.ledger)
        }
    }

    /// One write of some collections. `run` on the writer's queue; `failed` (the errors, by collection) once that is over.
    private final class Write: @unchecked Sendable {
        let jobs: [Job]
        private(set) var failed: [String: String] = [:]

        init(_ jobs: [Job]) { self.jobs = jobs }

        func run(_ files: any SharedRecordFiles) {
            for job in jobs {
                do { try files.write(job.ledger.encoded(), to: job.url) } catch { failed[job.name] = error.localizedDescription }
            }
        }
    }

    func save() {
        saveTask = nil
        let write = Write(jobs())
        guard !write.jobs.isEmpty else { return }
        unsaved.subtract(write.jobs.map(\.name))
        writing.append((write, unsaved.isEmpty ? waiting : []))
        if unsaved.isEmpty { waiting = [] }
        writer.async { [files] in
            write.run(files)
            Task { @MainActor [weak self] in self?.wrote(write) }
        }
    }

    private func wrote(_ write: Write) {
        guard let i = writing.firstIndex(where: { $0.write === write }) else { return }  // `flush` was faster
        if write.failed.isEmpty {
            let done = writing.remove(at: i).done
            // What waits for this one waits for the ones before it too.
            if i > 0 { writing[i - 1].done += done } else { for body in done { body() } }
        } else {
            // What waits for a later one needs this one's records as well.
            waiting = writing[i...].flatMap(\.done) + waiting
            for later in i..<writing.count { writing[later].done = [] }
            writing.remove(at: i)
            retry(write.failed)
        }
    }

    /// These couldn't be written: once more in a while.
    private func retry(_ failed: [String: String]) {
        for (name, error) in failed { onDiagnostic?("couldn't save \(name).json: \(error)") }
        unsaved.formUnion(failed.keys)
        guard saveTask == nil else { return }
        saveTask = Task { [weak self, retryDelay] in
            try? await Task.sleep(for: .seconds(retryDelay))
            guard !Task.isCancelled else { return }
            self?.save()
        }
    }

    /// Writes what is waiting at once: the app goes to the background.
    public func flush() {
        guard !unsaved.isEmpty || !writing.isEmpty else { return }
        saveTask?.cancel()
        saveTask = nil
        // The ones on their way first: what they couldn't write is written again here.
        writer.sync {}
        for one in writing { unsaved.formUnion(one.write.failed.keys) }
        waiting = writing.flatMap(\.done) + waiting
        writing = []
        let write = Write(jobs())
        writer.sync { [files] in write.run(files) }
        unsaved.subtract(write.jobs.map(\.name))
        if !write.failed.isEmpty { retry(write.failed) }
        guard unsaved.isEmpty else { return }
        let done = waiting
        waiting = []
        for body in done { body() }
    }
}

// MARK: - Files

/// A collection's file that couldn't be read in full.
public struct SharedFileProblem: Sendable {
    /// The file is left alone until the next launch.
    public var savesBlocked: Bool
    /// What the file rules say about it (the app's `SafeJSONFile.Problem`).
    public var details: (any Sendable)?

    public init(savesBlocked: Bool, details: (any Sendable)? = nil) {
        self.savesBlocked = savesBlocked
        self.details = details
    }
}

/// Reads and writes the collections' files. The app brings its rules for damaged files (`SafeJSONFile`). Called off the
/// main thread.
public protocol SharedRecordFiles: Sendable {
    /// `decode` returns the value and how many entries it left out, and throws when the data isn't a valid file.
    func read<Value>(_ url: URL, decode: (Data) throws -> (value: Value, skipped: Int)) -> (value: Value?, problem: SharedFileProblem?)
    func write(_ data: Data, to url: URL) throws
}

/// Plain files, for tests.
public struct PlainRecordFiles: SharedRecordFiles {
    public init() {}

    public func read<Value>(_ url: URL, decode: (Data) throws -> (value: Value, skipped: Int)) -> (value: Value?, problem: SharedFileProblem?) {
        guard FileManager.default.fileExists(atPath: url.path) else { return (nil, nil) }
        guard let data = try? Data(contentsOf: url) else { return (nil, SharedFileProblem(savesBlocked: true)) }
        guard let read = try? decode(data) else { return (nil, SharedFileProblem(savesBlocked: false)) }
        return (read.value, read.skipped > 0 ? SharedFileProblem(savesBlocked: false) : nil)
    }

    public func write(_ data: Data, to url: URL) throws {
        try FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
        try data.write(to: url, options: .atomic)
    }
}
