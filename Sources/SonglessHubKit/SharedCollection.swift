import Foundation
import Observation

/// Declares a collection of `SharedRecordStore`: its name on the hub, the type of its records and its rules. Every
/// collection is listed in `SharedRecordStore.declared`, so its records are taken from the hub and from a backup whether
/// the feature was used yet or not. How a feature uses one: hub/PROTOCOL.md 7a and docs/backup.md.
/// Port: `SharedSpec` in windows/src/OpenMusic.Core/Library/SharedCollection.cs (same names, caps and rules).
public struct SharedSpec<Value: Codable & Sendable>: Sendable {
    /// What happens to a new record when the collection holds `cap` of them.
    public enum WhenFull: Sendable {
        /// The oldest one makes room (other devices keep theirs). For what Songless collects by itself.
        case dropOldest
        /// It isn't taken. For what the listener made, which must not go by itself; another device's records still come in.
        case refuse
    }

    public let name: String
    public let cap: Int
    public let whenFull: WhenFull
    /// Songless writes these by itself while music plays (found songs, measurements): in a Private Session nothing is
    /// written, except by hand (`set(_:for:byHand:)`).
    public let isAutomatic: Bool
    public let isInBackup: Bool
    /// Many and never urgent (measurements): sent last, a few at a time, and only while the hub is reached over the local
    /// network (`SharedRecordStore.sendBulk`).
    public let isBulk: Bool

    /// - Parameter name: at most 32 characters, the same on both apps.
    public init(_ name: String, cap: Int, whenFull: WhenFull = .dropOldest, isAutomatic: Bool = false, isInBackup: Bool = true, isBulk: Bool = false) {
        self.name = name
        self.cap = cap
        self.whenFull = whenFull
        self.isAutomatic = isAutomatic
        self.isInBackup = isInBackup
        self.isBulk = isBulk
    }
}

/// A `SharedSpec` of any record type, for the list of all collections.
public protocol AnySharedSpec: Sendable {
    var name: String { get }
    @MainActor func makeCollection(in store: SharedRecordStore, url: URL?, files: any SharedRecordFiles) -> AnySharedCollection
}

extension SharedSpec: AnySharedSpec {
    @MainActor public func makeCollection(in store: SharedRecordStore, url: URL?, files: any SharedRecordFiles) -> AnySharedCollection {
        SharedCollection(self, store: store, url: url, files: files)
    }
}

/// What became of a write.
public enum SharedWrite: Sendable, Equatable {
    case saved
    /// The record already said the same.
    case unchanged
    /// The collection is full and takes no new ones (`SharedSpec.WhenFull.refuse`).
    case full
    /// Songless would have written it by itself during a Private Session.
    case paused
    /// Its id or its data is larger than the hub takes, or it couldn't be written as a JSON object.
    case invalid

    /// The record is as asked.
    public var isDone: Bool { self == .saved || self == .unchanged }
}

/// The records that changed at once, for `AnySharedCollection.onChange`.
public struct SharedChange: Sendable, Equatable {
    public let ids: Set<String>
    /// They came from another device (through the hub).
    public let isRemote: Bool
}

/// A collection without its record type, as the hub sync and the backup use it. Observable: reading records in a view
/// follows every change.
@MainActor
@Observable
public class AnySharedCollection {
    public let name: String
    public let cap: Int
    public let isInBackup: Bool

    /// Moves with every change (what views observe).
    public private(set) var version = 0

    @ObservationIgnored let refusesWhenFull: Bool
    @ObservationIgnored let isAutomatic: Bool
    @ObservationIgnored let isBulk: Bool
    @ObservationIgnored let url: URL?
    @ObservationIgnored unowned let store: SharedRecordStore
    /// Use `load()` first.
    @ObservationIgnored fileprivate(set) var ledger = SharedLedger()
    @ObservationIgnored private var loading: SharedLoad?
    /// What went wrong reading the file at launch.
    @ObservationIgnored private var readProblem: SharedFileProblem?
    @ObservationIgnored private var observers: [UUID: @MainActor (SharedChange) -> Void] = [:]

