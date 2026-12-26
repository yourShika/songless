import Foundation
import OpenMusicCore
import SonglessHubKit

/// Keeps the Songless playlists, the plays (for Stats and Recap) and Flow's transitions (`HubTransitions`) the same on
/// every device paired with the hub: on connecting it takes what changed elsewhere, then sends what changed here; while
/// connected, changes go both ways as they happen. The newest change of a playlist or transition wins; a playlist
/// changed on two devices at once is merged (`MixMerge`). Plays add up, except the ones taken out of the statistics
/// (`PlayRemovals`).
///
/// Only while the listener shares the library with this hub (`isSharing`): a new pairing asks, and nothing goes either
/// way until the listener turns it on, so a hub paired by mistake never gets the playlists or can delete them.
@MainActor
final class HubLibrarySync {
    private weak var model: AppModel?
    private let transitions: HubTransitions?
    /// Every other collection (`HubLibrarySync+Shared.swift`).
    let shared: SharedRecordStore
    let hubID: String
    private var pushTask: Task<Void, Never>?
    private(set) var catchingUp = false
    /// What the hub had in new collections is still to be read (`readShared`); these are sent after that.
    var sharedWaits = false
    /// A new welcome came while the last catch-up still ran (a quick reconnect): once more after it.
    private var catchUpAgain = false
    private var pushing = false
    var sendingBulk = false
    private var pushAgain = false
    /// Playlists that came in parts.
    private var inbox = HubMixInbox()
    /// What else is kept per hub, in a file: for merging and for tidying up parts.
    private var memory = Memory()
    /// The names of playlists that are too large for the hub, whenever they were looked at.
    var onLeftOut: (([String]) -> Void)?
    /// Everything went both ways (`syncedAt`).
    var onSynced: ((Date) -> Void)?
    /// The last catch-up came through to its end, the new collections' part included.
    var isCaughtUp = false
    /// A change here waits for its moment to be sent (`localChange`).
    private var pushDue = false

    private struct Memory: Codable, Equatable {
        /// Each playlist as it was in the version this iPhone and the hub last had in common.
        var bases: [String: MixSnapshot] = [:]
        /// The parts the hub has of each large playlist.
        var parts: [String: HubMixParts] = [:]
    }

    init(model: AppModel, hubID: String, transitions: HubTransitions?) {
        self.model = model
        self.transitions = transitions
        self.hubID = hubID
        shared = model.sharedRecords
        // mixes.json or play-log.json was damaged at launch: forget what the hub was known to have, so the catch-up
        // fetches everything again and the hub fills in what this iPhone lost (the newest version still wins). Once.
        if model.libraryStartOver {
            model.libraryStartOver = false
            UserDefaults.standard.removeObject(forKey: defaultsPrefix + "revision")
            UserDefaults.standard.removeObject(forKey: defaultsPrefix + "mixes")
            UserDefaults.standard.removeObject(forKey: defaultsPrefix + "transitions")
            for stage in Self.transitionStages { UserDefaults.standard.removeObject(forKey: defaultsPrefix + stage) }
            UserDefaults.standard.removeObject(forKey: defaultsPrefix + "own.readTo")
        } else if let data = try? Data(contentsOf: memoryURL), let saved = try? JSONDecoder().decode(Memory.self, from: data) {
            memory = saved
        }
        let readTo = (UserDefaults.standard.object(forKey: defaultsPrefix + "own.readTo") as? NSNumber)?.int64Value
        readsOwn = OwnPlaylists.readFrom(revision: revision, readTo: readTo) == revision
        places = PlacesCatchUp(kept: (UserDefaults.standard.object(forKey: defaultsPrefix + Self.transitionStages.last!) as? NSNumber)?.int64Value, seen: revision)
        // Playlists that are as the hub has them, from before this was kept (or after the file was lost).
        let known = self.known
        for mix in model.mixes.mixes where known[mix.id.uuidString] == mix.version && memory.bases[mix.id.uuidString]?.version != mix.version {
            memory.bases[mix.id.uuidString] = MixSnapshot(mix)
        }
    }

