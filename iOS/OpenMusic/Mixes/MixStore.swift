import Foundation
import OpenMusicCore

/// A playlist kept by OpenMusic itself on this iPhone. Unlike a YouTube Music or Spotify playlist it can hold songs
/// from both services side by side; each song still plays through its own service.
struct Mix: Identifiable, Hashable, Codable, Sendable {
    var id: UUID
    var title: String
    var tracks: [Track]
    var created: Date
    var updated: Date
    /// The listener's own words about it, under the title.
    var about: String?
    /// A cover the listener picked: a square JPEG of at most 600 px (shared with the other devices).
    var cover: Data?
    /// Pinned to the top of Library, in the order pinned. Nil: not pinned.
    var pinned: Date?

    init(id: UUID = UUID(), title: String, tracks: [Track] = [], created: Date = Date()) {
        self.id = id
        self.title = title
        self.tracks = tracks
        self.created = created
        self.updated = created
    }

    /// What "Playing from …" shows and what marks the mix as the one playing.
    var context: PlaybackContext { PlaybackContext(kind: .playlist, id: "mix:\(id.uuidString)", title: title) }

    /// The playlist as text to share: its name, then one line per song, "Title — Artist" and the song's link.
    var shareText: String {
        let lines = tracks.map { track in
            let name = track.artists.isEmpty ? track.title : "\(track.title) — \(track.artistLine)"
            return track.webURL.map { "\(name) \($0.absoluteString)" } ?? name
        }
        return ([title, ""] + lines).joined(separator: "\n")
    }

    /// "12 songs · YouTube Music and Spotify", "… · YouTube Music, Spotify and SoundCloud", in the language picked
    /// in Settings.
    var summary: String {
        let count = tracks.count == 1 ? String(localized: "1 song", bundle: .app)
            : String(localized: "\(tracks.count) songs", bundle: .app)
        let services = ProviderID.allCases.filter { id in tracks.contains { $0.provider == id } }.map(\.displayName)
        guard !services.isEmpty else { return count }
        return count + " · " + services.formatted(.list(type: .and).locale(AppLanguage.locale))
    }
}

