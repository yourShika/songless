import CryptoKit
import Foundation
import Observation
import OpenMusicCore
import SonglessHubKit

/// Smart playlists: their rules, what they choose from, and filling them. A playlist is filled when it is opened here,
/// when its rules change, and, by the device that filled it last, now and then in the background. The songs found are
/// written into the Songless playlist itself, so everything that plays, downloads or shares a playlist works with it, and
/// an older version of Songless has a normal playlist with the songs last found. Choosing runs off the main thread.
/// Windows: SmartPlaylists.cs.
@MainActor
@Observable
final class SmartPlaylists {
    @ObservationIgnored private unowned let model: AppModel
    /// Only this iPhone's: what it wrote as `SmartRules.filled` last, by playlist.
    @ObservationIgnored private var mine: [String: Int64]
    @ObservationIgnored private let mineFile: SmallFile
    @ObservationIgnored private let datesFile: SmallFile
    @ObservationIgnored private var dates: SongDates?

    init(model: AppModel, directory: URL?) {
        self.model = model
        mineFile = SmallFile("smart-playlists.json", in: directory)
        datesFile = SmallFile("song-dates.json", in: directory)
        mine = mineFile.read([String: Int64].self) ?? [:]
    }

    private var records: SharedCollection<SmartRules> { model.sharedRecords[.rule] }

    func rules(of id: UUID) -> SmartRules? { records[id.uuidString] }
    func isSmart(_ id: UUID) -> Bool { records.contains(id.uuidString) }
    /// Another device fills this playlist by what only that one knows; opening it here changes nothing.
    func isFilledElsewhere(_ id: UUID) -> Bool { rules(of: id).map { SmartLibrary.isFilledElsewhere($0, mine: mine[id.uuidString], now: Self.now) } ?? false }
    private static var now: Int64 { Int64(Date().timeIntervalSince1970 * 1000) }

    // MARK: Choosing

    /// What the songs to choose from were put together from: anything else, and it is done again.
    private struct PoolKey: Equatable {
        var plays: Int
        var last: Date?
        var imports: Int
        var mixes: Int
        var downloads: Int
        var liked: Int
        var measured: Int
    }

    @ObservationIgnored private var kept: (key: PoolKey, pool: Task<SmartPool, Never>)?

    /// A linked playlist counts (its songs came from somewhere else), a smart one doesn't: it would feed itself.
    private var sources: [Mix] { model.mixes.mixes.filter { !isSmart($0.id) } }

    /// Every song the rules can choose from.
    private func pool() async -> SmartPool {
        await model.likedSongs.restored()
        let mixes = sources
        var hasher = Hasher()
        for mix in mixes {
            hasher.combine(mix.id)
            hasher.combine(mix.updated)
            hasher.combine(mix.tracks.count)
        }
        let key = PoolKey(plays: model.playLog.plays.count, last: model.playLog.plays.last?.at, imports: model.playImports.version, mixes: hasher.finalize(),
                          downloads: model.downloads.songs.count, liked: model.likedSongs.revision, measured: FlowAnalyzer.shared.count)
        if let kept, kept.key == key { return await kept.pool.value }
        let making = Task { () -> SmartPool in
            let plays = model.playImports.isEmpty ? model.playLog.plays : await model.playImports.counted(with: model.playLog).plays
            let made = await Self.make(plays: plays, liked: likedLists, mixes: mixes, downloads: DownloadStore.shared.all,
                                       dates: dates ?? datesFile.read(SongDates.self) ?? SongDates())
            if made.isNew || dates == nil { dates = made.dates }
            if made.isNew { datesFile.write(made.dates) }
            return made.pool
        }
        kept = (key, making)
        return await making.value
    }

    private nonisolated struct LikedList: Sendable {
        /// Its name in `SongDates`; nil while only a part of the list is known (the rest isn't new).
        var name: String?
        var songs: [Track]
    }

    private var likedLists: [LikedList] {
        likingServices.map { service in
            let account = SHA256.hash(data: Data((model.signedInAccounts[service.id] ?? "").utf8)).prefix(6).map { String(format: "%02x", $0) }.joined()
            return LikedList(name: model.likedSongs.isComplete(service.id) ? "liked:\(service.id.rawValue):\(account)" : nil, songs: model.likedSongs.tracks(service.id))
        }
    }