    private var memoryURL: URL {
        FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
            .appendingPathComponent("OpenMusic", isDirectory: true)
            .appendingPathComponent("hub-library-\(MixSnapshot.hash(Data(hubID.utf8))).json")
    }

    private func saveMemory(since before: Memory) {
        guard memory != before, let data = try? JSONEncoder().encode(memory) else { return }
        try? FileManager.default.createDirectory(at: memoryURL.deletingLastPathComponent(), withIntermediateDirectories: true)
        try? data.write(to: memoryURL, options: [.atomic, .completeFileProtectionUntilFirstUserAuthentication])
    }

    // MARK: State kept per hub

    private var defaultsPrefix: String { "hub.library.\(hubID)." }

    /// Whether this iPhone shares its Songless playlists, plays and transitions with this hub, both ways. A pairing made
    /// since the question exists has the answer saved (off unless the listener turned it on); a pairing from before
    /// shares, as it always did.
    var isSharing: Bool {
        get { UserDefaults.standard.object(forKey: defaultsPrefix + "share") as? Bool ?? true }
        set { UserDefaults.standard.set(newValue, forKey: defaultsPrefix + "share") }
    }

    /// Saves the answer for a hub before its first connection (pairing).
    static func setSharing(_ on: Bool, hubID: String) {
        UserDefaults.standard.set(on, forKey: "hub.library.\(hubID).share")
    }

    /// When the last catch-up and everything sent after it came through without an error ("Last Synced"). Never fresh by
    /// mistake: people go by it when they move to another hub.
    static func syncedAt(hubID: String) -> Date? {
        (UserDefaults.standard.object(forKey: "hub.library.\(hubID).syncedAt") as? NSNumber).map { Date(timeIntervalSince1970: $0.doubleValue / 1000) }
    }

    private func synced() {
        let now = Date()
        UserDefaults.standard.set(NSNumber(value: Int64(now.timeIntervalSince1970 * 1000)), forKey: defaultsPrefix + "syncedAt")
        onSynced?(now)
    }

    /// The hub revision this iPhone has seen. Kept once the shared records that came with it are on disk, so closing
    /// Songless in between loses nothing: they are fetched again.
    private var revision: Int64 {
        get { seen ?? (UserDefaults.standard.object(forKey: defaultsPrefix + "revision") as? NSNumber)?.int64Value ?? 0 }
        set {
            seen = newValue
            // Started over and not sent again yet: the old one stays, so the next start finds out once more.
            guard restart == nil else { return }
            shared.whenSaved { [weak self] in
                guard let self, self.restart == nil else { return }
                UserDefaults.standard.set(NSNumber(value: newValue), forKey: self.defaultsPrefix + "revision")
                if self.readsOwn { UserDefaults.standard.set(NSNumber(value: newValue), forKey: self.defaultsPrefix + "own.readTo") }
                self.keepPlaces()
            }
        }
    }
    /// `revision` as this run knows it.
    private var seen: Int64?
    /// The hub's library, as it said last. Kept like `revision`.
    private var library: String? {
        get { seenLibrary ?? UserDefaults.standard.string(forKey: defaultsPrefix + "library") }
        set {
            seenLibrary = newValue
            if restart == nil { UserDefaults.standard.set(newValue, forKey: defaultsPrefix + "library") }
        }
    }
    private var seenLibrary: String?
    /// The hub's library was started again: what came from it since, until the catch-up is through (`caughtUp`).
    private var restart: HubRestart?

    /// Everything up to `revision` was read by a version that knows songs from the listener's own files. Else one from before
    /// read in between and left them out (`OwnPlaylists.readFrom`): everything is read once more before playlists are sent.
    /// Kept beside `revision` as the same number, like the transitions' places.
    private var readsOwn = true

    /// Whether this iPhone's transitions from the hub came whole, with their places and the next song's tempo (a version from
    /// before took them without).
    private var places = PlacesCatchUp(isKnown: false)

    /// What was added to a transition, the latest last: whoever knows it knows the ones before.
    private static let transitionStages = ["transitionPlaces", "transitionTempo"]

