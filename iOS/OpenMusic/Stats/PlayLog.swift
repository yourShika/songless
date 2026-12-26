import Foundation
import Observation
import OpenMusicCore

/// Every play, kept for statistics and the yearly Recap: what Songless played from any service, and what Spotify
/// played on its own (its recently played, merged in). History keeps only the last 100 songs; this keeps them all.
/// Plays taken out on purpose stay out (`PlayRemovals`, in play-log-removed.json beside play-log.json), and the hub
/// takes them out on the other devices.
@MainActor
@Observable
final class PlayLog {
    /// One play (SonglessLogic, so it can be tested on Linux).
    typealias Play = PlayRecord

    /// After plays were added or taken out here (the hub sends that on).
    @ObservationIgnored var onChange: (@MainActor () -> Void)?

    private(set) var plays: [Play] = []
    @ObservationIgnored private let file: URL?
    @ObservationIgnored private var saveTask: Task<Void, Never>?
    /// Held while play-log.json is written: a save under way never lands on a newer one (`saveNow`).
    @ObservationIgnored private let writing = NSLock()
    /// What went wrong reading play-log.json at launch (damaged and set aside, partly read, taken from the .bak), for
    /// the notice. Nil when it read fine or there was none.
    @ObservationIgnored private(set) var loadProblem: SafeJSONFile.Problem? = nil
    /// Plays were taken out on purpose: the next write also replaces play-log.json.bak, so a damaged file later can't
    /// bring them back from there. Cleared once such a write is done.
    @ObservationIgnored private var backUpNextSave = false
    /// Plays taken out on purpose, here or on another device.
    @ObservationIgnored private(set) var removals = PlayRemovals()
    /// play-log-removed.json couldn't be opened at launch: it is left as it is until the next one.
    @ObservationIgnored private var removalsBlocked = false

    init(file: URL? = PlayLog.defaultURL) {
        self.file = file
        guard let file else { return }
        let out = SafeJSONFile.read(Self.removalsURL(for: file)) { data in (try JSONDecoder().decode(PlayRemovals.self, from: data), 0) }
        removals = out.value ?? PlayRemovals()
        removalsBlocked = out.problem?.savesBlocked == true
        // A play that can't be read is left out and the rest kept; a damaged file is set aside and the last good
        // version (play-log.json.bak) read instead. Nothing is written over unseen (SafeJSONFile).
        let read = SafeJSONFile.read(file) { data in try PlayLog.decode(data) }
        if let saved = read.value { plays = saved.sorted { $0.at < $1.at } }
        loadProblem = read.problem
        // Partly read: what was read is written back at once (the file as it was is kept aside), so the next launch reads
        // a clean file instead of copying it aside and telling again.
        if let problem = read.problem, problem.partlyRead, !problem.savesBlocked, let data = try? JSONEncoder().encode(plays) {
            try? SafeJSONFile.write(data, to: file)
        }
        // An older version was here in between and left the plays of own files out: they come back from the log it put aside.
        let copies = SafeJSONFile.unreadCopies(of: file)
        if !copies.isEmpty, loadProblem?.savesBlocked != true {
            var isWritten = true
            for copy in copies {
                guard let data = try? Data(contentsOf: copy), let old = try? PlayLog.decode(data).value,
                      let all = PlayRecord.withOwn(from: old, plays, removals) else { continue }
                plays = all
                isWritten = false
            }
            if !isWritten, let data = try? JSONEncoder().encode(plays) { isWritten = (try? SafeJSONFile.write(data, to: file)) != nil }
            if isWritten { SafeJSONFile.markRead(copies, of: file) }
        }
        // Songless was closed right after plays were taken out, before the log itself was written: they go now.
        let counted = removals.accepted(plays)
        if counted.count != plays.count {
            plays = counted
            if loadProblem?.savesBlocked != true, let data = try? JSONEncoder().encode(plays) {
                try? SafeJSONFile.write(data, to: file, alsoAsBackup: true)
            }
        }
    }

