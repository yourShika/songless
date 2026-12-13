import Foundation

/// One collection of `SharedRecordStore` on this device: its records and removals with their times (unix ms), and which
/// of them the hub doesn't have yet. Only the rules, no files and no clock: hub/PROTOCOL.md 7a "Further collections".
/// Port: `SharedLedger` in windows/src/OpenMusic.Core/Library/SharedLedger.cs, the same rules; both run the cases in
/// Tests/SonglessLogicTests/Fixtures/shared-records.json.
public struct SharedLedger: Sendable, Equatable {
    public struct Entry: Sendable, Equatable, Codable {
        /// When it last changed, unix ms.
        public var at: Int64
        /// Always an object.
        public var data: HubJSON

        public init(at: Int64, data: HubJSON) {
            self.at = at
            self.data = data
        }
    }

    /// The hub refuses longer ids (and the whole message with them).
    public static let maxIDLength = 256
    /// The hub takes 512 KiB of data a record; a little less, because it counts its own way of writing it.
    public static let maxDataBytes = 500 * 1024
    /// A change dated further ahead of the hub's clock than this (ms) comes from a wrong clock (`correctDates`).
    public static let aheadOfHub: Int64 = 5 * 60 * 1000
    /// Times (and other numbers in records) beyond this aren't real ones: a tampered backup, a broken app. Up to it a
    /// Double counts exactly, and adding to one can't overflow.
    public static let maxTime: Int64 = 9_000_000_000_000_000

    public private(set) var records: [String: Entry] = [:]
    /// What was removed, and when: an older copy on another device doesn't bring it back.
    public private(set) var removals: [String: Int64] = [:]
    /// The hub `pending` is about: the one these records were last shared with. Nil: none yet.
    public private(set) var hub: String?
    /// What that hub had before this device took part in the collection, while it isn't all here. Nil: it is.
    public private(set) var missing: Missing?
    /// The ids whose record or removal here that hub doesn't have, with the time of the version it has (0: none known).
    public private(set) var pending: [String: Int64] = [:]

    /// The hub's revisions up to `to`, read as far as `from`.
    public struct Missing: Sendable, Equatable, Codable {
        public var from: Int64
        public var to: Int64
    }

    public init() {}

    // MARK: Changes here

    /// Sets a record. False when it already says the same. Later than every time seen for it, so a clock that is behind
    /// doesn't lose the change.
    public mutating func set(_ id: String, _ data: HubJSON, now: Int64) -> Bool {
        if records[id]?.data == data { return false }
        let last = max(records[id]?.at ?? 0, removals[id] ?? 0)
        changed(id, from: last)
        removals[id] = nil
        records[id] = Entry(at: Self.later(than: last, now), data: data)
        return true
    }

    /// Removes a record. False when there is none.
    public mutating func remove(_ id: String, now: Int64) -> Bool {
        guard let entry = records.removeValue(forKey: id) else { return false }
        changed(id, from: entry.at)
        removals[id] = Self.later(than: entry.at, now)
        return true
    }

    private static func later(than last: Int64, _ now: Int64) -> Int64 { min(max(now, last + 1), maxTime) }

    /// Not waiting to be sent before: the hub has the version from `last`. (Without a hub nothing waits; `adopt` sends
    /// everything.)
    private mutating func changed(_ id: String, from last: Int64) {
        if hub != nil, pending[id] == nil { pending[id] = last }
    }

    // MARK: From the hub

    /// Another device's record (or one of this device's own, in a catch-up). The hub's rule: the later one wins, on a tie
    /// a removal; between two records of the same moment the hub kept the one it got first, which is this one. Returns
    /// whether the record here changed. One that can't be read (no object, no real time) is left alone.
    public mutating func receive(id: String, at: Int64, deleted: Bool, data: HubJSON?) -> Bool {
        guard !id.isEmpty, at > 0, at <= Self.maxTime else { return false }
        if !deleted {
            guard case .object? = data else { return false }
        }
        if let mine = records[id], at < mine.at {
            pending[id] = at
            return false
        }
        if let gone = removals[id], at <= gone {
            pending[id] = deleted && at == gone ? nil : at
            return false
        }
        pending[id] = nil
        if deleted {
            removals[id] = at
            return records.removeValue(forKey: id) != nil
        }
        guard let data else { return false }
        removals[id] = nil
        let isNew = records[id]?.data != data
        records[id] = Entry(at: at, data: data)
        return isNew
    }