    /// Kept beside `revision`, as the same number: a version from before moves only that one on (`PlacesCatchUp.init(kept:seen:)`).
    private func keepPlaces() {
        guard places.isKnown else { return }
        let revision = UserDefaults.standard.object(forKey: defaultsPrefix + "revision")
        for stage in Self.transitionStages { UserDefaults.standard.set(revision, forKey: defaultsPrefix + stage) }
    }

    /// The version (seconds) of each playlist the hub has from here or sent here: a playlist newer than that is sent.
    private var known: [String: Int64] {
        get { (UserDefaults.standard.dictionary(forKey: defaultsPrefix + "mixes") as? [String: NSNumber])?.mapValues(\.int64Value) ?? [:] }
        set { UserDefaults.standard.set(newValue.mapValues { NSNumber(value: $0) }, forKey: defaultsPrefix + "mixes") }
    }

    /// The time (unix ms) of each transition the hub has from here or sent here, by record id: a newer one is sent.
    private var knownTransitions: [String: Int64] {
        get { (UserDefaults.standard.dictionary(forKey: defaultsPrefix + "transitions") as? [String: NSNumber])?.mapValues(\.int64Value) ?? [:] }
        set { UserDefaults.standard.set(newValue.mapValues { NSNumber(value: $0) }, forKey: defaultsPrefix + "transitions") }
    }

    // MARK: Connecting

    /// After every welcome from a hub that keeps a library.
    func connected(_ client: HubClient) {
        guard isSharing, client.hasLibrary else { return }
        guard !catchingUp else {
            catchUpAgain = true
            return
        }
        catchingUp = true
        isCaughtUp = false
        // Never synced with this hub: its library counts as started again (`HubRestart.begins`).
        if restart == nil, HubRestart.begins(revision: revision, library: library) { restart = HubRestart() }
        sharedWaits = shared.adopt(hub: hubID, seen: revision)
        Task {
            do {
                var since = readsOwn ? revision : 0, everything = !readsOwn
                if everything { diag("hub", "library: reading it once more for songs from the listener's files") }
                while true {
                    let page = try await client.librarySync(since: since)
                    let other = page.library != nil && library != nil && page.library != library
                    if other || page.revision < since {
                        shared.hubStartedOver()
                        restart = HubRestart()
                        memory.parts = [:]
                        // `library` says the new one from here on: a catch-up that breaks off must begin at its start again.
                        if other { revision = 0 }
                    }
                    library = page.library ?? library
                    // This page left out what is older in the new library.
                    if other, page.revision >= since, since > 0 {
                        since = 0
                        continue
                    }
                    apply(page.records, me: client.deviceId)
                    places.read(since: since, upTo: page.revision)
                    since = page.revision
                    // While everything is fetched once more, what was seen before stays seen.
                    if everything, page.more != true { readsOwn = true }
                    if !everything || page.more != true { revision = since }
                    if page.more == true { continue }
                    // A large playlist came without all of its parts (they were seen before Songless was closed, their
                    // playlist only now), or the transitions came without their places or tempo: everything once more, then it is whole.
                    let missesPlaces = transitions != nil && places.needsEverything(seen: revision)
                    guard !inbox.incomplete.isEmpty || missesPlaces, !everything else { break }
                    if missesPlaces { diag("hub", "library: reading it once more for the places and tempos of transitions") }
                    everything = true
                    since = 0
                }
                if !inbox.incomplete.isEmpty {
                    diag("hub", "library: \(inbox.incomplete.count) playlist(s) without all of their parts")
                    inbox.giveUp()
                }
                caughtUp()
                isCaughtUp = true
                try await push(client)
            } catch {
                diag("hub", "library sync: \(error.localizedDescription)")
            }
            catchingUp = false
            if catchUpAgain {
                catchUpAgain = false
                if client.connectionState == .connected { return connected(client) }
            }
            if sharedWaits { await readShared(client) }
        }
    }

