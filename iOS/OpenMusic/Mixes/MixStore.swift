import Foundation
import OpenMusicCore

/// What the app adds to a Songless playlist (`Mix`, in SonglessLogic): playing it, sharing it, its summary line.
extension Mix {
    /// What "Playing from …" shows and what marks the mix as the one playing.
    var context: PlaybackContext { PlaybackContext(kind: .playlist, id: "mix:\(id.uuidString)", title: title) }

    /// The playlist as text to share: its name, then one line per song, "Title — Artist" and the song's link.
    /// - Parameter link: a song's link; of one of the listener's own files its match's (`AppModel.link(of:)`).
    func shareText(link: (Track) -> URL?) -> String {
        let lines = tracks.map { track in
            let name = track.artists.isEmpty ? track.displayTitle : "\(track.displayTitle) — \(track.artistLine)"
            return link(track).map { "\(name) \($0.absoluteString)" } ?? name
        }
        return ([title, ""] + lines).joined(separator: "\n")
    }

    /// "12 songs · YouTube Music and Spotify", "… · YouTube Music, Spotify and Your Files", in the language picked
    /// in Settings.
    var summary: String {
        let count = tracks.count == 1 ? String(localized: "1 song", bundle: .app)
            : String(localized: "\(tracks.count) songs", bundle: .app)
        let services = ProviderID.everySource.filter { id in tracks.contains { $0.provider == id } }.map(\.displayName)
        guard !services.isEmpty else { return count }
        return count + " · " + services.formatted(.list(type: .and).locale(AppLanguage.locale))
    }
}

private extension Mix {
    /// Another device's version, its own songs as this one has them: their files are here, and its copies came through the hub.
    func withOwnSongs(of local: Mix) -> Mix {
        let here = Dictionary(local.tracks.filter { $0.provider == .local }.map { ($0.id, $0) }, uniquingKeysWith: { first, _ in first })
        guard !here.isEmpty else { return self }
        var mix = self
        mix.tracks = tracks.map { here[$0.id] ?? $0 }
        return mix
    }
}

/// The listener's own playlists, saved as JSON in Application Support. Sample-data runs keep theirs in memory.
///
/// Songs from the listener's files are kept a second time, in `mixes-own.json` (`OwnPlaylists`), on this iPhone only: that is
/// how they come back after a version of Songless that doesn't know them, and what says that one was taken out.
/// Windows and Android: Library/Mixes.cs.
@MainActor
@Observable
final class MixStore {
    private(set) var mixes: [Mix] = []
    @ObservationIgnored private let url: URL?
    /// Playlists deleted here, and when: the hub passes the removal on to the other devices.
    @ObservationIgnored private(set) var removed: [UUID: Date] = [:]
    /// Deleted playlists and replaced versions, for a month (`mixes-kept.json` beside mixes.json): Recently Deleted and
    /// Restore Earlier Version. On this iPhone only.
    private(set) var kept: [KeptMix] = []
    /// The files of `kept` (`KeptMix.apart`) that couldn't be opened at launch: they are left as they are until the next one.
    @ObservationIgnored private var keptBlocked: Set<URL> = []
    /// mixes-own.json, and as it was written last.
    @ObservationIgnored private var own = OwnPlaylists.File()
    @ObservationIgnored private var ownWritten: OwnPlaylists.File?
    @ObservationIgnored private var ownBlocked = false
    /// What went wrong reading mixes-own.json, for the log: the playlists themselves are all there.
    @ObservationIgnored private(set) var ownProblem: SafeJSONFile.Problem?
    /// The own songs of each playlist here before the change being made (`noteOwn`).
    @ObservationIgnored private var ownBefore: [UUID: [Track]] = [:]
    /// After every change made here (the hub sends it on).
    @ObservationIgnored var onChange: (@MainActor () -> Void)?
    /// After every change, also ones from the hub (Keep Downloaded fetches new songs).
    @ObservationIgnored var onSaved: (@MainActor () -> Void)?
    /// What went wrong reading mixes.json at launch (damaged and set aside, partly read, taken from mixes.json.bak), for
    /// the notice. Nil when it read fine or there was none.
    @ObservationIgnored private(set) var loadProblem: SafeJSONFile.Problem? = nil
    /// While `together` runs: whether something has to be saved and told after it.
    @ObservationIgnored private var pending: (changed: Bool, notify: Bool)?
    private static let removedKey = "mixes.removed"