    private var likingServices: [any MusicProvider] { model.libraryProviders.filter { $0.capabilities.contains(.like) } }

    private nonisolated struct Made: Sendable {
        var pool: SmartPool
        var dates: SongDates
        /// Songs came in that had no date.
        var isNew: Bool
    }

    @concurrent private nonisolated static func make(plays: [PlayRecord], liked: [LikedList], mixes: [Mix], downloads: [DownloadedSong],
                                                     dates old: SongDates) async -> Made {
        var dates = old
        let now = Int64(Date().timeIntervalSince1970)
        var isNew = false
        for list in liked {
            guard let name = list.name else { continue }
            if dates.look(at: name, list.songs.map(\.id), now: now) { isNew = true }
        }
        for mix in mixes {
            if dates.look(at: "mix:" + mix.id.uuidString, mix.tracks.map(\.id), since: Int64(mix.created.timeIntervalSince1970), now: now) { isNew = true }
        }
        let allLiked: [Track] = liked.flatMap(\.songs), listed: [Track] = mixes.flatMap(\.tracks)
        if isNew { dates.forget(except: Set(allLiked.map(\.id) + listed.map(\.id))) }
        let copies = SongBeats.copies(plays: plays, downloads: downloads)
        let saved: [(track: Track, date: Int64)] = downloads.map { (track: $0.track, date: Int64($0.date.timeIntervalSince1970)) }
        let songs: [SmartSong] = SmartLibrary.songs(plays: plays, liked: allLiked, lists: listed, downloads: saved, dates: dates,
                                                    bpm: { SmartLibrary.tempo(of: SongBeats.info($0, copies: copies)) },
                                                    traits: { id in
                                                        let info = SongBeats.info(id, copies: copies)
                                                        return (SongTraits.key(of: info), SongTraits.energy(of: info))
                                                    })
        return Made(pool: SmartPool(songs), dates: dates, isNew: isNew)
    }

    @concurrent private nonisolated static func find(_ rules: SmartRules, in pool: SmartPool, seed: String) async -> [Track] {
        SmartPlaylist.find(rules, in: pool, now: Int64(Date().timeIntervalSince1970), day: SmartPlaylist.day(Date()), seed: seed)
    }

    private var liked: SmartLibrary.Liked {
        SmartLibrary.likedKnown(signedIn: likingServices.map { model.likedSongs.isComplete($0.id) },
                                signedOut: model.likedSongs.signedOut.map { Int64($0.timeIntervalSince1970) }, now: Int64(Date().timeIntervalSince1970))
    }

    /// What rules would find, for the editor.
    func preview(_ rules: SmartRules, seed: UUID) async -> [Track] { await Self.find(rules, in: pool(), seed: seed.uuidString) }

    /// The artists of the songs there are, the one with the most songs first: suggestions while typing.
    func artists() async -> [String] { await Self.artists(of: pool()) }

    @concurrent private nonisolated static func artists(of pool: SmartPool) async -> [String] { pool.artists }

    // MARK: Filling

    @ObservationIgnored private var filling: Set<UUID> = []
    @ObservationIgnored private var again: Set<UUID> = []

    /// The playlist was opened here: what its rules find now.
    func opened(_ id: UUID) async {
        await fill(id, .opened)
        // The liked songs are still being read: what is found waits for them.
        guard let rules = rules(of: id), rules.isUnderstood, SmartLibrary.needsLiked(rules), liked == .part else { return }
        await model.likedSongs.settled()
        guard !Task.isCancelled, liked != .part else { return }
        await fill(id, .opened)
    }

    private func fill(_ id: UUID, _ look: SmartLibrary.Look) async {
        guard let asked = rules(of: id), asked.isUnderstood else { return }
        guard filling.insert(id).inserted else {
            if look == .edited { again.insert(id) }
            return
        }
        write(await Self.find(asked, in: pool(), seed: id.uuidString), for: asked, into: id, look)
        filling.remove(id)
        if again.remove(id) != nil { await fill(id, .edited) }
    }