    /// Everything the hub has is here. After its library was started again, the playlists, plays and transitions that
    /// didn't come from it are sent once more; it drops what it has already, so nothing is there twice.
    private func caughtUp() {
        if transitions != nil, places.caughtUp() { shared.whenSaved { [weak self] in self?.keepPlaces() } }
        guard let restart else { return }
        diag("hub", "library: the hub started over; sending what it doesn't have")
        let before = memory
        let mixes = restart.stillKnown(known, in: HubMixRecords.collection, unit: 1000)
        memory.bases = memory.bases.filter { mixes[$0.key] == known[$0.key] }
        known = mixes
        saveMemory(since: before)
        knownTransitions = restart.stillKnown(knownTransitions, in: TransitionLedger.collection)
        // The plays couldn't be written: `restart` stays, and with it the revision and library kept from before, so the next
        // connection or start finds out once more.
        guard model?.playLog.hubStartedOver(has: { restart.time("play", id: $0).map { $0 / 1000 } }) == true else { return }
        self.restart = nil
        library = seenLibrary
        revision = seen ?? 0
    }

    /// Another device changed something.
    func changed(_ change: HubLibraryChanged, _ client: HubClient) {
        // Not shared: the revision stays, so turning sharing on later catches up from here.
        guard isSharing else { return }
        apply(change.records, me: client.deviceId)
        // While catching up the pages before it may still be missing: the catch-up moves the revision on.
        guard !catchingUp else { return }
        revision = max(revision, change.revision)
        if !inbox.incomplete.isEmpty { connected(client) }
    }

    /// The hub is reached over the local network (not from elsewhere, not over a mobile connection).
    func reachesAtHome(_ client: HubClient) -> Bool {
        client.isOwnNetwork && model?.downloads.isExpensive == false
    }

    /// A playlist, a play or a transition changed here: sent a moment later (changes in a row go together).
    func localChange(_ client: HubClient?) {
        guard isSharing, let client, client.hasLibrary, client.connectionState == .connected else { return }
        pushTask?.cancel()
        pushDue = true
        pushTask = Task { [weak self] in
            defer { if !Task.isCancelled { self?.pushDue = false } }
            // The catch-up sends what changed here when it's done; after it, in case this came too late for that.
            repeat { try? await Task.sleep(for: .seconds(1.5)) } while !Task.isCancelled && self?.catchingUp == true
            guard !Task.isCancelled, let self, self.isSharing, client.connectionState == .connected else { return }
            do { try await self.push(client) } catch { diag("hub", "library send: \(error.localizedDescription)") }
        }
    }

    /// A catch-up or a send runs, or is about to. Measurements don't count: they go a few at a time, at home.
    var isSyncing: Bool { catchingUp || sharedWaits || pushing || pushDue }

    /// Something changed here that the hub hasn't got.
    var hasUnsent: Bool {
        guard isSharing, let model else { return false }
        let known = self.known, log = model.playLog
        return model.mixes.mixes.contains { $0.version > known[$0.id.uuidString] ?? 0 }
            || model.mixes.removed.contains { id, date in model.mixes.mix(id) == nil && Int64(date.timeIntervalSince1970) > known[id.uuidString] ?? 0 }
            || log.removals.unsyncedClear != nil || !log.removals.unsynced.isEmpty || !log.unsynced.isEmpty
            || (try? transitions?.pending(known: knownTransitions).isEmpty) == false
            || shared.hasUnsent
    }

    // MARK: Records

