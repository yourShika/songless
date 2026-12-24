import Foundation
import Observation
import OpenMusicCore
import SonglessHubKit

/// Flow's transitions (picked for a song, made in the editor for a pair) on the Songless Hub, collection `transition`
/// (hub/PROTOCOL.md 7a): this iPhone's `TransitionLedger`, kept in UserDefaults. It watches PlaybackSettings from launch
/// on, paired or not, so it knows when each transition changed and which were reset; `HubLibrarySync` sends what a hub
/// hasn't got and hands it the other devices' records. The PC's twin is `TransitionLedger` in
/// windows/src/OpenMusic.Core/Library/TransitionSync.cs.
@MainActor
final class HubTransitions {
    private let settings: PlaybackSettings
    private var ledger: TransitionLedger
    private var watching = false
    /// A transition changed or was reset here (to send).
    var onLocalChange: (() -> Void)?

    private enum Key {
        static let changes = "hub.transitions.changes"
        static let removals = "hub.transitions.removals"
    }

    init(settings: PlaybackSettings) {
        self.settings = settings
        ledger = TransitionLedger(changes: Self.times(Key.changes), removals: Self.times(Key.removals))
    }

    /// At launch: the first look (transitions saved before the ledger get its oldest time), then every change.
    func start() {
        guard !watching else { return }
        watching = true
        look()
        watch()
    }

    private func watch() {
        withObservationTracking {
            _ = settings.transitions
            _ = settings.pairTransitions
        } onChange: { [weak self] in
            Task { @MainActor [weak self] in
                guard let self else { return }
                self.look()
                self.watch()
            }
        }
    }

    /// Compares the transitions with what the ledger saw last: what changed here gets a time (or a removal).
    private func look() {
        let before = ledger
        let send = ledger.observe(songs: settings.transitions, pairs: settings.pairTransitions, now: Self.now)
        save(since: before)
        if send { onLocalChange?() }
    }

    /// The pair played where its moves by beats put it, and keeps those places from now on (`TransitionChoice.withPlaces`).
    /// `old`: what it was planned with; changed since, it stays as it is.
    func settle(_ choice: TransitionChoice, from a: String, to b: String, was old: TransitionChoice) {
        look()
        guard settings.transition(from: a, to: b) == old else { return }
        let before = ledger, key = PlaybackSettings.pairKey(a, b)
        guard ledger.settle(pair: key, choice) else { return }
        save(since: before)
        settings.setTransitions(songs: [:], pairs: [key: choice])
        onLocalChange?()
    }

    // MARK: Records

    /// Whether the ledger still knows this record id (what a hub was known to have is kept only for these).
    func tracks(_ id: String) -> Bool { ledger.tracks(id) }

    /// Another device's records (`transition` ones; the rest are skipped): the newer ones set or reset transitions here
    /// without counting as changes made here.
    func apply(_ records: [HubLibraryRecord]) {
        // A change here not looked at yet is stamped first, so a record can't take its place unseen.
        look()
        let before = ledger
        var songs: [String: TransitionChoice?] = [:]
        var pairs: [String: TransitionChoice?] = [:]
        for record in records where record.collection == TransitionLedger.collection {
            let choice: TransitionChoice? = record.isDeleted ? nil : record.data.flatMap { try? $0.decode(TransitionChoice.self) }
            guard let outcome = ledger.receive(id: record.id, updatedAt: record.updatedAt, deleted: record.isDeleted, choice: choice)
            else { continue }
            switch outcome.kind {
            case .song: songs[outcome.key] = .some(outcome.choice)
            case .pair: pairs[outcome.key] = .some(outcome.choice)
            }
        }
        save(since: before)
        // One came back without its places: it is sent once more, whole (`TransitionLedger.receive`).
        let send = records.contains { (ledger.changes[$0.id] ?? 0) > $0.updatedAt && ledger.changes[$0.id] != before.changes[$0.id] }
        defer { if send { onLocalChange?() } }
        guard !songs.isEmpty || !pairs.isEmpty else { return }
        settings.setTransitions(songs: songs, pairs: pairs)
        // What the caps pushed out only loses its time here.
        look()
    }

    /// The transitions changed or reset here since the hub had them (`known`: the time of each one it has).
    func pending(known: [String: Int64]) throws -> [HubLibraryRecord] {
        try ledger.pending(known: known, songs: settings.transitions, pairs: settings.pairTransitions).map { record throws -> HubLibraryRecord in
            if let choice = record.choice {
                return HubLibraryRecord(collection: TransitionLedger.collection, id: record.id, updatedAt: record.updatedAt,
                                        data: try HubJSON.from(choice))
            }
            return HubLibraryRecord(collection: TransitionLedger.collection, id: record.id, updatedAt: record.updatedAt,
                                    deleted: true, data: nil)
        }
    }

    // MARK: Saved

    private func save(since before: TransitionLedger) {
        let defaults = UserDefaults.standard
        if ledger.changes != before.changes {
            defaults.set(ledger.changes.mapValues { NSNumber(value: $0) }, forKey: Key.changes)
        }
        if ledger.removals != before.removals {
            defaults.set(ledger.removals.mapValues { NSNumber(value: $0) }, forKey: Key.removals)
        }
    }

    private static func times(_ key: String) -> [String: Int64] {
        (UserDefaults.standard.dictionary(forKey: key) as? [String: NSNumber])?.mapValues(\.int64Value) ?? [:]
    }

    private static var now: Int64 { Int64((Date().timeIntervalSince1970 * 1000).rounded()) }
}