    private func write(_ found: [Track], for asked: SmartRules, into id: UUID, _ look: SmartLibrary.Look) {
        // Changed meanwhile, here (it is filled again below) or on another device: not with these songs.
        if let mix = model.mixes.mix(id), let now = rules(of: id), now.asksTheSame(as: asked),
           SmartLibrary.writes(now, found: found.map(\.id), here: mix.tracks.map(\.id), liked: liked, mine: mine[id.uuidString], look: look, now: Self.now) {
            keep(now, for: id, byHand: look != .background)
            model.mixes.setTracks(found, of: id)
            diag("library", "smart playlist filled (\(look)): \(found.count) songs")
        }
    }

    /// Looks at the playlists this iPhone filled last, and writes what changed at once. Nothing is asked anywhere for it.
    func fillAll() async {
        var all: [(id: UUID, asked: SmartRules, found: [Track])] = []
        for mix in model.mixes.mixes {
            guard !model.isPrivateNow else { return }
            guard !filling.contains(mix.id), let asked = rules(of: mix.id), asked.isUnderstood,
                  SmartLibrary.isKeeper(asked, mine: mine[mix.id.uuidString]) else { continue }
            all.append((mix.id, asked, await Self.find(asked, in: pool(), seed: mix.id.uuidString)))
        }
        // Nothing happens by itself in a Private Session.
        guard !all.isEmpty, !model.isPrivateNow else { return }
        model.mixes.together {
            for one in all where !filling.contains(one.id) { write(one.found, for: one.asked, into: one.id, .background) }
        }
    }

    /// A backup was restored here: from now on this iPhone keeps its smart playlists up to date, as the device that made the
    /// backup did (which may be gone). `ids`: the records with rules in the backup. Looked at once in the background.
    func takeOver(_ ids: some Sequence<String>) {
        var rules: [String: SmartRules] = [:]
        for id in ids { if let known = records[id] { rules[id] = known } }
        guard !rules.isEmpty else { return }
        let undated = SmartLibrary.takeOver(rules, mine: &mine, now: Self.now)
        if !undated.isEmpty { records.set(undated, byHand: true) }
        mineFile.write(mine)
        Task { await fillAll() }
    }

    // MARK: Changing

    /// A new playlist that fills itself; nil when there is no room for another.
    func create(title: String, rules: SmartRules, seed: UUID) async -> Mix? {
        guard model.mixes.makeRoom(in: records) else { return nil }
        let found = await preview(rules, seed: seed)
        let mix = model.mixes.create(title: title, tracks: found)
        keep(rules, for: mix.id)
        // Mixed up by its own id from now on.
        await fill(mix.id, .edited)
        return model.mixes.mix(mix.id)
    }

    /// Other rules for a playlist, or the first ones for a normal one.
    func set(_ rules: SmartRules, for id: UUID) async {
        if !isSmart(id) { _ = model.mixes.makeRoom(in: records) }
        keep(rules, for: id)
        await fill(id, .edited)
    }

    /// "Fill on This Device": from now on this iPhone keeps the playlist up to date, with what it knows.
    func fillHere(_ id: UUID) async { if let rules = rules(of: id) { await set(rules, for: id) } }

    /// Keeps the rules as filled by this iPhone just now.
    private func keep(_ rules: SmartRules, for id: UUID, byHand: Bool = true) {
        var rules = rules
        let filled = Self.now
        rules.filled = filled
        guard self.records.set(rules, for: id.uuidString, byHand: byHand).isDone else { return }
        mine[id.uuidString] = filled
        mineFile.write(mine)
    }

    /// A normal playlist from now on, with the songs it has. Returns what undoes it.
    func makeNormal(_ id: UUID) -> @MainActor () -> Void {
        let before = rules(of: id)
        records.remove(id.uuidString)
        return { [weak self] in if let before { self?.keep(before, for: id) } }
    }

    /// Songs the listener took out: they don't come back by themselves. Returns what undoes it.
    func leaveOut(_ songs: [String], of id: UUID) -> @MainActor () -> Void {
        guard var now = rules(of: id) else { return {} }
        now.leaveOut(songs)
        records.set(now, for: id.uuidString, byHand: true)
        return { [weak self] in
            guard let self, var now = self.rules(of: id) else { return }
            now.takeBack(songs)
            self.records.set(now, for: id.uuidString, byHand: true)
        }
    }
}