    /// - Parameter me: this iPhone's id on the hub; its own records come back in a catch-up.
    private func apply(_ records: [HubLibraryRecord], me: String) {
        guard let model else { return }
        var plays: [PlayLog.Play] = []
        var removedPlays: [(id: String, at: Int64)] = []
        var clearedBefore: Int64?
        var transitionRecords: [HubLibraryRecord] = []
        var knownTransitions = self.knownTransitions
        let before = memory
        for record in records {
            if restart != nil {
                restart?.took(record.collection, id: record.collection == HubMixRecords.collection ? record.id.uppercased() : record.id,
                              at: record.updatedAt)
            }
            switch record.collection {
            case HubMixRecords.partCollection:
                if let (mix, key) = HubMixRecords.part(record) {
                    memory.parts[mix, default: HubMixParts()].take(key, deleted: record.isDeleted)
                    if memory.parts[mix]?.isEmpty == true { memory.parts[mix] = nil }
                }
                inbox.take(part: record)
            case HubMixRecords.collection:
                applyMix(record, own: record.deviceId == me)
            case "play":
                let version = record.updatedAt / 1000
                if record.isDeleted {
                    removedPlays.append((record.id, version))
                } else if record.id == SharedPlaysCleared.id {
                    guard let marker = try? record.data?.decode(SharedPlaysCleared.self) else { continue }
                    clearedBefore = max(clearedBefore ?? 0, marker.before / 1000)
                } else if let data = record.data, let shared = try? data.decode(SharedPlay.self), let track = Track(hub: shared.track) {
                    var play = PlayLog.Play(track: track, at: Date(timeIntervalSince1970: TimeInterval(shared.at) / 1000),
                                            seconds: shared.seconds, synced: true)
                    // Newer than the play itself: put back after it had been removed.
                    if version > play.second { play.restored = Date(timeIntervalSince1970: TimeInterval(version)) }
                    plays.append(play)
                }
            case TransitionLedger.collection:
                guard transitions != nil else { continue }
                transitionRecords.append(record)
                knownTransitions[record.id] = max(knownTransitions[record.id] ?? 0, record.updatedAt)
            default:
                continue  // in `shared`, or a kind this version doesn't know
            }
        }
        shared.apply(records)
        saveMemory(since: before)
        if !removedPlays.isEmpty || clearedBefore != nil { model.playLog.applyRemote(removed: removedPlays, clearedBefore: clearedBefore) }
        if !plays.isEmpty { model.playLog.mergeRemote(plays) }
        if let transitions, !transitionRecords.isEmpty {
            transitions.apply(transitionRecords)
            self.knownTransitions = knownTransitions
        }
    }

    private func applyMix(_ record: HubLibraryRecord, own: Bool) {
        guard let store = model?.mixes, let id = UUID(uuidString: record.id) else { return }
        let key = id.uuidString, version = record.updatedAt / 1000, known = self.known[key] ?? 0
        if record.isDeleted {
            store.removeRemote(id, at: Date(timeIntervalSince1970: TimeInterval(version)))
            inbox.forget(record.id)
            hubHas(key, version, nil)
            return
        }
        switch inbox.take(mix: record) {
        case .waiting:
            return
        case .unreadable:
            hubHas(key, version, nil)
        case .mix(let shared):
            let local = store.mix(id)
            var mix = Mix(id: id, shared)
            let parts = memory.parts[key] ?? HubMixParts()
            let unseen = MixMerge.unseen(by: mix, madeFrom: shared.base, coverApart: shared.coverApart == true,
                                         songParts: parts.songs, coverPart: parts.cover)
            // Too large to come along: the cover here stays.
            if shared.coverApart == true { mix.cover = local?.cover }
            let common = memory.bases[key].flatMap { $0.version == known ? $0 : nil }
            if store.takeRemote(mix, gone: shared.gone ?? [], madeFrom: shared.base.map { $0 / 1000 }, own: own, known: known, common: common, unseen: unseen) {
                diag("hub", unseen == .nothing ? "library: merged a playlist changed on two devices"
                    : "library: merged a playlist changed by a version of Songless that doesn't get all of it")
            }
            hubHas(key, version, MixSnapshot(mix))
        }
    }

    /// The hub has this version of a playlist (from here or from another device). Not a copy from before a put: while it
    /// waited, `apply` may have kept a later one, and that stays.
    private func hubHas(_ id: String, _ version: Int64, _ snapshot: MixSnapshot?) {
        guard version >= known[id] ?? 0 else { return }
        known[id] = version
        memory.bases[id] = snapshot
    }

    /// Sends the playlists changed or deleted here since the hub last had them, the plays it hasn't got, the ones taken
    /// out of the statistics and the transitions changed or reset here. One at a time.
    func push(_ client: HubClient) async throws {
        guard !pushing else {
            pushAgain = true
            return
        }
        pushing = true
        defer { pushing = false }
        repeat {
            pushAgain = false
            // Whatever goes wrong with the playlists, the plays and transitions still go.
            var failure: (any Error)?
            do { try await pushMixes(client) } catch { failure = error }
            do { try await pushPlays(client) } catch { failure = failure ?? error }
            do { try await pushTransitions(client) } catch { failure = failure ?? error }
            if !sharedWaits {
                do { try await pushShared(client) } catch { failure = failure ?? error }
            }
            if let failure { throw failure }
        } while pushAgain
        if isCaughtUp, !sharedWaits, restart == nil { synced() }
        sendBulkLater(client)
    }