    fileprivate init(name: String, cap: Int, refusesWhenFull: Bool, isAutomatic: Bool, isInBackup: Bool, isBulk: Bool, store: SharedRecordStore,
                     url: URL?, files: any SharedRecordFiles, decodeAll: @escaping @Sendable (SharedLedger) -> any Sendable) {
        self.name = name
        self.cap = cap
        self.refusesWhenFull = refusesWhenFull
        self.isAutomatic = isAutomatic
        self.isInBackup = isInBackup
        self.isBulk = isBulk
        self.store = store
        self.url = url
        guard let url else { return }
        // Read and decoded off the main thread from the start; the first use waits for what is left of it.
        let load = SharedLoad()
        loading = load
        DispatchQueue.global(qos: .userInitiated).async {
            let read = files.read(url, decode: SharedLedger.decode)
            var ledger = read.value ?? SharedLedger()
            if read.problem != nil { ledger.startOver() }
            load.finish(SharedLoad.Result(ledger: ledger, decoded: decodeAll(ledger), problem: read.problem))
        }
    }

    /// Takes what the launch read. Every access comes through here.
    func load() {
        guard let loading else { return }
        self.loading = nil
        let result = loading.wait()
        ledger = result.ledger
        readProblem = result.problem
        take(decoded: result.decoded)
        // A file read in part (or from its last good version) is written back, so the next launch doesn't tell again.
        if let problem = result.problem, !problem.savesBlocked { store.changed(self) }
    }

    /// What went wrong reading the file at launch.
    public var problem: SharedFileProblem? {
        load()
        return readProblem
    }

    /// How many records there are.
    public var count: Int {
        load()
        _ = version
        return ledger.records.count
    }

    public var isEmpty: Bool { count == 0 }

    public func contains(_ id: String) -> Bool {
        load()
        _ = version
        return ledger.records[id] != nil
    }

    /// Every record's id.
    public var ids: [String] {
        load()
        _ = version
        return Array(ledger.records.keys)
    }

    /// When a record last changed (unix ms). Nil: there is none.
    public func changedAt(_ id: String) -> Int64? {
        load()
        _ = version
        return ledger.records[id]?.at
    }

    /// When a record was removed, here or on another device (unix ms). Nil: never, or it is back.
    public func removedAt(_ id: String) -> Int64? {
        load()
        _ = version
        return ledger.removals[id]
    }

    /// Called after every change, with the ids, for what isn't a view. Kept until `removeObserver` or the end of the app.
    @discardableResult
    public func onChange(_ handler: @escaping @MainActor (SharedChange) -> Void) -> UUID {
        let id = UUID()
        observers[id] = handler
        return id
    }

    public func removeObserver(_ id: UUID) { observers[id] = nil }

    // MARK: Changes

    /// Removes a record here and on every device. False when there is none.
    @discardableResult
    public func remove(_ id: String) -> Bool { remove([id]) == 1 }

    /// Removes records, as one change. Returns how many there were.
    @discardableResult
    public func remove(_ ids: some Sequence<String>) -> Int {
        load()
        let now = store.now()
        var changed: Set<String> = []
        for id in ids where ledger.remove(id, now: now) { changed.insert(id) }
        finish(changed, isRemote: false)
        return changed.count
    }

    private static let month: Int64 = 30 * 86_400_000

    /// Full, and a new record is wanted (`SharedSpec.WhenFull.refuse`): records of things that don't exist anymore make
    /// room. A record whose thing just isn't here goes only after a month without a change: it may still come from another
    /// device.
    /// - Parameters:
    ///   - here: the ids of what there is, with what can still be brought back.
    ///   - gone: the ids of what was deleted.
    /// - Returns: whether there is room for another.
    public func makeRoom(here: Set<String>, gone: Set<String>) -> Bool {
        if count < cap { return true }
        let old = store.now() - Self.month
        remove(ledger.records.filter { !here.contains($0.key) && (gone.contains($0.key) || $0.value.at < old) }.map(\.key))
        return count < cap
    }