    static var defaultURL: URL {
        let base = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
        return base.appendingPathComponent("OpenMusic", isDirectory: true).appendingPathComponent("mixes.json")
    }

    /// `url` nil keeps everything in memory (sample data, tests).
    init(url: URL?) {
        self.url = url
        if url != nil, let saved = UserDefaults.standard.dictionary(forKey: Self.removedKey) as? [String: Double] {
            removed = Dictionary(uniqueKeysWithValues: saved.compactMap { key, value in UUID(uuidString: key).map { ($0, Date(timeIntervalSince1970: value)) } })
        }
        guard let url else { return }
        let lists = [Self.keptURL(for: url), Self.keptURL(for: url, own: true)].map { file in
            let old = SafeJSONFile.read(file) { data in (try Mix.decoder.decode([KeptMix].self, from: data), 0) }
            if old.problem?.savesBlocked == true { keptBlocked.insert(file) }
            return old.value ?? []
        }
        kept = KeptMix.current(KeptMix.together(lists[0], lists[1]))
        // A playlist that can't be read is left out and the others load; a file that can't be read at all is set aside
        // and the last good version (mixes.json.bak) used instead. Nothing is written over unseen (SafeJSONFile).
        let read = SafeJSONFile.read(url) { data in try MixStore.decode(data) }
        mixes = read.value ?? []
        loadProblem = read.problem
        let isBack = readOwn(beside: url)
        // Partly read: what was read is written back at once (the file as it was is kept aside), so the next launch reads
        // a clean file instead of copying it aside and telling again.
        if isBack || read.problem.map({ $0.partlyRead && !$0.savesBlocked }) == true { save(notify: false) }
    }

    // MARK: The listener's own songs (mixes-own.json)

    /// Reads the file and puts own songs that got lost since the last run back in (`OwnPlaylists.restored`). Returns whether
    /// there were any.
    private func readOwn(beside url: URL) -> Bool {
        let read = SafeJSONFile.read(Self.ownURL(for: url)) { data in (try JSONDecoder().decode(OwnPlaylists.File.self, from: data), 0) }
        own = read.value ?? OwnPlaylists.File()
        ownProblem = read.problem
        ownBlocked = read.problem?.savesBlocked == true
        if read.problem == nil { ownWritten = own }
        var isBack = false
        for i in mixes.indices {
            guard let whole = OwnPlaylists.restored(mixes[i], own[mixes[i].id]) else { continue }
            mixes[i] = whole
            isBack = true
        }
        noteOwn(byListener: false)
        return isBack
    }

    /// The own songs taken out of a playlist, for the hub (`gone` of its record).
    func gone(from mix: Mix) -> [String]? { OwnPlaylists.toSend(own[mix.id], tracks: mix.tracks) }

    /// The one place that says what the own songs of the playlists are now. Only what the listener did here takes one out for
    /// good; loading and other devices' versions never do. What is known of a playlist that isn't here stays: a version from
    /// before may bring it back without them.
    private func noteOwn(byListener: Bool) {
        var now: [UUID: [Track]] = [:]
        for mix in mixes {
            let songs = mix.tracks.filter { $0.provider == .local }, entry = own[mix.id]
            guard !songs.isEmpty || !entry.isEmpty else { continue }
            if !songs.isEmpty { now[mix.id] = songs }
            own[mix.id] = OwnPlaylists.changed(from: byListener ? ownBefore[mix.id] ?? [] : [], to: mix.tracks, entry)
        }
        ownBefore = now
    }

    private func writeOwn(beside url: URL) {
        // As mixes.json: one of the two that couldn't be opened at launch says nothing about what the listener took out.
        guard !ownBlocked, loadProblem?.savesBlocked != true, own != ownWritten else { return }
        do {
            try SafeJSONFile.write(own.encoded(), to: Self.ownURL(for: url), options: [.completeFileProtectionUntilFirstUserAuthentication])
            ownWritten = own
        } catch {
            NSLog("OpenMusic: couldn't save the own songs of the playlists: \(error.localizedDescription)")
        }
    }

    private static func ownURL(for url: URL) -> URL { url.deletingLastPathComponent().appendingPathComponent(OwnPlaylists.fileName) }

