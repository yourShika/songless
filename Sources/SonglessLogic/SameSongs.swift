import Foundation

// The same song more than once in a list, as Clean Up shows it and smart playlists count it.
// Port: windows/src/OpenMusic.Core/Library/SameSongs.cs; both run Fixtures/same-songs.json.

public enum SameSongs {
    /// Lengths this close are the same recording (services round and trim differently).
    public static let sameLength: TimeInterval = 3

    /// What a list holds more than once; places in the list, each group in its order.
    public struct Found: Hashable, Sendable {
        /// The same recording: on several services, or released twice.
        public var duplicates: [[Int]] = []
        /// The same song in different recordings (live, remix, another length): one place for each recording.
        public var versions: [[Int]] = []

        public var isEmpty: Bool { duplicates.isEmpty && versions.isEmpty }
    }

    public static func find(in tracks: [Track]) -> Found {
        let recordings = recordings(tracks)
        var found = Found(duplicates: recordings.filter { $0.count > 1 })
        // The recordings again, by the song's name alone.
        let names = recordings.map { name(tracks[$0[0]]) }
        var groups: [[Int]] = []
        var byBase: [String: [Int]] = [:]
        for (i, name) in names.enumerated() where name.isKnown {
            let known = byBase[name.base] ?? []
            if let group = known.first(where: { !names[groups[$0][0]].artists.isDisjoint(with: name.artists) }) {
                groups[group].append(i)
            } else {
                byBase[name.base, default: []].append(groups.count)
                groups.append([i])
            }
        }
        found.versions = groups.filter { $0.count > 1 }.map { $0.map { recordings[$0][0] } }
        return found
    }

    /// Every song of the list once, as the places where it is. Two remixes, parts or versions by name are two songs;
    /// one whose name or artist says nothing is alone.
    public static func recordings(_ tracks: [Track]) -> [[Int]] {
        var groups: [[Int]] = []
        var firsts: [(artists: Set<String>, duration: TimeInterval?)] = []
        var byKey: [String: [Int]] = [:]
        var byID: [String: Int] = [:]
        for (i, track) in tracks.enumerated() {
            if let group = byID[track.id] {
                groups[group].append(i)
                continue
            }
            let name = name(track)
            let length = track.duration.flatMap { $0 > 0 ? $0 : nil }
            let candidates = name.isKnown ? byKey[name.key] ?? [] : []
            let same = candidates.first { group in
                let first = firsts[group]
                guard !first.artists.isDisjoint(with: name.artists) else { return false }
                guard let a = first.duration, let b = length else { return true }
                return abs(a - b) <= sameLength
            }
            if let same {
                groups[same].append(i)
                byID[track.id] = same
            } else {
                if name.isKnown { byKey[name.key, default: []].append(groups.count) }
                byID[track.id] = groups.count
                groups.append([i])
                firsts.append((name.artists, length))
            }
        }
        return groups
    }

    /// The list with each song once across services (the library's songs): of a song on several services the copy worth
    /// most (`worth`; the first of them when equal) stands where the song is first, the other services named in
    /// `extra["alsoOn"]`. Copies on the kept one's own service stay rows of their own. C#: `SameSongs.OneRow`.
    public static func oneRow(_ tracks: [Track], worth: (Track) -> Int) -> [Track] {
        var put: [Int: Track] = [:]
        var gone = Set<Int>()
        for group in recordings(tracks) where group.count > 1 {
            let best = SameSongs.best(group) { worth(tracks[$0]) }
            var kept = tracks[best]
            let others = group.filter { $0 != best && tracks[$0].provider != kept.provider }
            guard !others.isEmpty else { continue }
            var also: [String] = (kept.extra["alsoOn"] ?? "").split(separator: ",").map(String.init)
            // A file of the listener's own that isn't the row isn't here: nothing to say of it.
            for place in others where !also.contains(tracks[place].provider.rawValue) && tracks[place].provider != kept.provider && tracks[place].provider != .local {
                also.append(tracks[place].provider.rawValue)
            }
            kept.extra["alsoOn"] = also.joined(separator: ",")
            CopyBook.shared.set(kept.id, others.map { tracks[$0] })
            let first = min(best, others.min() ?? best)
            gone.formUnion(others)
            gone.insert(best)
            gone.remove(first)
            put[first] = kept
        }
        return tracks.indices.compactMap { put[$0] ?? (gone.contains($0) ? nil : tracks[$0]) }
    }

    /// The songs of `more` that aren't a recording `have` holds already, each once (Autoplay's next songs). A stand-in is
    /// the song it plays for. C#: `SameSongs.NotAmong`.
    public static func notAmong(_ have: [Track], _ more: [Track]) -> [Track] {
        recordings((have + more).map(\.chosen)).filter { $0[0] >= have.count }.map { more[$0[0] - have.count] }
    }

