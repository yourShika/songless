import Foundation

// What the listener set for one song (its start and end, its tempo, its Canvas) and the equalizer, as the hub carries them
// (hub/PROTOCOL.md 7a), and what keeps the stores that hold them and their collections the same. No UI here.
// Port: windows/src/OpenMusic.Core/Library/SongSettingRecords.cs. Both run the cases in
// Tests/SonglessLogicTests/Fixtures/setting-records.json.

/// Where a song starts and ends, ms (collection `trim`, id the song's).
public struct TrimRecord: Codable, Sendable, Hashable {
    public var startMs: Int64?
    public var endMs: Int64?

    public init(startMs: Int64? = nil, endMs: Int64? = nil) {
        self.startMs = startMs
        self.endMs = endMs
    }

    public init(from decoder: any Decoder) throws {
        let container = try decoder.container(keyedBy: CodingKeys.self)
        startMs = container.sharedTime(forKey: .startMs)
        endMs = container.sharedTime(forKey: .endMs)
    }
}

/// A song's own tempo (collection `speed`, id the song's). It says nothing without a rate.
public struct SpeedRecord: Codable, Sendable, Hashable {
    public var rate: Double?
    public var keepPitch: Bool?

    public init(rate: Double?, keepPitch: Bool?) {
        self.rate = rate
        self.keepPitch = keepPitch
    }

    public init(from decoder: any Decoder) throws {
        let container = try decoder.container(keyedBy: CodingKeys.self)
        rate = container.sharedNumber(forKey: .rate)
        keepPitch = try container.decodeIfPresent(Bool.self, forKey: .keepPitch)
    }
}

/// The equalizer (collection `setting`, id `EqualizerRecord.id`), for the devices on which the listener turned "Same
/// Equalizer on All Devices" on.
public struct EqualizerRecord: Codable, Sendable, Hashable {
    public static let id = "eq"

    public var on: Bool?
    /// The preset the gains came from; missing when they were set by hand.
    public var preset: String?
    /// dB, 32 Hz to 16 kHz.
    public var gains: [Double]?

    public init(on: Bool?, preset: String?, gains: [Double]?) {
        self.on = on
        self.preset = preset
        self.gains = gains
    }
}

extension SharedSpec where Value == TrimRecord {
    public static var trim: Self { SharedSpec("trim", cap: 5000) }
}

extension SharedSpec where Value == SpeedRecord {
    public static var speed: Self { SharedSpec("speed", cap: 5000) }
}

extension SharedSpec where Value == HubJSON {
    /// A Canvas the listener chose, as in the backup's `canvas.choices.v1` (which is why this isn't in the backup itself).
    public static var canvas: Self { SharedSpec("canvas", cap: 5000, whenFull: .refuse, isInBackup: false) }
}

extension SharedSpec where Value == EqualizerRecord {
    /// Settings that are the same on the devices that want it. They are in the backup as settings.
    public static var setting: Self { SharedSpec("setting", cap: 50, whenFull: .refuse, isInBackup: false) }
}

/// Keeps one of the player's `SongRecords` (which has its own file) and its collection the same: both know the time of each
/// change, and the later one counts. Every change of the player's goes into the collection at once, so what the collection
/// says after that is right (its times may have been set right by the hub's clock).
@MainActor
public final class SongRecordSharing<Record: Codable & Sendable & Equatable> {
    public typealias Change = SharedCollection<Record>.Dated

    private let shared: SharedCollection<Record>
    private let take: @MainActor ([String: Change]) -> Void

    /// - Parameters:
    ///   - here: what the player has, removals included.
    ///   - take: what the collection says about songs that changed: the player's and its file's new records.
    public init(_ shared: SharedCollection<Record>, here: [String: Change], take: @escaping @MainActor ([String: Change]) -> Void) {
        self.shared = shared
        self.take = take
        push(here)
        pull(shared.ids)
        shared.onChange { [weak self] in self?.pull(Array($0.ids)) }
    }

    /// The player's records changed.
    public func push(_ records: [String: Change]) { shared.take(records) }

    private func pull(_ ids: [String]) {
        var changes: [String: Change] = [:]
        for id in ids {
            if let at = shared.changedAt(id) {
                if let record = shared[id] { changes[id] = Change(record, at: at) }
            } else if let gone = shared.removedAt(id) {
                changes[id] = Change(nil, at: gone)
            }
        }
        if !changes.isEmpty { take(changes) }
    }
}

