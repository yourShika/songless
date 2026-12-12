import Foundation
import OpenMusicCore
import SonglessHubKit

/// Finds: songs Songless picked and the listener heard to the end, until they keep them or let them go. Windows:
/// SuggestionCenter.Finds.cs.
extension SuggestionCenter {
    /// The songs to decide about, newest first. One liked or blocked since is decided.
    var finds: [Track] {
        guard let model else { return [] }
        let blocks = blocks
        return Array(listed.songs.lazy.filter { !model.isLiked($0) && !blocks.blocks($0) }.prefix(Finds.shown))
    }

    /// The list's undecided songs, and all of its songs by title and artist, so another service's copy isn't found again.
    private var listed: (songs: [Track], keys: Set<String>) {
        _ = found.count
        if let knownFinds, knownFinds.version == found.version { return (knownFinds.songs, knownFinds.keys) }
        let all = found.all.compactMap { id, record in Track(hub: record.track).map { (id: id, record: record, track: $0) } }
        let new = all.filter { $0.record.state == .new }.sorted { $0.record.at != $1.record.at ? $0.record.at > $1.record.at : $0.id < $1.id }
        let keys = Set(all.map { ShuffleDiscovery.key($0.track) })
        knownFinds = (found.version, new.map(\.track), keys)
        return (new.map(\.track), keys)
    }

    /// The listener heard most of a song.
    func heard(_ entry: QueueEntry) {
        guard let model, keepsFinds, wasSuggested(entry) else { return }
        let track = entry.track.chosen
        let key = ShuffleDiscovery.key(track)
        func isFind() -> Bool {
            let known = Finds.Known(isListed: found.contains(track.id) || listed.keys.contains(key),
                                    isLiked: model.isLiked(track),
                                    isInPlaylist: model.mixes.mixes.contains { $0.tracks.contains { $0.id == track.id } },
                                    isBlocked: blocks.blocks(entry.track))
            return Finds.isFind(suggested: true, known: known)
        }
        guard isFind() else { return }
        let lists = model.mixes.mixes.map(\.tracks)
        Task {
            // Another service's copy in a playlist: the titles of all of them are too much work for the main actor. The
            // listener may have liked or blocked the song meanwhile.
            guard await !Self.isSong(key, in: lists), isFind() else { return }
            found.set(FindRecord(track: HubTrack(track), at: Self.now), for: track.id)
        }
    }

    @concurrent private nonisolated static func isSong(_ key: String, in lists: [[Track]]) async -> Bool {
        lists.contains { $0.contains { ShuffleDiscovery.key($0) == key } }
    }

    private func wasSuggested(_ entry: QueueEntry) -> Bool {
        if entry.isUserQueued { return false }
        if entry.isAutoplay || entry.isDiscovery { return true }
        guard let context = entry.context, let id = context.id else { return entry.context?.kind == .radio }
        // A radio's own song is the listener's choice.
        if context.kind == .radio { return !Finds.isSeed(entry.track, of: id) }
        guard context.kind == .other, let day = DayMix.day(of: id) else { return false }
        return daily[day]?.fresh.contains(entry.track.settingsID) == true
    }

    /// Says what became of finds; returns how they were, for Undo.
    @discardableResult
    func decide(_ songs: [Track], _ state: FindRecord.State) -> [String: FindRecord] {
        var before: [String: FindRecord] = [:]
        for song in songs { before[song.settingsID] = found[song.settingsID] }
        found.set(before.mapValues { record in
            var record = record
            record.state = state
            return record
        }, byHand: true)
        return before
    }

    /// Songs the listener put into a playlist: a find among them is kept.
    func added(_ songs: [Track]) {
        let new = songs.filter { found[$0.settingsID]?.state == .new }
        if !new.isEmpty { decide(new, .kept) }
    }

    func putBack(_ finds: [String: FindRecord]) { found.set(finds, byHand: true) }

    /// Likes a find; the list lets go of it once the service has it.
    func like(_ song: Track) {
        guard let model, !model.isLiked(song), let liking = model.toggleLike(song) else { return }
        Task { if await liking.value == nil { decide([song], .kept) } }
    }

    /// Takes a find off the list, with Undo.
    func letGo(_ song: Track) {
        let before = decide([song], .gone)
        model?.show(.init(text: String(localized: "“\(song.displayTitle)” is off the list", bundle: .app), symbol: "minus.circle.fill",
                          undo: { [weak self] in self?.putBack(before) }))
    }

    static var findsContext: PlaybackContext { PlaybackContext(kind: .other, id: "finds", title: String(localized: "Finds", bundle: .app)) }

    func playFinds(from song: Track? = nil) {
        let songs = finds
        model?.play(songs, startAt: song.flatMap { song in songs.firstIndex { $0.id == song.id } }, from: Self.findsContext)
    }
}