    /// The playlists in mixes.json; one that can't be read is left out and counted, and so is a song that can't be read
    /// (its playlist stays). Throws when it isn't a list at all.
    private static func decode(_ data: Data) throws -> (value: [Mix], skipped: Int) {
        let decoder = JSONDecoder()
        decoder.dateDecodingStrategy = .iso8601
        let read = LenientMix.read(try decoder.decode([LenientMix].self, from: data))
        return (read.mixes, read.unreadablePlaylists + read.unreadableSongs)
    }

    func mix(_ id: UUID) -> Mix? { mixes.first { $0.id == id } }

    /// Pinned first (in the order pinned), then newest first, in Library.
    var sorted: [Mix] { Mix.libraryOrder(mixes, fillsItself: fillsItself) }
    /// Smart and linked playlists, which change without the listener.
    @ObservationIgnored var fillsItself: (UUID) -> Bool = { _ in false }

    @discardableResult
    func create(title: String, tracks: [Track] = []) -> Mix {
        let name = title.trimmingCharacters(in: .whitespacesAndNewlines)
        let mix = Mix(title: name.isEmpty ? "New Playlist" : name, tracks: Mix.songs(tracks))
        mixes.append(mix)
        save()
        return mix
    }

    /// Adds songs the mix doesn't have yet, at the end. Returns how many were added.
    @discardableResult
    func add(_ tracks: [Track], to id: UUID) -> Int {
        guard let i = index(id) else { return 0 }
        var seen = Set(mixes[i].tracks.map(\.id))
        let fresh = Mix.songs(tracks).filter { seen.insert($0.id).inserted }
        guard !fresh.isEmpty else { return 0 }
        mixes[i].tracks += fresh
        touch(i)
        return fresh.count
    }

    func remove(at offsets: IndexSet, from id: UUID) {
        guard let i = index(id) else { return }
        for offset in offsets.sorted(by: >) where mixes[i].tracks.indices.contains(offset) {
            mixes[i].tracks.remove(at: offset)
        }
        touch(i)
    }

    func remove(_ track: Track, from id: UUID) {
        guard let i = index(id) else { return }
        mixes[i].tracks.removeAll { $0.id == track.id }
        touch(i)
    }

    /// Undo of `remove(at:)`: the songs back where they were.
    func putBack(_ songs: [(offset: Int, track: Track)], in id: UUID) {
        guard let i = index(id) else { return }
        mixes[i].tracks = Mix.puttingBack(songs, into: mixes[i].tracks)
        touch(i)
    }

    func move(from source: IndexSet, to destination: Int, in id: UUID) {
        guard let i = index(id) else { return }
        mixes[i].tracks = Mix.moving(mixes[i].tracks, from: source, to: destination)
        touch(i)
    }

    /// All of its songs at once, in this order: what a smart playlist found, an order made for Flow, Clean Up. Nothing
    /// happens when they are the same songs in the same order. `keep`: what is replaced stays as an earlier version.
    @discardableResult
    func setTracks(_ tracks: [Track], of id: UUID, keep: Bool = false) -> Bool {
        guard let i = index(id) else { return false }
        var mix = mixes[i]
        mix.tracks = Mix.songs(tracks)
        guard mix.tracks.map(\.id) != mixes[i].tracks.map(\.id) else { return false }
        if keep { self.keep(KeptMix.replacing(mixes[i], with: mix, in: kept, fromHub: false)) }
        mixes[i] = mix
        touch(i)
        return true
    }

    func rename(_ id: UUID, to title: String) {
        let name = title.trimmingCharacters(in: .whitespacesAndNewlines)
        guard let i = index(id), !name.isEmpty else { return }
        mixes[i].title = name
        touch(i)
    }

    /// Title, description and cover from Edit Details. `cover`: nil keeps the cover, `.some(nil)` removes it.
    func edit(_ id: UUID, title: String, about: String, cover: Data??) {
        guard let i = index(id) else { return }
        let name = title.trimmingCharacters(in: .whitespacesAndNewlines)
        if !name.isEmpty { mixes[i].title = name }
        let words = about.trimmingCharacters(in: .whitespacesAndNewlines)
        mixes[i].about = words.isEmpty ? nil : words
        if let cover { mixes[i].cover = cover }
        touch(i)
    }