    /// The plays in play-log.json; one that can't be read is left out and counted. Throws when it isn't a list at all.
    private static func decode(_ data: Data) throws -> (value: [Play], skipped: Int) {
        let entries = try JSONDecoder().decode([LenientPlay].self, from: data)
        let list = entries.compactMap(\.play)
        return (list, entries.count - list.count)
    }

    static var defaultURL: URL? {
        FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask).first?.appendingPathComponent("play-log.json")
    }

    private static func removalsURL(for file: URL) -> URL {
        file.deletingLastPathComponent().appendingPathComponent("play-log-removed.json")
    }

    var isEmpty: Bool { plays.isEmpty }

    func record(_ played: PlayedTrack) { merge([played]) }

    /// Plays not on the hub yet, oldest first.
    var unsynced: [Play] { plays.filter { $0.synced != true } }

    func markSynced(_ ids: Set<String>) {
        guard !ids.isEmpty else { return }
        for i in plays.indices where ids.contains(plays[i].id) { plays[i].synced = true }
        save()
    }

    /// The hub's library was started again: plays, removals and a clear it hasn't got wait to be sent once more.
    /// - Parameter has: the time (Unix seconds) of the hub's record with this id, nil when it has none (`PlayRemovals`).
    /// - Returns: whether that is on disk. Before it is, the hub may not count as known: closed in between, the next start
    ///   would take the plays for sent.
    func hubStartedOver(has: (String) -> Int64?) -> Bool {
        for i in plays.indices where plays[i].synced == true && has(plays[i].id) ?? .min < plays[i].version { plays[i].synced = nil }
        removals.hubStartedOver(has: has)
        let isKept = saveRemovals()
        return saveNow() && isKept
    }

    /// Plays from another device (already on the hub). One that was taken out here stays out, unless it was put back
    /// after that.
    func mergeRemote(_ remote: [Play]) {
        var changed = false
        for var play in remote where removals.accepts(play) {
            play.synced = true
            if PlayRecord.insert(play, into: &plays) {
                changed = true
            } else if let restored = play.restored, let i = plays.firstIndex(where: { $0.id == play.id }), plays[i].version < play.version {
                plays[i].restored = restored
                changed = true
            }
        }
        if changed { save() }
    }

    // MARK: Taken out

    /// Another device took plays out of the statistics: single ones (`id`, `at` in Unix seconds), or all up to `before`.
    func applyRemote(removed: [(id: String, at: Int64)], clearedBefore before: Int64?) {
        var kept = plays
        if let before { drop(removals.applyClear(before: before, log: kept), from: &kept) }
        for removal in removed { drop(removals.applyRemoval(id: removal.id, at: removal.at, log: kept), from: &kept) }
        saveRemovals()
        if kept.count != plays.count {
            plays = kept
            backUpNextSave = true
            save()
        }
        // The same play under another id here: its removal goes to the hub too.
        if !removals.unsynced.isEmpty { onChange?() }
    }

    private func drop(_ gone: [Play], from list: inout [Play]) {
        guard !gone.isEmpty else { return }
        let ids = Set(gone.map(\.id))
        list.removeAll { ids.contains($0.id) }
    }

    /// The hub has these removals now.
    func markSynced(removals sent: [PlayRemovals.Removal], clear: Int64?) {
        removals.markSynced(sent)
        if let clear { removals.markClearSynced(clear) }
        saveRemovals()
    }

    /// False: not on disk.
    @discardableResult
    private func saveRemovals() -> Bool {
        guard let file else { return true }
        guard !removalsBlocked, let data = try? JSONEncoder().encode(removals) else { return false }
        do {
            try SafeJSONFile.write(data, to: Self.removalsURL(for: file), options: [.completeFileProtectionUntilFirstUserAuthentication])
            return true
        } catch {
            NSLog("OpenMusic: couldn't save the removed plays: \(error.localizedDescription)")
            return false
        }
    }

    /// Plays from a restored backup: the ones not here yet join (the same rule as `merge`), as they were, and count as
    /// not on the hub yet (it keeps one record per play, so sending one it has changes nothing). Returns how many joined.
    /// A whole log (tens of thousands of plays) takes one pass: the plays here by song, then one merge by time.
    @discardableResult
    func restore(_ restored: [Play]) -> Int {
        var times: [String: [Date]] = [:]
        for play in plays { times[play.track.id, default: []].append(play.at) }
        var fresh: [Play] = []
        for var play in restored {
            let known = times[play.track.id] ?? []
            if known.contains(where: { abs($0.timeIntervalSince(play.at)) < 90 }) { continue }
            play.synced = nil
            play = removals.restoring(play)
            fresh.append(play)
            times[play.track.id, default: []].append(play.at)
        }
        guard !fresh.isEmpty else { return 0 }
        // Both oldest first, then merged; a restored play goes after the ones here at the same time, as `merge` puts it.
        fresh.sort { $0.at < $1.at }
        var merged: [Play] = []
        merged.reserveCapacity(plays.count + fresh.count)
        var i = plays.startIndex, j = fresh.startIndex
        while i < plays.endIndex || j < fresh.endIndex {
            if j == fresh.endIndex || (i < plays.endIndex && plays[i].at <= fresh[j].at) {
                merged.append(plays[i])
                i += 1
            } else {
                merged.append(fresh[j])
                j += 1
            }
        }
        plays = merged
        save()
        onChange?()
        return fresh.count
    }

    /// Adds plays not in the log yet (the same song within 90 s of one already there is the same play). One that was
    /// taken out of the statistics stays out: History may still list it.
    func merge(_ played: [PlayedTrack]) {
        var added = false
        for p in played {
            let play = PlayRecord(played: p.track, at: p.playedAt)
            if removals.accepts(play), PlayRecord.insert(play, into: &plays) { added = true }
        }
        if added {
            save()
            onChange?()
        }
    }

    /// History's Remove: the same plays leave the statistics, on the other devices too.
    func forget(_ played: [PlayedTrack]) {
        let gone = plays.filter { play in played.contains { play.isSame(trackID: $0.track.id, at: $0.playedAt) } }
        guard !gone.isEmpty else { return }
        removals.remove(gone)
        saveRemovals()
        drop(gone, from: &plays)
        backUpNextSave = true
        save()
        onChange?()
    }

    /// Clear › History and Statistics: every play up to now is gone, on the other devices too.
    func forgetAll() {
        removals.clear(plays)
        saveRemovals()
        plays = []
        backUpNextSave = true
        save()
        onChange?()
    }

    /// A write also replaced the .bak: later ones keep the version they replace again.
    private func backedUp() {
        backUpNextSave = false
    }

    private func save() {
        // A file that couldn't be opened at launch is left as it is until the next one.
        guard let file, loadProblem?.savesBlocked != true else { return }
        saveTask?.cancel()
        let snapshot = plays
        let alsoAsBackup = backUpNextSave
        saveTask = Task.detached(priority: .background) { [weak self, writing] in
            try? await Task.sleep(for: .seconds(2))
            guard !Task.isCancelled, let data = try? JSONEncoder().encode(snapshot) else { return }
            // Atomic, keeping the version it replaces as play-log.json.bak (or, after plays were taken out, this one).
            let isWritten = writing.withLock { !Task.isCancelled && (try? SafeJSONFile.write(data, to: file, alsoAsBackup: alsoAsBackup)) != nil }
            guard isWritten, alsoAsBackup else { return }
            await self?.backedUp()
        }
    }

    /// Writes the log at once instead of a moment later. False: it isn't on disk.
    private func saveNow() -> Bool {
        guard let file else { return true }
        guard loadProblem?.savesBlocked != true, let data = try? JSONEncoder().encode(plays) else { return false }
        saveTask?.cancel()
        let alsoAsBackup = backUpNextSave
        guard writing.withLock({ (try? SafeJSONFile.write(data, to: file, alsoAsBackup: alsoAsBackup)) != nil }) else {
            save()
            return false
        }
        backedUp()
        return true
    }
}

/// A play in play-log.json, or nil when that entry can't be read (the rest still load).
private struct LenientPlay: Decodable {
    let play: PlayLog.Play?

    init(from decoder: any Decoder) throws {
        play = try? PlayLog.Play(from: decoder)
    }
}