    private func pushMixes(_ client: HubClient) async throws {
        // Not before everything was read once: the hub's versions may have own songs that a version from before left out here.
        guard let model, readsOwn else { return }
        let known = self.known
        model.mixes.correctDates(known: known, hubNow: client.hubNow() / 1000)
        var leftOut: [String] = []
        var records: [HubLibraryRecord] = []
        var sent: [String: MixSnapshot] = [:]
        for mix in model.mixes.mixes {
            let id = mix.id.uuidString
            guard mix.version > (known[id] ?? 0), !inbox.incomplete.contains(id) else { continue }
            switch try HubMixRecords.pack(HubSharedMix(mix, base: known[id], gone: model.mixes.gone(from: mix)), id: id, had: memory.parts[id] ?? HubMixParts()) {
            case .tooLarge:
                leftOut.append(mix.title)
            case .records(let some):
                records += some
                sent[id] = MixSnapshot(mix)
            }
        }
        onLeftOut?(leftOut)
        if !leftOut.isEmpty { diag("hub", "library: \(leftOut.count) playlist(s) too large to share") }
        // A playlist that is here isn't removed, whatever an old removal says.
        for (id, date) in model.mixes.removed where model.mixes.mix(id) == nil {
            let version = Int64(date.timeIntervalSince1970)
            guard version > (known[id.uuidString] ?? 0) else { continue }
            records += HubMixRecords.removal(id: id.uuidString, at: version * 1000, had: memory.parts[id.uuidString] ?? HubMixParts())
        }
        // At most 20 playlists and about 700 KB a message (one holds 1 MiB; covers make playlists big).
        try await put(records, limit: 20, client) { batch in
            let before = self.memory
            for record in batch {
                if let (mix, key) = HubMixRecords.part(record) {
                    self.memory.parts[mix, default: HubMixParts()].take(key, deleted: record.isDeleted)
                    if self.memory.parts[mix]?.isEmpty == true { self.memory.parts[mix] = nil }
                } else {
                    self.hubHas(record.id, record.updatedAt / 1000, record.isDeleted ? nil : sent[record.id])
                }
            }
            self.saveMemory(since: before)
        }
        if !records.isEmpty { diag("hub", "library: sent \(records.filter { $0.collection == HubMixRecords.collection }.count) playlist change(s)") }
    }

    private func pushPlays(_ client: HubClient) async throws {
        guard let log = model?.playLog else { return }
        if let before = log.removals.unsyncedClear {
            try await client.libraryPut([HubLibraryRecord(collection: "play", id: SharedPlaysCleared.id, updatedAt: before * 1000,
                                                          data: try HubJSON.from(SharedPlaysCleared(before: before * 1000)))])
            log.markSynced(removals: [], clear: before)
        }
        for batch in log.removals.unsynced.pieces(of: 400) {
            try await client.libraryPut(batch.map {
                HubLibraryRecord(collection: "play", id: $0.id, updatedAt: $0.removed * 1000, deleted: true, data: nil)
            })
            log.markSynced(removals: batch, clear: nil)
        }
        let plays = log.unsynced
        for batch in plays.pieces(of: 400) {
            let records = try batch.map { play in
                HubLibraryRecord(collection: "play", id: play.id, updatedAt: play.version * 1000, data: try HubJSON.from(SharedPlay(play)))
            }
            try await client.libraryPut(records)
            log.markSynced(Set(batch.map(\.id)))
        }
        if !plays.isEmpty { diag("hub", "library: sent \(plays.count) play(s)") }
    }

    private func pushTransitions(_ client: HubClient) async throws {
        guard let transitions else { return }
        let pending = try transitions.pending(known: knownTransitions)
        // At most 400 a message and about 700 KB (drawn curves make transitions bigger).
        try await put(pending, limit: 400, client) { self.hubHasTransitions($0) }
        // Only what the ledger still keeps: a forgotten removal needs no time.
        knownTransitions = knownTransitions.filter { transitions.tracks($0.key) }
        if !pending.isEmpty { diag("hub", "library: sent \(pending.count) transition change(s)") }
    }