/// "Same Equalizer on All Devices": while it is on, this device's equalizer and the shared one are the same. Off (as it is at
/// first: headphones and speakers differ), neither touches the other.
@MainActor
public final class EqualizerSharing {
    private let shared: SharedCollection<EqualizerRecord>
    private let isOn: @MainActor () -> Bool
    private let here: @MainActor () -> EqualizerRecord
    private let take: @MainActor (EqualizerRecord) -> Void
    private var isTaking = false

    public init(_ shared: SharedCollection<EqualizerRecord>, isOn: @escaping @MainActor () -> Bool, here: @escaping @MainActor () -> EqualizerRecord,
                take: @escaping @MainActor (EqualizerRecord) -> Void) {
        self.shared = shared
        self.isOn = isOn
        self.here = here
        self.take = take
        if isOn() { pull() }
        shared.onChange { [weak self] change in
            if change.isRemote, change.ids.contains(EqualizerRecord.id), self?.isOn() == true { self?.pull() }
        }
    }

    /// The listener turned the switch on: the equalizer the other devices share comes here, or this one is the first.
    public func turnedOn() {
        if shared[EqualizerRecord.id]?.gains != nil { pull() } else { changed() }
    }

    /// The equalizer changed here.
    public func changed() {
        guard !isTaking, isOn() else { return }
        let record = here()
        if record != shared[EqualizerRecord.id] { shared.set(record, for: EqualizerRecord.id) }
    }

    private func pull() {
        guard let record = shared[EqualizerRecord.id], record != here() else { return }
        isTaking = true
        defer { isTaking = false }
        take(record)
    }
}

/// The Canvases chosen by hand and their collection. The choices themselves have no time: each one is compared with the
/// record, which changed last with it. Choices from before they were shared (or after the collection's file was lost) are
/// dated long ago, so they lose to any choice made anywhere since, as Flow's transitions do.
@MainActor
public final class CanvasSharing {
    /// The time of a choice nobody knows the time of.
    public static let longAgo: Int64 = 1000

    private let shared: SharedCollection<HubJSON>
    private let here: @MainActor () -> [String: HubJSON]
    private let take: @MainActor ([String: HubJSON?]) -> Void
    private let isReadable: @MainActor (HubJSON) -> Bool
    private var isTaking = false

    /// - Parameters:
    ///   - here: the choices on this device, by song.
    ///   - take: choices made on another device; nil: back to automatic.
    ///   - isReadable: whether this version knows this kind of choice. One it doesn't stays on the hub as it is.
    public init(_ shared: SharedCollection<HubJSON>, here: @escaping @MainActor () -> [String: HubJSON],
                take: @escaping @MainActor ([String: HubJSON?]) -> Void, isReadable: @escaping @MainActor (HubJSON) -> Bool) {
        self.shared = shared
        self.here = here
        self.take = take
        self.isReadable = isReadable
        let mine = here()
        shared.take(mine.filter { !shared.contains($0.key) && shared.removedAt($0.key) == nil }.mapValues { .init($0, at: Self.longAgo) })
        pull(shared.ids + mine.keys)
        shared.onChange { [weak self] change in
            if change.isRemote { self?.pull(Array(change.ids)) }
        }
    }

    /// The listener chose a Canvas for a song, or (nil) went back to automatic. Only that removes one everywhere: a choice that
    /// is merely missing here may have been lost with its file.
    public func changed(_ song: String, to choice: HubJSON?) {
        guard !isTaking else { return }
        if let choice {
            if choice != shared[song] { shared.set(choice, for: song) }
        } else if let known = shared[song], isReadable(known) {
            shared.remove(song)
        }
    }

    /// A restored backup's choices joined the ones here.
    public func restored() {
        guard !isTaking else { return }
        shared.set(here().filter { $0.value != shared[$0.key] })
    }

    private func pull(_ ids: [String]) {
        let mine = here()
        var changes: [String: HubJSON?] = [:]
        for id in ids {
            if let choice = shared[id] {
                if isReadable(choice), mine[id] != choice { changes.updateValue(choice, forKey: id) }
            } else if mine[id] != nil, shared.removedAt(id) != nil {
                changes.updateValue(nil, forKey: id)
            }
        }
        guard !changes.isEmpty else { return }
        isTaking = true
        defer { isTaking = false }
        take(changes)
    }
}