    func setPinned(_ id: UUID, _ pinned: Bool) {
        guard let i = index(id), (mixes[i].pinned != nil) != pinned else { return }
        // After every other pin, so a playlist pinned in the same second still goes last.
        mixes[i].pinned = pinned ? mixes.compactMap(\.pinned).max().map { Mix.later(than: $0) } ?? Date() : nil
        touch(i)
    }

    /// The order of the pinned playlists, moved by hand: each one's pin gets this time (whole seconds). Ones that aren't
    /// pinned are left alone.
    func setPinTimes(_ times: [UUID: Date]) {
        for i in mixes.indices {
            guard let pinned = mixes[i].pinned, let date = times[mixes[i].id] else { continue }
            let at = Date(timeIntervalSince1970: date.timeIntervalSince1970.rounded(.down))
            if at != pinned {
                mixes[i].pinned = at
                touch(i)
            }
        }
    }

    /// Removes the playlist; returns it and where it was, for Undo.
    @discardableResult
    func delete(_ id: UUID) -> (mix: Mix, index: Int)? {
        guard let i = index(id) else { return nil }
        let mix = mixes.remove(at: i)
        // After its last change, so the removal wins over it everywhere and counts as newer than the version the hub has.
        removed[id] = Mix.later(than: mix.updated)
        saveRemoved()
        keep(KeptMix.deleting(mix, in: kept))
        save()
        return (mix, i)
    }

    /// Undo of `delete`: the playlist back where it was (newer than its removal, so the other devices get it back).
    func reinsert(_ mix: Mix, at index: Int) {
        guard self.index(mix.id) == nil else { return }
        // A version from before may have deleted it, and kept it without its own songs.
        var mix = OwnPlaylists.restored(mix, own[mix.id]) ?? mix
        mix.updated = Mix.later(than: max(mix.updated, removed[mix.id] ?? .distantPast))
        removed[mix.id] = nil
        saveRemoved()
        mixes.insert(mix, at: min(index, mixes.count))
        forgetDeleted([mix.id])
        save()
    }

    // MARK: Recently Deleted, earlier versions

    /// Deleted playlists that can still come back, the last deleted first.
    var recentlyDeleted: [KeptMix] { KeptMix.deleted(KeptMix.current(kept)).filter { index($0.mix.id) == nil } }

    /// Earlier versions of a playlist (replaced by another device's change or a backup), the newest first.
    func versions(of id: UUID) -> [KeptMix] { KeptMix.versions(of: id, in: KeptMix.current(kept)) }

    /// Recently Deleted › Restore: the playlist with its songs, on the other devices too.
    func restoreDeleted(_ entry: KeptMix) { reinsert(entry.mix, at: mixes.count) }

    /// Recently Deleted › Delete Now: gone for good, with its earlier versions.
    func deleteForGood(_ entries: [KeptMix]) {
        let ids = Set(entries.map(\.mix.id))
        keep(kept.filter { !ids.contains($0.mix.id) || index($0.mix.id) != nil })
    }

    /// Restore Earlier Version: name, description, cover and songs as they were then. What they replace is kept as an
    /// earlier version itself.
    func restoreVersion(_ entry: KeptMix) {
        guard let i = index(entry.mix.id) else { return }
        var mix = mixes[i]
        mix.title = entry.mix.title
        mix.about = entry.mix.about
        mix.cover = entry.mix.cover
        mix.tracks = entry.mix.tracks
        keep(KeptMix.replacing(mixes[i], with: mix, in: kept.filter { $0.id != entry.id }, fromHub: false))
        mixes[i] = mix
        touch(i)
    }

    private func forgetDeleted(_ ids: Set<UUID>) {
        guard kept.contains(where: { $0.reason == .deleted && ids.contains($0.mix.id) }) else { return }
        keep(kept.filter { $0.reason != .deleted || !ids.contains($0.mix.id) })
    }

    private func keep(_ list: [KeptMix]) {
        guard list != kept else { return }
        let before = KeptMix.apart(kept), now = KeptMix.apart(list)
        kept = list
        guard let url else { return }
        // Only the one that changed. The one with own songs isn't even made until there are any.
        if now.plain != before.plain { write(now.plain, to: Self.keptURL(for: url)) }
        if now.own != before.own { write(now.own, to: Self.keptURL(for: url, own: true)) }
    }

