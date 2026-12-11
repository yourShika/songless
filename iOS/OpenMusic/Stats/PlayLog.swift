import Foundation
import Observation
import OpenMusicCore

/// Every play, kept for statistics and the yearly Recap: what Songless played from any service, and what Spotify
/// played on its own (its recently played, merged in). History keeps only the last 100 songs; this keeps them all,
/// on this iPhone only.
@MainActor
@Observable
final class PlayLog {
    /// One play (SonglessLogic, so it can be tested on Linux).
    typealias Play = PlayRecord

    /// After plays were added here (the hub sends them on).
    @ObservationIgnored var onChange: (@MainActor () -> Void)?

    private(set) var plays: [Play] = []
    @ObservationIgnored private let file: URL?
    @ObservationIgnored private var saveTask: Task<Void, Never>?

    init(file: URL? = PlayLog.defaultURL) {
        self.file = file
        if let file, let data = try? Data(contentsOf: file), let saved = try? JSONDecoder().decode([Play].self, from: data) {
            plays = saved.sorted { $0.at < $1.at }
        }
    }

    static var defaultURL: URL? {
        FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask).first?.appendingPathComponent("play-log.json")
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

    /// Plays from another device (already on the hub).
    func mergeRemote(_ remote: [Play]) {
        var added = false
        for var play in remote {
            play.synced = true
            if PlayRecord.insert(play, into: &plays) { added = true }
        }
        if added { save() }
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

    /// Adds plays not in the log yet (the same song within 90 s of one already there is the same play).
    func merge(_ played: [PlayedTrack]) {
        var added = false
        for p in played {
            if PlayRecord.insert(PlayRecord(played: p.track, at: p.playedAt), into: &plays) { added = true }
        }
        if added {
            save()
            onChange?()
        }
    }

    /// History's Clear and Remove: the same plays leave the statistics.
    func forget(_ played: [PlayedTrack]) {
        let before = plays.count
        plays.removeAll { play in played.contains { play.isSame(trackID: $0.track.id, at: $0.playedAt) } }
        if plays.count != before { save() }
    }

    func forgetAll() {
        plays = []
        save()
    }

    private func save() {
        guard let file else { return }
        saveTask?.cancel()
        let snapshot = plays
        saveTask = Task.detached(priority: .background) {
            try? await Task.sleep(for: .seconds(2))
            guard !Task.isCancelled, let data = try? JSONEncoder().encode(snapshot) else { return }
            try? FileManager.default.createDirectory(at: file.deletingLastPathComponent(), withIntermediateDirectories: true)
            try? data.write(to: file, options: .atomic)
        }
    }
}