    /// The collection as a backup keeps it: the data by id.
    func backup() -> [String: HubJSON] {
        load()
        return ledger.records.mapValues(\.data)
    }

    /// Records from a backup join the ones here; the backup's wins for the same id. What that changes counts as changed
    /// now, so the hub gives it to the other devices instead of bringing its own version back. Returns how many changed.
    func restore(_ records: [String: HubJSON]) -> Int {
        load()
        let now = store.now()
        var changed: Set<String> = []
        for (id, data) in records where Self.fits(id, data) && ledger.set(id, data, now: now) { changed.insert(id) }
        finish(changed, isRemote: false)
        return changed.count
    }

    /// Records from the hub.
    func receive(_ records: [HubLibraryRecord]) {
        load()
        var changed: Set<String> = []
        for record in records where record.collection == name {
            if ledger.receive(id: record.id, at: record.updatedAt, deleted: record.isDeleted, data: record.data) { changed.insert(record.id) }
        }
        finish(changed, isRemote: true)
    }

    /// A change of what the hub has, not of the records.
    func syncState<Result>(_ body: (inout SharedLedger) -> Result) -> Result {
        load()
        let result = body(&ledger)
        store.changed(self)
        return result
    }

    fileprivate func set(_ id: String, _ data: HubJSON, now: Int64) -> Bool { ledger.set(id, data, now: now) }
    fileprivate func removeNow(_ id: String, now: Int64) -> Bool { ledger.remove(id, now: now) }

    fileprivate func finish(_ changed: Set<String>, isRemote: Bool) {
        var changed = changed
        changed.formUnion(ledger.trim(cap: refusesWhenFull ? nil : cap, maxRemovals: max(1000, cap)))
        // Even without a change to see, the hub sync may have moved times: they are saved.
        if isRemote || !changed.isEmpty { store.changed(self) }
        guard !changed.isEmpty else { return }
        forget(changed)
        version += 1
        let change = SharedChange(ids: changed, isRemote: isRemote)
        for observer in observers.values { observer(change) }
        if !isRemote { store.onLocalChange?() }
    }

    static func fits(_ id: String, _ data: HubJSON) -> Bool {
        guard !id.isEmpty, id.utf16.count <= SharedLedger.maxIDLength, case .object = data else { return false }
        return ((try? JSONEncoder().encode(data))?.count ?? .max) <= SharedLedger.maxDataBytes
    }

    // The typed side's cache.
    fileprivate func take(decoded: any Sendable) {}
    fileprivate func forget(_ ids: Set<String>) {}
}

/// A collection's records, read and written as `Value`. From `SharedRecordStore`, e.g. `store[.folder]`.
///
/// A record's data may hold fields this version doesn't know (from a newer one on another device): writing the record
/// keeps them. A record this version can't read at all isn't in `all` and `subscript`, but stays and is shared on.
@MainActor
public final class SharedCollection<Value: Codable & Sendable>: AnySharedCollection {
    private var decoded: [String: Value] = [:]
    /// Not in `decoded` because they can't be read.
    private var unreadable: Set<String> = []

    init(_ spec: SharedSpec<Value>, store: SharedRecordStore, url: URL?, files: any SharedRecordFiles) {
        super.init(name: spec.name, cap: spec.cap, refusesWhenFull: spec.whenFull == .refuse, isAutomatic: spec.isAutomatic,
                   isInBackup: spec.isInBackup, isBulk: spec.isBulk, store: store, url: url, files: files) { ledger in
            ledger.records.compactMapValues { try? $0.data.decode(Value.self) }
        }
    }

    public subscript(id: String) -> Value? {
        load()
        _ = version
        if let value = decoded[id] { return value }
        guard !unreadable.contains(id), let entry = ledger.records[id] else { return nil }
        let value = try? entry.data.decode(Value.self)
        if let value { decoded[id] = value } else { unreadable.insert(id) }
        return value
    }

