import Foundation

/// Shuffle & Discover: after every one or two songs of the shuffled queue comes one that isn't in it but fits it. The
/// songs come from the radios of the queue's own songs (never at random); the more of those radios name a song, the
/// better it fits. This is the part without a player: which songs to take and where they go (`PlayerController` asks for
/// the radios and puts them in). The C# twin is `ShuffleDiscovery` in windows/src/OpenMusic.Core/Playback.
public struct ShuffleDiscovery: Sendable {
    /// What a place in Up Next holds.
    public enum Place: Sendable, Hashable {
        /// A song of the album or playlist, or one Autoplay added after them.
        case own
        /// Added with Play Next or Add to Queue: discoveries never go between those, and they don't count.
        case queued
        case discovery
    }

    /// Discoveries kept ready in Up Next.
    public static let ahead = 3
    /// Songs taken from one radio before another song's is asked, so the picks follow the whole queue.
    public static let perRadio = 3

    private struct Candidate {
        var track: Track
        var votes: Int
        var rank: Int
    }

    private var candidates: [String: Candidate] = [:]
    private var taken: Set<String> = []
    private var takenSinceRadio = 0
    private var asked: Set<String> = []

    public init() {}

    /// The same song however it was uploaded: its title without extras, and its first artist.
    public static func key(_ track: Track) -> String {
        SongMatching.normalize(track.title) + "|" + SongMatching.normalize(track.artists.first?.name ?? "")
    }

    /// Where discoveries go in Up Next: before these offsets, each after one or two own songs.
    /// - Parameters:
    ///   - since: own songs since the last discovery, the current one included.
    ///   - gap: songs until the next discovery (one or two, by chance).
    public static func spots(in upNext: [Place], since: Int, gap: () -> Int) -> [Int] {
        var spots: [Int] = []
        var since = since, ready = 0, target = gap()
        for (offset, place) in upNext.enumerated() {
            if ready >= ahead { break }
            if place == .discovery {
                ready += 1
                since = 0
                target = gap()
            } else if place == .own {
                // A discovery already waiting after this song stays the next one.
                let next = upNext.dropFirst(offset + 1).first
                if since >= target, since >= 2 || next != .discovery {
                    spots.append(offset)
                    ready += 1
                    since = 0
                    target = gap()
                }
                since += 1
            }
        }
        return spots
    }

    /// True when the songs known so far have served enough places, or there are none.
    public var wantsRadio: Bool { candidates.isEmpty || takenSinceRadio >= Self.perRadio }

    /// Drops the songs `unwanted` names from what radios brought so far (they aren't to be suggested any more).
    public mutating func forget(where unwanted: (Track) -> Bool) {
        candidates = candidates.filter { !unwanted($0.value.track) }
    }

    /// The first of `seeds` whose radio wasn't asked yet, and remembers it as asked. Nil when all were; they may be
    /// asked again after that. A copy that came into the queue since is the song it plays for.
    public mutating func nextSeed(_ seeds: some Sequence<Track>) -> Track? {
        if let seed = seeds.first(where: { !asked.contains($0.settingsID) }) {
            asked.insert(seed.settingsID)
            return seed
        }
        asked.removeAll()
        return nil
    }

    /// Takes in a song's radio. Returns how many of its songs can be taken (not too short or long for a song).
    @discardableResult
    public mutating func add(_ radio: [Track]) -> Int {
        var usable = 0
        var seen: Set<String> = []
        for (rank, track) in radio.enumerated() where track.isPlayable {
            if let length = track.duration, length < 45 || length > 720 { continue }
            let key = Self.key(track)
            guard !taken.contains(key), seen.insert(key).inserted else { continue }
            usable += 1
            if var known = candidates[key] {
                known.votes += 1
                known.rank = min(known.rank, rank)
                candidates[key] = known
            } else {
                candidates[key] = Candidate(track: track, votes: 1, rank: rank)
            }
        }
        if usable > 0 { takenSinceRadio = 0 }
        return usable
    }

    /// The best song for a place between `before` and `after`, or nil when none is left. Never one in `queue` or
    /// `heard`, and one by another artist than its neighbors if there is one.
    public mutating func take(before: Track?, after: Track?, queue: [Track], heard: [Track]) -> Track? {
        let known = queue + heard
        let keys = Set(known.map(Self.key)), ids = Set(known.map(\.id))
        candidates = candidates.filter { !keys.contains($0.key) && !ids.contains($0.value.track.id) }
        let names = [before, after].compactMap { $0?.artists.first?.name }
        let neighbors = Set(names.map { SongMatching.normalize($0) })
        var best: (key: String, score: Int)?
        for (key, candidate) in candidates {
            let artist = SongMatching.normalize(candidate.track.artists.first?.name ?? "")
            let score = candidate.votes * 20 - candidate.rank - (neighbors.contains(artist) ? 100 : 0)
            if let top = best, top.score > score || (top.score == score && top.key < key) { continue }
            best = (key, score)
        }
        guard let best, let track = candidates.removeValue(forKey: best.key)?.track else { return nil }
        taken.insert(best.key)
        takenSinceRadio += 1
        return track
    }
}