    /// The later songs of a list that began as `oneRow` (its next pages): without those whose copy on another service is in
    /// `have`, or before them, and plays. Copies on the same service stay, as they stay rows. C#: `SameSongs.WithoutCopies`.
    /// - Parameter here: given without a connection: the ids of the songs on this device. One that is goes only for a copy that
    ///   is too.
    public static func withoutCopies(_ more: [Track], of have: [Track], here: Set<String> = []) -> [Track] {
        let all = have + more
        guard let service = more.first?.provider, all.contains(where: { $0.provider != service }) else { return more }
        var gone = Set<Int>()
        for group in recordings(all) where group.count > 1 {
            for (i, place) in group.enumerated() where place >= have.count {
                let isHere = here.contains(all[place].id)
                let isThere = group[..<i].contains {
                    !gone.contains($0) && all[$0].isPlayable && all[$0].provider != all[place].provider && (!isHere || here.contains(all[$0].id))
                }
                if isThere { gone.insert(place) }
            }
        }
        return more.indices.filter { !gone.contains(have.count + $0) }.map { more[$0] }
    }

    /// The ids of the songs `oneRow` leaves out, for what isn't shown as rows (downloads): nothing is noted for `copies(of:)`.
    /// C#: `SameSongs.LeftOut`.
    public static func leftOut(_ tracks: [Track], worth: (Track) -> Int) -> Set<String> {
        var ids = Set<String>()
        guard let service = tracks.first?.provider, tracks.contains(where: { $0.provider != service }) else { return ids }
        for group in recordings(tracks) where group.count > 1 {
            let kept = tracks[SameSongs.best(group) { worth(tracks[$0]) }]
            for place in group where tracks[place].provider != kept.provider { ids.insert(tracks[place].id) }
        }
        return ids
    }

    /// The songs on other services a row of `oneRow` stands for (by the kept song's id), as last shown: taking the row
    /// out of Liked Songs takes them out too, or it would be back on the next load, from another service.
    public static func copies(of track: Track) -> [Track] { CopyBook.shared.get(track.id) }

    /// How much a song is worth keeping (`best`): one that plays before all, then one that is on this device, then a liked
    /// one.
    /// - Parameter isFailed: it can't be played, whatever its service says of it: its download failed because of the song.
    public static func worth(_ track: Track, isDownloaded: Bool, isFailed: Bool, isLiked: Bool) -> Int {
        (plays(track, isDownloaded: isDownloaded, isFailed: isFailed) ? 4 : 0) + (isDownloaded ? 2 : 0) + (isLiked ? 1 : 0)
    }

    /// What is on this device plays, whatever became of it since.
    public static func plays(_ track: Track, isDownloaded: Bool, isFailed: Bool) -> Bool { isDownloaded || (track.isPlayable && !isFailed) }

    /// The place of the song to keep: the one worth most (`worth`), the first of them when several are.
    public static func best(_ places: [Int], worth: (Int) -> Int) -> Int {
        var best = places[0], most = worth(places[0])
        for place in places.dropFirst() {
            let value = worth(place)
            if value > most { (best, most) = (place, value) }
        }
        return best
    }

    /// Works the songs' names out ahead of time, off the main actor: `notAmong` with them is quick then. C#:
    /// `SameSongs.Learn`.
    public static func learn(_ songs: [Track]) {
        for song in songs { _ = name(song.chosen) }
    }

    fileprivate struct Name {
        var base: String
        /// The name and the kind of recording.
        var key: String
        var artists: Set<String>
        var isKnown: Bool { !base.isEmpty && !artists.isEmpty }
    }

    private static func name(_ track: Track) -> Name {
        let id = track.id
        if let known = NameBook.shared.name(id, of: track) { return known }
        let name = folded(track)
        NameBook.shared.set(id, track, name)
        return name
    }

    private static func folded(_ track: Track) -> Name {
        let parts = SongMatching.parts(SongMatching.ownName(track.title, artists: track.artists))
        let versions = parts.versions.map(\.rawValue).sorted().joined(separator: ",")
        let artists = track.artists.flatMap { SongMatching.Upload.split($0.name) + [$0.name] }
            .map { SongMatching.Upload.glued(SongMatching.words(SongMatching.Upload.fold($0))) }.filter { !$0.isEmpty }
        return Name(base: parts.base, key: parts.base + "|" + versions + "|" + parts.which, artists: Set(artists))
    }
}

/// Names by the song's id, as worked out last: that takes far longer than comparing them, and the same songs are compared
/// again and again (the queue for Autoplay, Liked Songs, Home).
private final class NameBook: @unchecked Sendable {
    static let shared = NameBook()
    private static let limit = 8000
    private let lock = NSLock()
    private var book: [String: (title: String, artists: [ArtistRef], name: SameSongs.Name)] = [:]

    func name(_ id: String, of track: Track) -> SameSongs.Name? {
        lock.lock(); defer { lock.unlock() }
        guard let known = book[id], known.title == track.title, known.artists.elementsEqual(track.artists, by: { $0.name == $1.name }) else { return nil }
        return known.name
    }

    func set(_ id: String, _ track: Track, _ name: SameSongs.Name) {
        lock.lock(); defer { lock.unlock() }
        if book.count >= Self.limit { book.removeAll() }
        book[id] = (track.title, track.artists, name)
    }
}

/// `SameSongs.copies(of:)`: what the last `oneRow` put behind each row it kept.
private final class CopyBook: @unchecked Sendable {
    static let shared = CopyBook()
    private let lock = NSLock()
    private var book: [String: [Track]] = [:]

    func set(_ id: String, _ copies: [Track]) {
        lock.lock(); defer { lock.unlock() }
        book[id] = copies
    }

    func get(_ id: String) -> [Track] {
        lock.lock(); defer { lock.unlock() }
        return book[id] ?? []
    }
}
