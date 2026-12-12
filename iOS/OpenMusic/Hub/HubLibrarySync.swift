import Foundation
import OpenMusicCore
import SonglessHubKit

/// Keeps the Songless playlists, the plays (for Stats and Recap) and Flow's transitions (`HubTransitions`) the same on
/// every device paired with the hub: on connecting it takes what changed elsewhere, then sends what changed here; while
/// connected, changes go both ways as they happen. The newest change of a playlist or transition wins; plays only add
/// up.
///
/// Only while the listener shares the library with this hub (`isSharing`): a new pairing asks, and nothing goes either
/// way until the listener turns it on, so a hub paired by mistake never gets the playlists or can delete them.
@MainActor
final class HubLibrarySync {
    private weak var model: AppModel?
    private let transitions: HubTransitions?
    private let hubID: String
    private var pushTask: Task<Void, Never>?
    private var catchingUp = false

    init(model: AppModel, hubID: String, transitions: HubTransitions?) {
        self.model = model
        self.transitions = transitions
        self.hubID = hubID
        // mixes.json or play-log.json was damaged at launch: forget what the hub was known to have, so the catch-up
        // fetches everything again and the hub fills in what this iPhone lost (the newest version still wins). Once.
        if model.libraryStartOver {
            model.libraryStartOver = false
            UserDefaults.standard.removeObject(forKey: defaultsPrefix + "revision")
            UserDefaults.standard.removeObject(forKey: defaultsPrefix + "mixes")
            UserDefaults.standard.removeObject(forKey: defaultsPrefix + "transitions")
        }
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

    /// The hub revision this iPhone has seen.
    private var revision: Int64 {
        get { (UserDefaults.standard.object(forKey: defaultsPrefix + "revision") as? NSNumber)?.int64Value ?? 0 }
        set { UserDefaults.standard.set(NSNumber(value: newValue), forKey: defaultsPrefix + "revision") }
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
        guard isSharing, client.hasLibrary, !catchingUp else { return }
        catchingUp = true
        Task {
            defer { catchingUp = false }
            do {
                var since = revision
                while true {
                    let page = try await client.librarySync(since: since)
                    apply(page.records)
                    since = page.revision
                    revision = since
                    guard page.more == true else { break }
                }
                try await push(client)
            } catch {
                diag("hub", "library sync: \(error.localizedDescription)")
            }
        }
    }

    /// Another device changed something.
    func changed(_ change: HubLibraryChanged) {
        // Not shared: the revision stays, so turning sharing on later catches up from here.
        guard isSharing else { return }
        apply(change.records)
        revision = max(revision, change.revision)
    }

    /// A playlist, a play or a transition changed here: sent a moment later (changes in a row go together).
    func localChange(_ client: HubClient?) {
        guard isSharing, let client, client.hasLibrary, client.connectionState == .connected else { return }
        pushTask?.cancel()
        pushTask = Task { [weak self] in
            try? await Task.sleep(for: .seconds(1.5))
            guard !Task.isCancelled, let self, !self.catchingUp, self.isSharing else { return }
            do { try await self.push(client) } catch { diag("hub", "library send: \(error.localizedDescription)") }
        }
    }

    // MARK: Records

    private func apply(_ records: [HubLibraryRecord]) {
        guard let model else { return }
        var plays: [PlayLog.Play] = []
        var transitionRecords: [HubLibraryRecord] = []
        var known = self.known
        var knownTransitions = self.knownTransitions
        for record in records {
            switch record.collection {
            case "mix":
                guard let id = UUID(uuidString: record.id) else { continue }
                let at = Date(timeIntervalSince1970: TimeInterval(record.updatedAt) / 1000)
                if record.isDeleted {
                    model.mixes.removeRemote(id, at: at)
                } else if let data = record.data, let shared = try? data.decode(SharedMix.self) {
                    model.mixes.applyRemote(shared.mix(id: id))
                }
                known[record.id] = max(known[record.id] ?? 0, record.updatedAt / 1000)
            case "play":
                guard !record.isDeleted, let data = record.data, let shared = try? data.decode(SharedPlay.self),
                      let track = Track(hub: shared.track) else { continue }
                plays.append(PlayLog.Play(track: track, at: Date(timeIntervalSince1970: TimeInterval(shared.at) / 1000),
                                          seconds: shared.seconds, synced: true))
            case TransitionLedger.collection:
                guard transitions != nil else { continue }
                transitionRecords.append(record)
                knownTransitions[record.id] = max(knownTransitions[record.id] ?? 0, record.updatedAt)
            default:
                continue  // a kind this version doesn't know
            }
        }
        self.known = known
        if !plays.isEmpty { model.playLog.mergeRemote(plays) }
        if let transitions, !transitionRecords.isEmpty {
            transitions.apply(transitionRecords)
            self.knownTransitions = knownTransitions
        }
    }

    /// Sends the playlists changed or deleted here since the hub last had them, the plays it hasn't got and the
    /// transitions changed or reset here.
    private func push(_ client: HubClient) async throws {
        guard let model else { return }
        var known = self.known
        var records: [HubLibraryRecord] = []
        for mix in model.mixes.mixes {
            let version = Int64(mix.updated.timeIntervalSince1970)
            guard version > (known[mix.id.uuidString] ?? 0) else { continue }
            records.append(HubLibraryRecord(collection: "mix", id: mix.id.uuidString, updatedAt: version * 1000,
                                            data: try HubJSON.from(SharedMix(mix))))
            known[mix.id.uuidString] = version
        }
        for (id, date) in model.mixes.removed {
            let version = Int64(date.timeIntervalSince1970)
            guard version > (known[id.uuidString] ?? 0) else { continue }
            records.append(HubLibraryRecord(collection: "mix", id: id.uuidString, updatedAt: version * 1000, deleted: true, data: nil))
            known[id.uuidString] = version
        }
        // At most 20 playlists and about 700 KB a message (one holds 1 MiB; covers make playlists big).
        var batch: [HubLibraryRecord] = []
        var bytes = 0
        for record in records {
            let size = (try? JSONEncoder().encode(record).count) ?? 0
            if !batch.isEmpty, batch.count >= 20 || bytes + size > 700_000 {
                try await client.libraryPut(batch)
                batch = []
                bytes = 0
            }
            batch.append(record)
            bytes += size
        }
        if !batch.isEmpty { try await client.libraryPut(batch) }
        self.known = known

        let plays = model.playLog.unsynced
        for batch in plays.pieces(of: 400) {
            let records = try batch.map { play in
                HubLibraryRecord(collection: "play", id: play.id, updatedAt: Int64(play.at.timeIntervalSince1970) * 1000,
                                 data: try HubJSON.from(SharedPlay(play)))
            }
            try await client.libraryPut(records)
            model.playLog.markSynced(Set(batch.map(\.id)))
        }
        var transitionCount = 0
        if let transitions {
            let pending = try transitions.pending(known: knownTransitions)
            // At most 400 a message and about 700 KB (drawn curves make transitions bigger).
            var batch: [HubLibraryRecord] = []
            var bytes = 0
            for record in pending {
                let size = (try? JSONEncoder().encode(record).count) ?? 0
                if !batch.isEmpty, batch.count >= 400 || bytes + size > 700_000 {
                    try await client.libraryPut(batch)
                    hubHasTransitions(batch)
                    batch = []
                    bytes = 0
                }
                batch.append(record)
                bytes += size
            }
            if !batch.isEmpty {
                try await client.libraryPut(batch)
                hubHasTransitions(batch)
            }
            // Only what the ledger still keeps: a forgotten removal needs no time.
            knownTransitions = knownTransitions.filter { transitions.tracks($0.key) }
            transitionCount = pending.count
        }
        if !records.isEmpty || !plays.isEmpty || transitionCount > 0 {
            diag("hub", "library: sent \(records.count) playlist change(s), \(plays.count) play(s) and \(transitionCount) transition change(s)")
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

/// A Songless playlist as the hub carries it (the same shape the PC reads).
private struct SharedMix: Codable {
    var title: String
    var tracks: [HubTrack]
    /// Unix ms.
    var created: Int64
    var updated: Int64
    /// Description, cover (base64 JPEG) and when it was pinned (unix ms); left out when unset.
    var about: String?
    var cover: Data?
    var pinned: Int64?

    init(_ mix: Mix) {
        title = mix.title
        tracks = mix.tracks.map(HubTrack.init)
        created = Int64(mix.created.timeIntervalSince1970 * 1000)
        updated = Int64(mix.updated.timeIntervalSince1970) * 1000
        about = mix.about
        cover = mix.cover
        pinned = mix.pinned.map { Int64($0.timeIntervalSince1970 * 1000) }
    }

    func mix(id: UUID) -> Mix {
        var mix = Mix(id: id, title: title, tracks: tracks.compactMap(Track.init(hub:)),
                      created: Date(timeIntervalSince1970: TimeInterval(created) / 1000))
        mix.updated = Date(timeIntervalSince1970: TimeInterval(updated) / 1000)
        mix.about = about
        mix.cover = cover
        mix.pinned = pinned.map { Date(timeIntervalSince1970: TimeInterval($0) / 1000) }
        return mix
    }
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
