import Foundation

/// Flow's transitions on the Songless Hub (hub/PROTOCOL.md section 7a, collection `transition`): when each one last
/// changed on this device, the ones reset to the default (kept as removals, so the other devices reset them too), and
/// the newest-wins rule for another device's records. The iPhone's `HubTransitions` keeps it in UserDefaults; the PC's
/// port is `TransitionLedger` in windows/src/OpenMusic.Core/Library/TransitionSync.cs (same rules, same tests,
/// Fixtures/transition-sync.json).
///
/// (What an app updated from one that didn't know places or tempos has to read once more: `PlacesCatchUp`.)
///
/// The ledger doesn't hold the transitions (PlaybackSettings does). It compares what it saw last with what is there
/// now (`observe`), so every way a transition changes counts (the menu, the editor, a restored backup), and a record
/// from another device is taken as seen before it reaches the settings (`receive`), so it never goes back out as a
/// change made here.
public struct TransitionLedger: Sendable, Equatable {
    public static let collection = "transition"
    /// PlaybackSettings' caps: past them the oldest is pushed out to make room (not a reset, so not sent as one).
    public static let maxSongs = 2000
    public static let maxPairs = 5000
    /// Removals kept at most; past it the oldest are forgotten.
    public static let maxRemovals = 7000
    /// The time a transition saved before the ledger existed gets: older than any change anyone made since, so a
    /// device that already has a newer one keeps it, and the first device to send one wins over another's from before.
    public static let legacyStamp: Int64 = 1000
    /// The hub refuses longer ids (and the whole put with them).
    public static let maxIDLength = 256

    /// A transition picked for one song (how it goes into whatever comes next) or made in the editor for one pair.
    public enum Kind: String, Sendable, Hashable {
        case song
        case pair
    }

    /// A record's id: `song:<song id>` or `pair:<song id>><song id>` (the pair's key as PlaybackSettings keeps it).
    public static func id(_ kind: Kind, _ key: String) -> String { kind.rawValue + ":" + key }

    /// The kind and key of a record's id; nil for one this version doesn't know.
    public static func parse(_ id: String) -> (kind: Kind, key: String)? {
        guard let colon = id.firstIndex(of: ":"), let kind = Kind(rawValue: String(id[..<colon])) else { return nil }
        let key = String(id[id.index(after: colon)...])
        return key.isEmpty ? nil : (kind, key)
    }

    /// Whether another device's record replaces what this device has: `changed` is when the transition here last
    /// changed, `removed` when it was reset here (at most one of them is set). The hub's own rule: the later one wins,
    /// and on a tie a removal wins; between two transitions made at the same moment the hub kept the one it got first,
    /// which is the one it sends, so that one is taken too.
    public static func takes(updatedAt: Int64, deleted: Bool, changed: Int64?, removed: Int64?) -> Bool {
        if let changed { return updatedAt >= changed }
        if let removed { return updatedAt > removed }
        return true
    }

    /// What `receive` asks the settings to do: set a transition, or reset it (`choice` nil).
    public struct Outcome: Sendable, Equatable {
        public var kind: Kind
        public var key: String
        public var choice: TransitionChoice?
    }

    /// A record to send: a transition (`choice`) or a reset (nil), with when it changed (unix ms).
    public struct Record: Sendable, Equatable {
        public var id: String
        public var updatedAt: Int64
        public var choice: TransitionChoice?
    }

    /// When each transition here last changed (unix ms), by record id.
    public private(set) var changes: [String: Int64]
    /// When each transition was reset to the default (unix ms), by record id.
    public private(set) var removals: [String: Int64]
    /// What `observe` saw last (nil before the first look of a run). Not saved: a run starts from what is there.
    private var seenSongs: [String: TransitionChoice]?
    private var seenPairs: [String: TransitionChoice]?
    /// Keys another device's records brought in since the last look (taken as seen, so the look can't tell they are new;
    /// the cap may have pushed others out to make room for them).
    private var arrivedSongs: Set<String> = []
    private var arrivedPairs: Set<String> = []

    public init(changes: [String: Int64] = [:], removals: [String: Int64] = [:]) {
        self.changes = changes
        self.removals = removals
    }

    /// Whether the ledger knows of this record id (for pruning what a hub was known to have).
    public func tracks(_ id: String) -> Bool { changes[id] != nil || removals[id] != nil }

    // MARK: This device's changes