    /// Sends records in order, in messages of at most `limit` records and about 700 KB; `done` after each. One the hub
    /// refuses is left out and the rest go on; of what a full library doesn't take, the removals still go (`HubLibraryPut`).
    private func put(_ records: [HubLibraryRecord], limit: Int, _ client: HubClient, done: ([HubLibraryRecord]) -> Void) async throws {
        var batches: [[HubLibraryRecord]] = []
        var bytes = 0
        for record in records {
            let size = (try? JSONEncoder().encode(record).count) ?? 0
            if batches.isEmpty || batches[batches.count - 1].count >= limit || bytes + size > 700_000 {
                batches.append([])
                bytes = 0
            }
            batches[batches.count - 1].append(record)
            bytes += size
        }
        var isFull = false
        for batch in batches {
            if try await HubLibraryPut.send(batch, put: { try await self.putOnce($0, client) }, taken: done) { isFull = true }
        }
        // Not everything is there: that isn't synced.
        if isFull { throw HubError(HubErrorCode.libraryFull) }
    }

    /// One `library.put`. Throws when it didn't get there.
    func putOnce(_ records: [HubLibraryRecord], _ client: HubClient) async throws -> HubLibraryPut.Answer {
        do {
            try await client.libraryPut(records)
            return .taken
        } catch let error as HubError where error.code == HubErrorCode.badRequest || error.code == HubErrorCode.libraryFull {
            diag("hub", "library: the hub refused \(records.count) record(s): \(error.message ?? "")")
            return error.code == HubErrorCode.libraryFull ? .full : .refused
        }
    }

    /// Transitions the hub took: their times join what it is known to have now. Not a copy from before the put: while it
    /// waited, `apply` may have kept later times of the hub's own, and those stay.
    private func hubHasTransitions(_ sent: [HubLibraryRecord]) {
        var current = knownTransitions
        for record in sent { current[record.id] = max(current[record.id] ?? 0, record.updatedAt) }
        knownTransitions = current
    }
}

// MARK: - Playlists and plays as the hub carries them

extension HubSharedMix {
    /// - Parameters:
    ///   - base: the version (Unix seconds) this iPhone and the hub last had in common.
    ///   - gone: the own songs a listener took out of it (`MixStore.gone`).
    init(_ mix: Mix, base: Int64?, gone: [String]? = nil) {
        self.init(title: mix.title, tracks: mix.tracks.map(HubTrack.init), created: Int64(mix.created.timeIntervalSince1970 * 1000),
                  updated: mix.version * 1000, about: mix.about, cover: mix.cover,
                  pinned: mix.pinned.map { Int64($0.timeIntervalSince1970 * 1000) }, base: base.map { $0 * 1000 }, gone: gone)
    }
}

extension Mix {
    init(id: UUID, _ shared: HubSharedMix) {
        self.init(id: id, title: shared.title, tracks: shared.tracks.compactMap(Track.init(hub:)),
                  created: Date(timeIntervalSince1970: TimeInterval(shared.created) / 1000))
        updated = Date(timeIntervalSince1970: TimeInterval(shared.updated / 1000))
        about = shared.about
        cover = shared.cover
        pinned = shared.pinned.map { Date(timeIntervalSince1970: TimeInterval($0) / 1000) }
    }
}

/// Every play up to then was taken out of the statistics (Clear › History and Statistics): a `play` record of its own.
private struct SharedPlaysCleared: Codable {
    static let id = PlayRemovals.clearedID
    /// Unix ms.
    var before: Int64
}

private struct SharedPlay: Codable {
    var track: HubTrack
    /// Unix ms.
    var at: Int64
    var seconds: Double

    init(_ play: PlayLog.Play) {
        track = HubTrack(play.track)
        at = Int64(play.at.timeIntervalSince1970) * 1000
        seconds = play.seconds
    }
}

private extension Array {
    func pieces(of size: Int) -> [[Element]] {
        stride(from: 0, to: count, by: size).map { Array(self[$0..<Swift.min($0 + size, count)]) }
    }
}