    /// Every record, by id.
    public var all: [String: Value] {
        load()
        _ = version
        if decoded.count + unreadable.count != ledger.records.count {
            for id in ledger.records.keys where decoded[id] == nil { _ = self[id] }
        }
        return decoded
    }

    /// Writes a record here and on every device.
    /// - Parameter byHand: the listener did this, so it counts in a Private Session too (`SharedSpec.isAutomatic`).
    @discardableResult
    public func set(_ value: Value, for id: String, byHand: Bool = false) -> SharedWrite { set([id: value], byHand: byHand)[id] ?? .invalid }

    /// Writes records as one change. Returns what became of each.
    @discardableResult
    public func set(_ values: [String: Value], byHand: Bool = false) -> [String: SharedWrite] {
        load()
        if isAutomatic, !byHand, store.isPrivate() { return values.mapValues { _ in .paused } }
        let now = store.now()
        var changed: Set<String> = []
        let result = values.map { id, value -> (String, SharedWrite) in
            guard let data = merged(value, into: id), Self.fits(id, data) else { return (id, .invalid) }
            if refusesWhenFull, ledger.records[id] == nil, ledger.records.count >= cap { return (id, .full) }
            guard set(id, data, now: now) else { return (id, .unchanged) }
            changed.insert(id)
            return (id, .saved)
        }
        finish(changed, isRemote: false)
        return Dictionary(uniqueKeysWithValues: result)
    }

    /// A change kept elsewhere on this device, with the time it was made (unix ms); no value is a removal.
    public struct Dated: Sendable {
        public var value: Value?
        public var at: Int64

        public init(_ value: Value?, at: Int64) {
            self.value = value
            self.at = at
        }
    }

    /// Takes the changes that are later than what is known of the record here, with their times. Returns the ids that changed.
    @discardableResult
    public func take(_ changes: [String: Dated]) -> Set<String> {
        load()
        var changed: Set<String> = []
        for (id, change) in changes {
            let known = ledger.records[id]?.at
            guard change.at > 0, change.at <= SharedLedger.maxTime, change.at > max(known ?? 0, ledger.removals[id] ?? 0) else { continue }
            if let value = change.value {
                guard known != nil || !refusesWhenFull || ledger.records.count < cap, let data = merged(value, into: id), Self.fits(id, data),
                      set(id, data, now: change.at) else { continue }
            } else if !removeNow(id, now: change.at) {
                continue
            }
            changed.insert(id)
        }
        finish(changed, isRemote: false)
        return changed
    }

    /// The value as JSON, with the fields of the record here that this version doesn't know.
    private func merged(_ value: Value, into id: String) -> HubJSON? {
        guard case .object(var data)? = try? HubJSON.from(value) else { return nil }
        if case .object(let old)? = ledger.records[id]?.data, let known = self[id], case .object(let knownData)? = try? HubJSON.from(known) {
            for (key, field) in old where knownData[key] == nil && data[key] == nil { data[key] = field }
        }
        return .object(data)
    }

    fileprivate override func take(decoded: any Sendable) {
        self.decoded = decoded as? [String: Value] ?? [:]
        unreadable = Set(ledger.records.keys).subtracting(self.decoded.keys)
    }

    fileprivate override func forget(_ ids: Set<String>) {
        for id in ids { decoded[id] = nil }
        unreadable.subtract(ids)
    }
}

/// A collection's file being read off the main thread.
private final class SharedLoad: @unchecked Sendable {
    struct Result: Sendable {
        var ledger: SharedLedger
        var decoded: any Sendable
        var problem: SharedFileProblem?
    }

    private let condition = NSCondition()
    private var result: Result?

    func finish(_ result: Result) {
        condition.lock()
        self.result = result
        condition.broadcast()
        condition.unlock()
    }

    func wait() -> Result {
        condition.lock()
        defer { condition.unlock() }
        while true {
            if let result { return result }
            condition.wait()
        }
    }
}