    private func write(_ list: [KeptMix], to file: URL) {
        guard !keptBlocked.contains(file) else { return }
        do {
            try SafeJSONFile.write(Mix.encoder.encode(list), to: file, options: [.completeFileProtectionUntilFirstUserAuthentication])
        } catch {
            NSLog("OpenMusic: couldn't save the deleted playlists: \(error.localizedDescription)")
        }
    }

    /// - Parameter own: the ones with songs from the listener's files, which a version from before can't read (`KeptMix.apart`).
    private static func keptURL(for url: URL, own: Bool = false) -> URL {
        url.deletingLastPathComponent().appendingPathComponent(own ? "mixes-kept-own.json" : "mixes-kept.json")
    }

    // MARK: From the hub

    /// Another device's version of a playlist (`OwnPlaylists.arrived`): taken when it is newer than this one (and than its
    /// removal here); one playlist from both, newer than either, when it was also changed here since the version both had, or
    /// lacks own songs without saying that they were taken out. That one goes back to the hub. What it replaces here is kept.
    /// - Parameters:
    ///   - gone: the own songs it says a listener took out.
    ///   - madeFrom, own, known, common, unseen: as for `OwnPlaylists.arrived`.
    /// - Returns: whether it was merged.
    @discardableResult
    func takeRemote(_ remote: Mix, gone: [String] = [], madeFrom: Int64? = nil, own isOwn: Bool = false, known: Int64 = 0, common: MixSnapshot? = nil,
                    unseen: MixMerge.Unseen = .nothing) -> Bool {
        let i = index(remote.id), removedAt = removed[remote.id]
        let arrived = OwnPlaylists.arrived(remote, gone: gone, madeFrom: madeFrom, own: isOwn, local: i.map { mixes[$0] }, entry: own[remote.id],
                                           known: known, common: common, unseen: unseen, removedAt: removedAt)
        let isTaken = Mix.takes(remote, over: i.map { mixes[$0] }, removedAt: removedAt)
        // What it says was taken out counts, whichever version stays, and also when the playlist isn't here.
        own[remote.id] = arrived.entry
        guard let next = arrived.mix else {
            if let url { writeOwn(beside: url) }
            return false
        }
        guard let i else {
            mixes.append(next)
            forgetDeleted([next.id])
            removed[next.id] = nil
            saveRemoved()
            // With own songs it didn't have, it goes back to the hub.
            save(notify: next.updated != remote.updated, arrived: true)
            return false
        }
        // Lost to a newer one here when both first met on a hub.
        if arrived.kind != .merge, !isTaken, known == 0, !isOwn, remote.version < mixes[i].version {
            keep(KeptMix.replacing(remote, with: mixes[i], in: kept, fromHub: false))
        }
        switch arrived.kind {
        case .newest where !isTaken:
            if let url { writeOwn(beside: url) }
        case .newest:
            let next = remote.withOwnSongs(of: mixes[i])
            keep(KeptMix.replacing(mixes[i], with: next, in: kept, fromHub: true))
            mixes[i] = next
            removed[next.id] = nil
            saveRemoved()
            save(notify: false, arrived: true)
        case .merge:
            // Nothing of this iPhone's to add (nor an own song taken out here that it doesn't tell of): just the other device's
            // version.
            let same = next.hasSameContent(as: remote) && next.pinned == remote.pinned && remote.version > mixes[i].version
                && Set(OwnPlaylists.toSend(arrived.entry, tracks: next.tracks) ?? []).isSubset(of: gone)
            let next = same ? remote.withOwnSongs(of: mixes[i]) : next
            keep(KeptMix.replacing(mixes[i], with: next, in: kept, fromHub: true))
            mixes[i] = next
            save(notify: !same, arrived: true)
        case .insert:
            mixes[i] = next
            save(notify: true, arrived: true)
        }
        return arrived.kind == .merge
    }

    /// Changes made here that are dated ahead of the hub's clock (this iPhone's is wrong) get the hub's time before they
    /// are sent (`Mix.version(_:after:hubNow:)`). `known`: the version of each playlist the hub has, by id.
    func correctDates(known: [String: Int64], hubNow: Int64) {
        var changed = false
        for i in mixes.indices {
            let last = known[mixes[i].id.uuidString] ?? 0
            let version = Mix.version(mixes[i].version, after: last, hubNow: hubNow)
            guard mixes[i].version > last, version != mixes[i].version else { continue }
            mixes[i].updated = Date(timeIntervalSince1970: TimeInterval(version))
            changed = true
        }
        if changed { save(notify: false) }
    }

