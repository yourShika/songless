import Foundation
import Observation
import OpenMusicCore
import YouTubeMusicKit

/// Clean Up for one Songless playlist: the same song twice, other versions of a song, and songs that can't be played, each
/// with what to do about it. Nothing changes before the listener says so, and nothing is asked of a service but for a
/// replacement the listener wants. Windows: PlaylistTidy.cs.
@MainActor
@Observable
final class PlaylistTidy {
    nonisolated enum Kind: Sendable { case duplicate, version, unplayable }

    /// One song of the list, with its check.
    nonisolated struct Song: Identifiable, Sendable {
        let id: Int
        let track: Track
        let kind: Kind
        /// The songs that are the same; rows of one group stand together.
        let group: Int
        /// Why it is the one to keep, or why it can't be played.
        var note = ""
        /// It may play all the same: a replacement isn't taken by itself.
        var isGuess = false
        /// It is taken out (or, with a `replacement`, replaced).
        var isChecked = false
        var replacement: Track?
        /// The replacement may be another recording.
        var isUnsure = false
        /// Looked for, and nothing found.
        var hasNone = false
    }

    let mix: UUID
    /// Nil while the playlist is being looked through.
    private(set) var songs: [Song]?
    private(set) var isSearching = false
    @ObservationIgnored private let model: AppModel
    @ObservationIgnored private var search: ConvertSession?

    init(mix: UUID, model: AppModel) {
        self.mix = mix
        self.model = model
    }

    func look() async {
        guard songs == nil, let tracks = model.mixes.mix(mix)?.tracks else { return }
        // Only downloads that failed because of the song: a lost connection or a full iPhone says nothing about it.
        let failures = Dictionary(model.downloads.failures.filter(\.isAboutSong).map { ($0.track.id, $0.message) }) { a, _ in a }
        let words = Words(downloaded: String(localized: "downloaded", bundle: .app), liked: String(localized: "liked", bundle: .app))
        songs = await Self.find(tracks, downloaded: Set(tracks.filter(model.downloads.isDownloaded).map(\.id)),
                                liked: Set(tracks.filter(model.isLiked).map(\.id)), failures: failures, words: words)
    }

    private nonisolated struct Words: Sendable {
        var downloaded: String
        var liked: String
    }

    @concurrent private nonisolated static func find(_ tracks: [Track], downloaded: Set<String>, liked: Set<String>, failures: [String: String],
                                                     words: Words) async -> [Song] {
        let found = SameSongs.find(in: tracks)
        // Else the one that comes first.
        func worth(_ i: Int) -> Int {
            let id = tracks[i].id
            return SameSongs.worth(tracks[i], isDownloaded: downloaded.contains(id), isFailed: failures[id] != nil, isLiked: liked.contains(id))
        }
        func why(_ i: Int) -> String {
            let id = tracks[i].id
            return downloaded.contains(id) ? words.downloaded : liked.contains(id) ? words.liked : ""
        }
        var all: [Song] = []
        var group = 0
        func add(_ i: Int, _ kind: Kind, note: String, isGuess: Bool = false, checked: Bool = false) {
            all.append(Song(id: all.count, track: tracks[i], kind: kind, group: group, note: note, isGuess: isGuess, isChecked: checked))
        }
        for places in found.duplicates {
            group += 1
            let keep = SameSongs.best(places, worth: worth)
            for i in places { add(i, .duplicate, note: why(i), checked: i != keep) }
        }
        for places in found.versions {
            group += 1
            for i in places { add(i, .version, note: why(i)) }
        }
        // A copy that goes anyway needs no replacement: its check is the same one.
        let going = Set(all.filter(\.isChecked).map(\.track.id))
        for (i, track) in tracks.enumerated()
        where !SameSongs.plays(track, isDownloaded: downloaded.contains(track.id), isFailed: failures[track.id] != nil) {
            group += 1
            let note = failures[track.id] ?? ""
            // Its service still lists it, and the download only got no audio: the listener decides.
            add(i, .unplayable, note: note, isGuess: track.isPlayable && YouTubeRefusal(message: note) == nil, checked: going.contains(track.id))
        }
        return all
    }

    /// A song is in two groups when it is there twice and can't be played: its checks go together.
    func check(_ song: Song, _ on: Bool) {
        guard var all = songs else { return }
        for i in all.indices where all[i].track.id == song.track.id { all[i].isChecked = on }
        songs = all
    }

    /// Whether some songs that can't be played weren't looked for yet.
    var canSearch: Bool { songs?.contains { Self.isSearchable($0) && !$0.hasNone } == true && !model.browseProviders(.search).isEmpty }

    /// It can't be played, stays in the list, and wasn't replaced yet.
    private static func isSearchable(_ song: Song) -> Bool { song.kind == .unplayable && song.replacement == nil && !song.isChecked }

    /// Looks for the songs that can't be played, as Convert Playlist does: on the main service first, then on the others. A
    /// sure match is taken, an unsure one is offered.
    func searchReplacements() async {
        guard canSearch, !isSearching, let asked = songs?.filter(Self.isSearchable) else { return }
        isSearching = true
        defer { isSearching = false }
        // By name: the song itself is what can't be played.
        let names = asked.map { song in
            PlaylistFileEntry(title: song.track.title, artist: song.track.artistLine, album: song.track.album?.title ?? "", duration: song.track.duration)
        }
        let session = ConvertSession(source: .list(SongList(name: "", entries: names)), model: model)
        search = session
        session.start(nil)
        await session.finished()
        search = nil
        guard session.phase == .review, session.rows.count == asked.count, var all = songs else { return }
        // Only what stays in the playlist is there already.
        let going = Set(all.filter(\.isChecked).map(\.track.id)), wanted = Set(asked.map(\.track.id))
        let here = Set(model.mixes.mix(mix)?.tracks.map(\.id) ?? []).subtracting(going).union(wanted)
        for (song, row) in zip(asked, session.rows) {
            // Not the song itself again, and nothing the playlist has already. Not found because the search failed: it can be
            // looked for again.
            let match = row.choice.flatMap { $0.isPlayable && !$0.isNameOnly && !here.contains($0.id) ? $0 : nil }
            all[song.id].hasNone = match == nil && !row.failed
            all[song.id].replacement = match
            all[song.id].isUnsure = row.confidence != .confident
            guard match != nil, row.confidence == .confident, !song.isGuess else { continue }
            for i in all.indices where all[i].track.id == song.track.id { all[i].isChecked = true }
        }
        songs = all
    }

    func cancel() { search?.cancel() }

    private var replaced: [String: Track] {
        Dictionary((songs ?? []).compactMap { song in song.isChecked ? song.replacement.map { (song.track.id, $0) } : nil }) { a, _ in a }
    }

    private func removed(_ replaced: [String: Track]) -> Set<String> {
        Set((songs ?? []).filter { $0.isChecked && replaced[$0.track.id] == nil }.map(\.track.id))
    }

    var counts: (removals: Int, replacements: Int) {
        let replaced = replaced
        return (removed(replaced).count, replaced.count)
    }

    /// The list as it will be: checked songs out, replaced ones in the same place.
    var result: [Track] {
        let replaced = replaced, removed = removed(replaced)
        return Mix.songs((model.mixes.mix(mix)?.tracks ?? []).filter { !removed.contains($0.id) }.map { replaced[$0.id] ?? $0 })
    }
}