    /// Looks at the transitions as they are now (PlaybackSettings' `transitions` and `pairTransitions`). The first look
    /// of a run stamps the ones without a time with `legacyStamp`; later looks stamp what changed since with `now`
    /// (later than its last time, so it beats what this device had) and keep a removal for each one reset. One pushed
    /// out by the cap only loses its time. Returns whether anything changed here that should go to the hub.
    @discardableResult
    public mutating func observe(songs: [String: TransitionChoice], pairs: [String: TransitionChoice], now: Int64) -> Bool {
        defer {
            seenSongs = songs
            seenPairs = pairs
            arrivedSongs = []
            arrivedPairs = []
        }
        guard let oldSongs = seenSongs, let oldPairs = seenPairs else {
            return firstLook(songs: songs, pairs: pairs, now: now)
        }
        let a = compare(.song, old: oldSongs, new: songs, arrived: arrivedSongs, cap: Self.maxSongs, now: now)
        let b = compare(.pair, old: oldPairs, new: pairs, arrived: arrivedPairs, cap: Self.maxPairs, now: now)
        trimRemovals()
        return a || b
    }

    private mutating func firstLook(songs: [String: TransitionChoice], pairs: [String: TransitionChoice], now: Int64) -> Bool {
        var send = false
        for (kind, values) in [(Kind.song, songs), (Kind.pair, pairs)] {
            for key in values.keys {
                let id = Self.id(kind, key)
                guard changes[id] == nil else { continue }
                // Set again while nothing watched, after a reset: a change of now. Otherwise saved before the ledger.
                if let removed = removals.removeValue(forKey: id) {
                    changes[id] = max(now, removed + 1)
                } else {
                    changes[id] = Self.legacyStamp
                }
                send = true
            }
        }
        // Times of transitions that aren't there any more (gone while nothing watched): dropped, not sent as resets.
        for id in Array(changes.keys) {
            guard let (kind, key) = Self.parse(id) else {
                changes[id] = nil
                continue
            }
            if (kind == .song ? songs : pairs)[key] == nil { changes[id] = nil }
        }
        trimRemovals()
        return send
    }

    private mutating func compare(_ kind: Kind, old: [String: TransitionChoice], new: [String: TransitionChoice],
                                  arrived: Set<String>, cap: Int, now: Int64) -> Bool {
        if old == new { return false }
        // The cap pushes the oldest out only to make room for one that came in (set here, or another device's): at the
        // cap with one new. Without one, what went was reset, also while the list is over the cap (a restored backup
        // joins without it, and a reset there pushes nothing out).
        let madeRoom = new.count >= cap && (new.keys.contains { old[$0] == nil } || arrived.contains { new[$0] != nil })
        var send = false
        for (key, choice) in new where old[key] != choice {
            stamp(Self.id(kind, key), now: now)
            send = true
        }
        for key in old.keys where new[key] == nil {
            let id = Self.id(kind, key)
            let last = changes.removeValue(forKey: id) ?? 0
            // At the cap one came in and the oldest went: the other devices keep theirs.
            if madeRoom { continue }
            removals[id] = max(now, last + 1)
            send = true
        }
        return send
    }

    private mutating func stamp(_ id: String, now: Int64) {
        let removed = removals.removeValue(forKey: id) ?? 0
        let last = max(changes[id] ?? 0, removed)
        changes[id] = max(now, last + 1)
    }

    /// A pair kept with the places it plays at (`TransitionChoice.withPlaces`): nothing anyone changed, so it is only just newer
    /// than it was. Sent to the other devices, it takes the place of what they have of it, but never of a change made there
    /// meanwhile. Returns false when it isn't the one seen last.
    public mutating func settle(pair key: String, _ choice: TransitionChoice) -> Bool {
        let id = Self.id(.pair, key)
        guard seenPairs?[key] != nil, let last = changes[id] else { return false }
        changes[id] = last + 1
        seenPairs?[key] = choice
        return true
    }

    private mutating func trimRemovals() {
        guard removals.count > Self.maxRemovals else { return }
        let oldest = removals.sorted { $0.value != $1.value ? $0.value < $1.value : $0.key < $1.key }
        for (id, _) in oldest.prefix(removals.count - Self.maxRemovals) { removals[id] = nil }
    }

    // MARK: Another device's changes

