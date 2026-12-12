import Foundation

/// Everything small that is the same on every device and has no store of its own: one collection of records each (a song,
/// a playlist or a folder by its id, with a little data), kept in `<directory>/<collection>.json`, shared through the
/// Songless Hub (hub/PROTOCOL.md 7a, "Further collections") and in the backup file (`shared`, docs/backup.md).
///
/// A feature declares its collection (`SharedSpec`, in `declared`) and reads and writes `store[.itsSpec]`; everything else
/// happens here: the time of each change, removals, "the newest wins", the caps, saving (a moment later, off the main
/// thread, never half a file), catching up with a hub, and Private Session. The app's `HubLibrarySync` carries the
/// records: it needs `catchUp`, `hubStartedOver`,
/// `apply`, `send` and `whenSaved`.
///
/// Port: `SharedRecordStore` in windows/src/OpenMusic.Core/Library/SharedRecordStore.cs.
@MainActor
public final class SharedRecordStore {
    /// Every collection this version knows. A name never gets another meaning.
    public nonisolated static let declared: [any AnySharedSpec] = [
        // shared-collections:begin
        SharedSpec<FolderRecord>.folder,
        SharedSpec<PlaceRecord>.place,
        // shared-collections:end
    ]

    /// Records in one message to the hub.
    public static let recordsPerPut = 400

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
    private let writer = DispatchQueue(label: "songless.shared-records", qos: .utility)
    private var unsaved: Set<String> = []
    private var saveTask: Task<Void, Never>?
    /// Wait for the next write; for the writes on their way, by their number.
    private var waiting: [@MainActor () -> Void] = []
    private var writing: [(number: Int, done: [@MainActor () -> Void])] = []
    private var writes = 0

    /// - Parameters:
    ///   - directory: nil keeps everything in memory (sample-data runs).
    ///   - now: this device's clock, unix ms.
    ///   - saveDelay: how long after a change its file is written, by the number of records in it. Changes meanwhile go
    ///     into the same write.
    public init(directory: URL?, files: any SharedRecordFiles = PlainRecordFiles(), specs: [any AnySharedSpec] = SharedRecordStore.declared,
                now: @escaping @MainActor () -> Int64 = { Int64((Date().timeIntervalSince1970 * 1000).rounded()) },
                saveDelay: @escaping (Int) -> TimeInterval = { $0 > 1000 ? 5 : 1 }) {
        self.files = files
        self.now = now
        self.saveDelay = saveDelay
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

    /// Before records go to or come from this hub. True: it may have records from before this device took part.
    func adopt(hub id: String) -> Bool {
        collections.reduce(false) { fetch, collection in
            collection.load()
            if collection.ledger.hub == id { return fetch || !collection.ledger.isCaughtUp }
            return collection.syncState { $0.adopt(hub: id) } || fetch
        }
    }

    /// After every connection, before the usual catch-up from `revision` (the hub's revision this device has seen): the
    /// collections' records from before that revision, if this device didn't take part in them then. They may be spread
    /// over the whole library, so it is fetched once from the start, and only these collections are applied.
    /// - Parameter fetch: `library.sync` from a revision. It throws when this hub isn't the one to sync with any more.
    public func catchUp(hub id: String, seen revision: Int64, fetch: @MainActor (Int64) async throws -> HubLibraryPage) async throws {
        if adopt(hub: id), revision > 0 {
            var from: Int64 = 0
            while true {
                let page = try await fetch(from)
                apply(page.records)
                guard page.more == true, page.revision > from, page.revision < revision else { break }
                from = page.revision
            }
        }
        for collection in collections where !collection.ledger.isCaughtUp { collection.syncState { $0.caughtUp() } }
    }

    /// Sends what the hub doesn't have. Returns how many records it took.
    /// - Parameters:
    ///   - hubNow: the hub's clock, unix ms.
    ///   - put: `library.put`; returns the records the hub took. The rest is left for the next time.
    public func send(hubNow: @MainActor () -> Int64, put: @MainActor ([HubLibraryRecord]) async throws -> [HubLibraryRecord]) async throws -> Int {
        var refused: Set<String> = []
        var count = 0
        while true {
            let records = pending(hubNow: hubNow(), except: refused)
            guard !records.isEmpty else { return count }
            let taken = try await put(records)
            sent(taken)
            count += taken.count
            refused.formUnion(Set(records.map(Self.key)).subtracting(taken.map(Self.key)))
        }
    }

    /// The hub answered with a lower revision than the one asked for: its library was started again.
    public func hubStartedOver() {
        for collection in collections { collection.syncState { $0.hubStartedOver() } }
    }

    /// Records from the hub, the newer ones win. Collections this version doesn't know are skipped.
    public func apply(_ records: [HubLibraryRecord]) {
        for (name, some) in Dictionary(grouping: records, by: \.collection) { byName[name]?.receive(some) }
    }

    /// The next records the hub doesn't have: collection by collection in the order of `declared`, the oldest change
    /// first. Call `sent` with what it took.
    /// - Parameters:
    ///   - hubNow: the hub's clock, unix ms.
    ///   - except: what it refused (`key(_:)`).
    func pending(hubNow: Int64, except refused: Set<String> = [], limit: Int = SharedRecordStore.recordsPerPut) -> [HubLibraryRecord] {
        var records: [HubLibraryRecord] = []
        for collection in collections where records.count < limit {
            collection.load()
            guard !collection.ledger.pending.isEmpty else { continue }
            collection.syncState { $0.correctDates(hubNow: hubNow) }
            let some = collection.ledger.toSend(collection.name).filter { !refused.contains(Self.key($0)) }
            records += some.prefix(limit - records.count)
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

    private nonisolated static func write(_ jobs: [Job], _ files: any SharedRecordFiles) -> [String: String] {
        var failed: [String: String] = [:]
        for job in jobs {
            do { try files.write(job.ledger.encoded(), to: job.url) } catch { failed[job.name] = error.localizedDescription }
        }
        return failed
    }

    private func save() {
        saveTask = nil
        let jobs = jobs()
        guard !jobs.isEmpty else { return }
        unsaved.subtract(jobs.map(\.name))
        writes += 1
        let number = writes
        writing.append((number, unsaved.isEmpty ? waiting : []))
        if unsaved.isEmpty { waiting = [] }
        writer.async { [files] in
            let failed = Self.write(jobs, files)
            Task { @MainActor [weak self] in self?.wrote(number, failed) }
        }
    }

    private func wrote(_ number: Int, _ failed: [String: String]) {
        guard let i = writing.firstIndex(where: { $0.number == number }) else { return }  // `flush` was faster
        let done = writing.remove(at: i).done
        guard failed.isEmpty else {
            for (name, error) in failed { onDiagnostic?("couldn't save \(name).json: \(error)") }
            unsaved.formUnion(failed.keys)
            waiting = done + waiting
            saveTask = saveTask ?? Task { [weak self] in
                try? await Task.sleep(for: .seconds(30))
                guard !Task.isCancelled else { return }
                self?.save()
            }
            return
        }
        for body in done { body() }
    }

    /// Writes what is waiting at once: the app goes to the background.
    public func flush() {
        guard !unsaved.isEmpty || !writing.isEmpty else { return }
        saveTask?.cancel()
        saveTask = nil
        let jobs = jobs()
        let failed = writer.sync { [files] in Self.write(jobs, files) }
        unsaved.subtract(jobs.map(\.name))
        unsaved.formUnion(failed.keys)
        guard unsaved.isEmpty else { return }
        let done = writing.flatMap(\.done) + waiting
        writing = []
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