    /// Before records go to or come from a hub. It may have records from before this device took part in the collection
    /// with it (a new version of Songless that knows a new collection, another hub in between): then they are `missing`.
    /// - Parameter seen: the hub's revision the usual catch-up starts from; what is newer comes with that.
    /// - Returns: whether anything changed.
    public mutating func adopt(hub id: String, seen: Int64) -> Bool {
        let isNew = hub != id, before = missing
        if isNew {
            hub = id
            missing = Missing(from: 0, to: seen)
            sendEverything()
        }
        if let some = missing { missing = some.from < min(some.to, seen) ? Missing(from: some.from, to: min(some.to, seen)) : nil }
        return isNew || missing != before
    }

    /// The hub's records up to this revision were read, from where `missing` started or earlier.
    public mutating func read(to revision: Int64) {
        guard let some = missing, revision > some.from else { return }
        missing = revision < some.to ? Missing(from: revision, to: some.to) : nil
    }

    /// The hub lost its library (a lower revision than the one this device saw): it gets everything again. What it has
    /// now all comes with the usual catch-up.
    public mutating func hubStartedOver() {
        missing = nil
        sendEverything()
    }

    /// After the saved file was damaged: the hub fills in what this device lost.
    public mutating func startOver() {
        hub = nil
        missing = nil
        pending = [:]
    }

    private mutating func sendEverything() {
        pending = [:]
        for id in records.keys { pending[id] = 0 }
        for id in removals.keys { pending[id] = 0 }
    }

    // MARK: To the hub

    /// Changes dated ahead of the hub's clock get its time, still later than the version the hub has: otherwise they
    /// would win over everyone's later changes for as long as the clock was ahead.
    public mutating func correctDates(hubNow: Int64) {
        let hubNow = min(hubNow, Self.maxTime)
        for (id, last) in pending {
            let corrected = max(hubNow, last + 1)
            if let entry = records[id], entry.at > hubNow + Self.aheadOfHub, corrected < entry.at {
                records[id]?.at = corrected
            } else if let at = removals[id], at > hubNow + Self.aheadOfHub, corrected < at {
                removals[id] = corrected
            }
        }
    }

    /// What the hub doesn't have, the oldest change first.
    public func toSend(_ collection: String) -> [HubLibraryRecord] {
        pending.keys.compactMap { id -> HubLibraryRecord? in
            if let entry = records[id] { return HubLibraryRecord(collection: collection, id: id, updatedAt: entry.at, data: entry.data) }
            if let at = removals[id] { return HubLibraryRecord(collection: collection, id: id, updatedAt: at, deleted: true, data: nil) }
            return nil
        }
        .sorted { $0.updatedAt != $1.updatedAt ? $0.updatedAt < $1.updatedAt : $0.id < $1.id }
    }

    /// The hub took the version from `at`. One changed here meanwhile still waits.
    public mutating func sent(_ id: String, at: Int64) {
        guard let last = pending[id] else { return }
        if (records[id]?.at ?? removals[id] ?? 0) <= at { pending[id] = nil } else { pending[id] = max(last, at) }
    }

    // MARK: Limits

    /// Over `cap` the oldest records go (not as removals: other devices keep theirs), and the oldest of more than
    /// `maxRemovals` removals are forgotten. Returns the records that went.
    public mutating func trim(cap: Int?, maxRemovals: Int) -> [String] {
        var gone: [String] = []
        if let cap, records.count > cap {
            gone = Self.oldest(records.mapValues(\.at), records.count - cap)
            for id in gone {
                records[id] = nil
                pending[id] = nil
            }
        }
        if removals.count > maxRemovals {
            for id in Self.oldest(removals, removals.count - maxRemovals) {
                removals[id] = nil
                pending[id] = nil
            }
        }
        return gone
    }