    /// Another device's record (`choice` nil when it is a reset, or when its data couldn't be read). Returns what to do
    /// to the settings when it is newer than what this device has (`takes`), and takes it as seen, so the change it
    /// makes isn't sent back; nil when it is older, unreadable or of a kind this version doesn't know. Removals past
    /// `maxRemovals` are forgotten at the next `observe`.
    public mutating func receive(id: String, updatedAt: Int64, deleted: Bool, choice: TransitionChoice?) -> Outcome? {
        guard let (kind, key) = Self.parse(id), updatedAt > 0, deleted || choice != nil,
              Self.takes(updatedAt: updatedAt, deleted: deleted, changed: changes[id], removed: removals[id]) else { return nil }
        // The same change as it came back from an app that dropped its tempo, places or exact length (to a hub that was started
        // again, or to another one): what is here stays, just newer, so the others get it whole again.
        if !deleted, updatedAt == changes[id], let mine = (kind == .song ? seenSongs : seenPairs)?[key], let choice, mine.isLeft(by: choice) {
            changes[id] = updatedAt + 1
            return nil
        }
        if deleted {
            changes[id] = nil
            removals[id] = updatedAt
            if kind == .song {
                seenSongs?[key] = nil
                arrivedSongs.remove(key)
            } else {
                seenPairs?[key] = nil
                arrivedPairs.remove(key)
            }
            return Outcome(kind: kind, key: key, choice: nil)
        }
        removals[id] = nil
        changes[id] = updatedAt
        if kind == .song {
            if let seen = seenSongs, seen[key] == nil { arrivedSongs.insert(key) }
            seenSongs?[key] = choice
        } else {
            if let seen = seenPairs, seen[key] == nil { arrivedPairs.insert(key) }
            seenPairs?[key] = choice
        }
        return Outcome(kind: kind, key: key, choice: choice)
    }

    // MARK: Sending

    /// The transitions changed or reset here (or taken from another hub) since this hub had them: `known` is the time
    /// of each one the hub has from here or sent here. Oldest change first; ids the hub would refuse are left out.
    public func pending(known: [String: Int64], songs: [String: TransitionChoice], pairs: [String: TransitionChoice]) -> [Record] {
        var records: [Record] = []
        for (id, at) in changes where at > (known[id] ?? 0) && id.utf16.count <= Self.maxIDLength {
            guard let (kind, key) = Self.parse(id), let choice = (kind == .song ? songs : pairs)[key] else { continue }
            records.append(Record(id: id, updatedAt: at, choice: choice))
        }
        for (id, at) in removals where at > (known[id] ?? 0) && id.utf16.count <= Self.maxIDLength {
            records.append(Record(id: id, updatedAt: at, choice: nil))
        }
        return records.sorted { $0.updatedAt != $1.updatedAt ? $0.updatedAt < $1.updatedAt : $0.id < $1.id }
    }
}

/// Whether what is known of a hub was read whole by an app that knows a transition's places, its exact length, its way and the
/// next song's tempo.
/// One that doesn't takes the record without them and goes on past its revision, so after its update they would never come:
/// everything is read once more then. Kept (`isKnown`) only once such a pass is through; one that broke off is made again.
/// Port: `LibrarySync` in windows/src/OpenMusic.Core/Library/LibrarySync.Shared.cs.
public struct PlacesCatchUp: Sendable, Equatable {
    /// To be saved for the hub.
    public private(set) var isKnown: Bool
    /// This catch-up reads the hub's library from the start; up to where it has.
    private var readsAll = false
    private var readUpTo: Int64 = 0

    public init(isKnown: Bool) { self.isKnown = isKnown }

    /// - Parameters:
    ///   - kept: what was seen of the hub when this was last saved. An app from before goes on without it, and leaves out the
    ///     places of what comes meanwhile and of what it saves: once it is updated again, everything is read again.
    ///   - revision: what is seen of the hub.
    public init(kept: Int64?, seen revision: Int64) { self.init(isKnown: kept == revision) }

    /// A page came: asked for what is newer than `since`, it goes up to `revision`.
    public mutating func read(since: Int64, upTo revision: Int64) {
        // From the start, or on from a page that was read from the start. (Lower than asked: the hub began anew and sent all.)
        readsAll = since == 0 || revision < since || (readsAll && since == readUpTo)
        readUpTo = revision
    }

    /// Everything has to be fetched once more. `revision`: what is seen of the hub.
    public func needsEverything(seen revision: Int64) -> Bool { !isKnown && !readsAll && revision != 0 }

    /// A catch-up is through. Returns whether `isKnown` is to be saved now.
    public mutating func caughtUp() -> Bool {
        guard readsAll, !isKnown else { return false }
        isKnown = true
        return true
    }
}