    /// Another device deleted the playlist: it goes here too unless it was changed here after that.
    @discardableResult
    func removeRemote(_ id: UUID, at date: Date) -> Bool {
        if let i = index(id) {
            guard Mix.removal(at: date, removes: mixes[i]) else { return false }
            keep(KeptMix.deleting(mixes.remove(at: i), in: kept))
        }
        if (removed[id] ?? .distantPast) < date { removed[id] = date }
        saveRemoved()
        save(notify: false)
        return true
    }

    /// A restored backup's removals: they join these (the later date wins), so the hub doesn't bring those playlists
    /// back. A playlist that is here is left alone.
    func mergeRemoved(_ list: [UUID: Date]) {
        var changed = false
        for (id, date) in list where index(id) == nil && (removed[id] ?? .distantPast) < date {
            removed[id] = date
            changed = true
        }
        if changed { saveRemoved() }
    }

    private func saveRemoved() {
        guard url != nil else { return }
        // A month is enough for every device to hear of a removal.
        let cutoff = Date().addingTimeInterval(-30 * 86_400)
        // Nor can an older version bring the playlist back without its own songs then.
        for (id, date) in removed where date <= cutoff && index(id) == nil { own[id] = OwnPlaylists.Entry() }
        removed = removed.filter { $0.value > cutoff }
        UserDefaults.standard.set(Dictionary(uniqueKeysWithValues: removed.map { ($0.key.uuidString, $0.value.timeIntervalSince1970) }),
                                  forKey: Self.removedKey)
    }

    /// A restored backup: its playlists join these; one with the same id replaces the one here (which is kept as an
    /// earlier version). What that changes counts as changed now, like an Undo, so the other devices get it too instead
    /// of their version coming back.
    func restore(_ list: [Mix]) {
        for mix in list {
            var mix = mix
            let i = index(mix.id)
            if let i, mixes[i].hasSameContent(as: mix), mixes[i].pinned == mix.pinned { continue }
            mix.updated = Mix.later(than: max(mix.updated, i.map { mixes[$0].updated } ?? .distantPast, removed[mix.id] ?? .distantPast))
            if let i {
                keep(KeptMix.replacing(mixes[i], with: mix, in: kept, fromHub: false))
                mixes[i] = mix
            } else {
                mixes.append(mix)
                forgetDeleted([mix.id])
            }
            removed[mix.id] = nil
        }
        saveRemoved()
        save()
    }

    #if DEBUG
    /// Sample-data runs: replace everything without touching disk.
    func seed(_ list: [Mix]) {
        mixes = list
        noteOwn(byListener: false)
    }
    #endif

    // MARK: Private

    private func index(_ id: UUID) -> Int? { mixes.firstIndex { $0.id == id } }

    private func touch(_ i: Int) {
        // Later than the version the hub may have, even in the same second or with a clock that is behind.
        mixes[i].updated = Mix.later(than: mixes[i].updated)
        save()
    }

    /// Several changes one after the other: they are written and told once, at the end.
    func together(_ changes: () -> Void) {
        guard pending == nil else { return changes() }
        pending = (changed: false, notify: false)
        changes()
        let left = pending
        pending = nil
        if let left, left.changed { save(notify: left.notify) }
    }

    /// - Parameters:
    ///   - notify: the hub should get it.
    ///   - arrived: it came with another device's version, nobody did it here.
    private func save(notify: Bool = true, arrived: Bool = false) {
        noteOwn(byListener: notify && !arrived)
        if let pending {
            self.pending = (changed: true, notify: pending.notify || notify)
            return
        }
        if notify { onChange?() }
        onSaved?()
        // A file that couldn't be opened at launch is left as it is until the next one.
        guard let url, loadProblem?.savesBlocked != true else { return }
        // First: stopped in between, a song that was taken out is only still there.
        writeOwn(beside: url)
        let encoder = JSONEncoder()
        encoder.dateEncodingStrategy = .iso8601
        do {
            // Atomic, keeping the version it replaces as mixes.json.bak.
            try SafeJSONFile.write(encoder.encode(mixes), to: url, options: [.completeFileProtectionUntilFirstUserAuthentication])
        } catch {
            NSLog("OpenMusic: couldn't save playlists: \(error.localizedDescription)")
        }
    }
}