    private static func oldest(_ times: [String: Int64], _ count: Int) -> [String] {
        func isOlder(_ a: (key: String, value: Int64), _ b: (key: String, value: Int64)) -> Bool {
            a.value != b.value ? a.value < b.value : a.key < b.key
        }
        if count == 1 { return times.min(by: isOlder).map { [$0.key] } ?? [] }
        return times.sorted(by: isOlder).prefix(count).map(\.key)
    }
}

// MARK: - The file

/// `{ "version": 1, "hub"?, "missing"?: { "from", "to" }, "records": { id: { "at", "data" } }, "removed": { id: at },
/// "pending": { id: at } }`, the same on both apps.
extension SharedLedger {
    private struct File: Codable {
        var version = 1
        var hub: String?
        var missing: Missing?
        var records: [String: Lenient]
        var removed: [String: Time]?
        var pending: [String: Time]?
    }

    /// A time, or nil when it isn't a real one.
    private struct Time: Codable {
        var at: Int64?

        init(_ at: Int64) { self.at = at }

        init(from decoder: any Decoder) throws { at = (try? Double(from: decoder)).flatMap(SharedLedger.real).map { Int64($0) } }

        func encode(to encoder: any Encoder) throws { try at?.encode(to: encoder) }
    }

    /// The number, when it is within `maxTime`.
    static func real(_ number: Double) -> Double? { abs(number) <= Double(maxTime) ? number : nil }

    /// A record, or nil when it can't be read (the others still load).
    private struct Lenient: Codable {
        var entry: Entry?

        init(_ entry: Entry) { self.entry = entry }

        init(from decoder: any Decoder) throws {
            guard let read = try? Entry(from: decoder), read.at > 0, read.at <= SharedLedger.maxTime, case .object = read.data else { return }
            entry = read
        }

        func encode(to encoder: any Encoder) throws { try entry?.encode(to: encoder) }
    }

    /// Throws when the data isn't a collection's file; `skipped` records couldn't be read.
    public static func decode(_ data: Data) throws -> (value: SharedLedger, skipped: Int) {
        let file = try JSONDecoder().decode(File.self, from: data)
        var ledger = SharedLedger()
        ledger.records = file.records.compactMapValues(\.entry)
        ledger.removals = (file.removed ?? [:]).compactMapValues(\.at).filter { ledger.records[$0.key] == nil }
        ledger.hub = file.hub
        ledger.missing = file.hub == nil ? nil : file.missing
        ledger.pending = (file.pending ?? [:]).compactMapValues(\.at).filter { ledger.records[$0.key] != nil || ledger.removals[$0.key] != nil }
        return (ledger, file.records.count - ledger.records.count)
    }

    public func encoded() throws -> Data {
        let encoder = JSONEncoder()
        encoder.outputFormatting = [.withoutEscapingSlashes]
        return try encoder.encode(File(hub: hub, missing: missing, records: records.mapValues(Lenient.init), removed: removals.mapValues(Time.init),
                                       pending: pending.mapValues(Time.init)))
    }
}

// MARK: - Numbers in records

extension KeyedDecodingContainer {
    /// A number in a record, for a record type's own `init(from:)`: whatever another app or an edited backup wrote there, it
    /// can be counted with. Nil when there is none, or none within ±`SharedLedger.maxTime`.
    public func sharedNumber(forKey key: Key) -> Double? { (try? decodeIfPresent(Double.self, forKey: key)).flatMap(SharedLedger.real) }

    /// A time (unix ms) in a record, read like `sharedNumber(forKey:)`.
    public func sharedTime(forKey key: Key) -> Int64? { sharedNumber(forKey: key).map { Int64($0) } }
}