/// The listener's own playlists, saved as JSON in Application Support. Sample-data runs keep theirs in memory.
@MainActor
@Observable
final class MixStore {
    private(set) var mixes: [Mix] = []
    @ObservationIgnored private let url: URL?
    /// Playlists deleted here, and when: the hub passes the removal on to the other devices.
    @ObservationIgnored private(set) var removed: [UUID: Date] = [:]
    /// After every change made here (the hub sends it on).
    @ObservationIgnored var onChange: (@MainActor () -> Void)?
    /// After every change, also ones from the hub (Keep Downloaded fetches new songs).
    @ObservationIgnored var onSaved: (@MainActor () -> Void)?
    /// What went wrong reading mixes.json at launch (damaged and set aside, partly read, taken from mixes.json.bak), for
    /// the notice. Nil when it read fine or there was none.
    @ObservationIgnored private(set) var loadProblem: SafeJSONFile.Problem? = nil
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
        // A playlist that can't be read is left out and the others load; a file that can't be read at all is set aside
        // and the last good version (mixes.json.bak) used instead. Nothing is written over unseen (SafeJSONFile).
        let read = SafeJSONFile.read(url) { data in try MixStore.decode(data) }
        mixes = read.value ?? []
        loadProblem = read.problem
        // Partly read: what was read is written back at once (the file as it was is kept aside), so the next launch reads
        // a clean file instead of copying it aside and telling again.
        if let problem = read.problem, problem.partlyRead, !problem.savesBlocked { save(notify: false) }
    }

    /// The playlists in mixes.json; one that can't be read is left out and counted. Throws when it isn't a list at all.
    private static func decode(_ data: Data) throws -> (value: [Mix], skipped: Int) {
        let decoder = JSONDecoder()
        decoder.dateDecodingStrategy = .iso8601
        let entries = try decoder.decode([LenientMix].self, from: data)
        let list = entries.compactMap(\.mix)
        return (list, entries.count - list.count)
    }

    func mix(_ id: UUID) -> Mix? { mixes.first { $0.id == id } }

    /// Pinned first (in the order pinned), then newest first, in Library.
    var sorted: [Mix] {
        mixes.sorted { a, b in
            switch (a.pinned, b.pinned) {
            case let (x?, y?): x < y
            case (.some, nil): true
            case (nil, .some): false
            case (nil, nil): a.updated > b.updated
            }
        }
    }

    @discardableResult
    func create(title: String, tracks: [Track] = []) -> Mix {
        let name = title.trimmingCharacters(in: .whitespacesAndNewlines)
        let mix = Mix(title: name.isEmpty ? "New Playlist" : name, tracks: Self.unique(tracks))
        mixes.append(mix)
        save()
        return mix
    }

    /// Adds songs the mix doesn't have yet, at the end. Returns how many were added.
    @discardableResult
    func add(_ tracks: [Track], to id: UUID) -> Int {
        guard let i = index(id) else { return 0 }
        var seen = Set(mixes[i].tracks.map(\.id))
        let fresh = tracks.filter { seen.insert($0.id).inserted }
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

    func move(from source: IndexSet, to destination: Int, in id: UUID) {
        guard let i = index(id) else { return }
        var tracks = mixes[i].tracks
        let moving = source.sorted().map { tracks[$0] }
        let before = source.filter { $0 < destination }.count
        for offset in source.sorted(by: >) { tracks.remove(at: offset) }
        tracks.insert(contentsOf: moving, at: max(0, min(tracks.count, destination - before)))
        mixes[i].tracks = tracks
        touch(i)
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
        mixes[i].pinned = pinned ? Date() : nil
        touch(i)
    }

    /// Removes the playlist; returns it and where it was, for Undo.
    @discardableResult
    func delete(_ id: UUID) -> (mix: Mix, index: Int)? {
        guard let i = index(id) else { return nil }
        let mix = mixes.remove(at: i)
        removed[id] = Date()
        saveRemoved()
        save()
        return (mix, i)
    }

    /// Undo of `delete`: the playlist back where it was (newer than its removal, so the other devices get it back).
    func reinsert(_ mix: Mix, at index: Int) {
        guard self.index(mix.id) == nil else { return }
        var mix = mix
        mix.updated = Date()
        removed[mix.id] = nil
        saveRemoved()
        mixes.insert(mix, at: min(index, mixes.count))
        save()
    }

    // MARK: From the hub

    /// Another device's version of a playlist: taken when it is newer than this one (and than its removal here).
    /// Returns whether it was.
    @discardableResult
    func applyRemote(_ mix: Mix) -> Bool {
        if let gone = removed[mix.id], gone >= mix.updated { return false }
        if let i = index(mix.id) {
            guard mix.updated > mixes[i].updated else { return false }
            mixes[i] = mix
        } else {
            mixes.append(mix)
        }
        removed[mix.id] = nil
        saveRemoved()
        save(notify: false)
        return true
    }

    /// Another device deleted the playlist: it goes here too unless it was changed here after that.
    @discardableResult
    func removeRemote(_ id: UUID, at date: Date) -> Bool {
        if let i = index(id) {
            guard mixes[i].updated <= date else { return false }
            mixes.remove(at: i)
        }
        if (removed[id] ?? .distantPast) < date { removed[id] = date }
        saveRemoved()
        save(notify: false)
        return true
    }

    private func saveRemoved() {
        guard url != nil else { return }
        // A month is enough for every device to hear of a removal.
        let cutoff = Date().addingTimeInterval(-30 * 86_400)
        removed = removed.filter { $0.value > cutoff }
        UserDefaults.standard.set(Dictionary(uniqueKeysWithValues: removed.map { ($0.key.uuidString, $0.value.timeIntervalSince1970) }),
                                  forKey: Self.removedKey)
    }

    /// A restored backup: its playlists join these; one with the same id replaces the one here.
    func restore(_ list: [Mix]) {
        for mix in list {
            if let i = index(mix.id) { mixes[i] = mix } else { mixes.append(mix) }
        }
        save()
    }

    #if DEBUG
    /// Sample-data runs: replace everything without touching disk.
    func seed(_ list: [Mix]) { mixes = list }
    #endif

    // MARK: Private

    private func index(_ id: UUID) -> Int? { mixes.firstIndex { $0.id == id } }

    private func touch(_ i: Int) {
        mixes[i].updated = Date()
        save()
    }

    private static func unique(_ tracks: [Track]) -> [Track] {
        var seen = Set<String>()
        return tracks.filter { seen.insert($0.id).inserted }
    }

    private func save(notify: Bool = true) {
        if notify { onChange?() }
        onSaved?()
        // A file that couldn't be opened at launch is left as it is until the next one.
        guard let url, loadProblem?.savesBlocked != true else { return }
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

/// A playlist in mixes.json, or nil when that entry can't be read (the others still load).
private struct LenientMix: Decodable {
    let mix: Mix?

    init(from decoder: any Decoder) throws {
        mix = try? Mix(from: decoder)
    }
}
