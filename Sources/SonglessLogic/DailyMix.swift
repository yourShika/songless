import Foundation

/// "Your Mix": one list of songs a day, over every service. About two thirds are songs the listener knows (heard lately,
/// liked, in their playlists), the rest are new ones from the radios of some of them. This is the part without a service:
/// which songs are taken, whose radios are asked, and the order. By chance, but the same day and the same songs always give
/// the same mix. Port: windows/src/OpenMusic.Core/Suggestions/DailyMix.cs, the same rules and the same chance.
public enum DailyMix {
    public static let size = 40
    /// New songs at most.
    public static let newSongs = 13
    /// With fewer songs the listener knows there is no mix yet.
    public static let minimum = 5
    /// So many radios are asked for new songs, one after the other.
    public static let seeds = 6
    static let perArtist = 3

    /// A song heard, and when.
    public struct Heard: Sendable {
        public var track: Track
        public var at: Date

        public init(track: Track, at: Date) {
            self.track = track
            self.at = at
        }
    }

    /// What is known on this device.
    public struct Source: Sendable {
        public var heard: [Heard]
        public var liked: [Track]
        /// The songs of the listener's own playlists.
        public var listed: [Track]

        public init(heard: [Heard] = [], liked: [Track] = [], listed: [Track] = []) {
            self.heard = heard
            self.liked = liked
            self.listed = listed
        }

        /// The songs the listener has or heard, by `ShuffleDiscovery.key`.
        public var keys: Set<String> {
            var keys = Set(heard.map { ShuffleDiscovery.key($0.track) })
            keys.formUnion(liked.map(ShuffleDiscovery.key))
            keys.formUnion(listed.map(ShuffleDiscovery.key))
            return keys
        }
    }

    /// The day a moment belongs to, as `2026-03-14`: a new one starts at four in the morning, so the mix doesn't change
    /// under somebody still listening at midnight.
    public static func day(_ date: Date, calendar: Calendar = .current) -> String {
        var gregorian = Calendar(identifier: .gregorian)
        gregorian.timeZone = calendar.timeZone
        let c = gregorian.dateComponents([.year, .month, .day], from: date.addingTimeInterval(-4 * 3600))
        return DayText.of(year: c.year ?? 0, month: c.month ?? 0, day: c.day ?? 0)
    }

    /// The known songs of `day`'s mix, as many as it could need, most wanted first: what is heard a lot these weeks, what is
    /// liked, and liked songs that weren't heard for a while. At most three of an artist while there are others.
    /// - Parameters:
    ///   - avoid: keys of yesterday's songs; they only come back when there is too little else.
    ///   - services: the services that can play here now.
    ///   - main: the service whose copy of a song is taken when it is known on several (Main Service).
    public static func familiar(_ source: Source, day: String, now: Date, avoid: Set<String> = [], blocks: SuggestionBlocks = SuggestionBlocks(),
                                services: Set<ProviderID>, main: ProviderID? = nil) -> [Track] {
        struct Song {
            var track: Track
            var last: Date?
            var plays = 0
            var isLiked = false
            var isListed = false
        }
        var songs: [String: Song] = [:]
        func take(_ listed: Track, _ change: (inout Song, Track) -> Void) {
            // Not the copy that played for it, unless only that one can play here now.
            let chosen = listed.chosen, track = services.contains(chosen.provider) ? chosen : listed
            guard fits(track), services.contains(track.provider), !blocks.blocks(track) else { return }
            let key = ShuffleDiscovery.key(track)
            var song = songs[key] ?? Song(track: track)
            if track.provider == main, song.track.provider != main { song.track = track }
            change(&song, track)
            songs[key] = song
        }
        for play in source.heard {
            take(play.track) { song, track in
                // As it was heard last, the main service's copy before the others.
                if song.last.map({ play.at > $0 }) ?? true {
                    if track.provider == main || song.track.provider != main { song.track = track }
                    song.last = play.at
                }
                if now.timeIntervalSince(play.at) < 30 * 86400 { song.plays += 1 }
            }
        }
        for track in source.liked { take(track) { song, _ in song.isLiked = true } }
        for track in source.listed { take(track) { song, _ in song.isListed = true } }

        func weight(_ song: Song) -> Int {
            var weight = 1 + min(song.plays, 8) * 2
            if song.isLiked { weight += 5 }
            if song.isListed { weight += 2 }
            let days = song.last.map { now.timeIntervalSince($0) / 86400 }
            if let days, days < 180 { weight += 2 }
            if song.isLiked, days.map({ $0 > 60 }) ?? true { weight += 3 }
            return weight
        }
        var pool = songs.map { (key: $0.key, track: $0.value.track, weight: weight($0.value)) }.sorted { $0.key < $1.key }
        let others = pool.filter { !avoid.contains($0.key) }
        if others.count >= size - newSongs { pool = others }

        var chance = DayChance(day)
        var total = pool.reduce(0) { $0 + $1.weight }
        var picked: [Track] = [], spare: [Track] = []
        var artists: [String: Int] = [:]
        while picked.count < size, !pool.isEmpty {
            var at = chance.next(total), index = 0
            while at >= pool[index].weight {
                at -= pool[index].weight
                index += 1
            }
            let song = pool.remove(at: index)
            total -= song.weight
            let artist = self.artist(song.track)
            if artists[artist, default: 0] < perArtist {
                artists[artist, default: 0] += 1
                picked.append(song.track)
            } else {
                spare.append(song.track)
            }
        }
        return Array((picked + spare).prefix(size))
    }

    /// The known songs when only some services are shown (Only This Service), and the services the new ones may come from. Too
    /// few for a whole mix, the songs of the other services that play here fill it up, after the shown ones; the new ones stay
    /// the shown services', unless nothing at all is known of those.
    /// - Parameters:
    ///   - shown: the services whose music is suggested.
    ///   - playing: every service that can play here now.
    public static func familiar(_ source: Source, day: String, now: Date, avoid: Set<String> = [], blocks: SuggestionBlocks = SuggestionBlocks(),
                                shown: Set<ProviderID>, playing: Set<ProviderID>, main: ProviderID? = nil) -> (songs: [Track], newFrom: Set<ProviderID>) {
        let songs = familiar(source, day: day, now: now, avoid: avoid, blocks: blocks, services: shown, main: main)
        guard songs.count < size - newSongs, !playing.isSubset(of: shown) else { return (songs, shown) }
        let keys = Set(songs.map(ShuffleDiscovery.key))
        let others = familiar(source, day: day, now: now, avoid: avoid, blocks: blocks, services: playing, main: main)
            .filter { !keys.contains(ShuffleDiscovery.key($0)) }
        return (Array((songs + SameSongs.notAmong(songs, others)).prefix(size)), songs.isEmpty ? playing : shown)
    }

    /// Whose radios bring the new songs: the most wanted known songs, one per artist, the services by turns.
    /// - Parameter services: the services that can be asked now.
    public static func seeds(from familiar: [Track], services: Set<ProviderID>) -> [Track] {
        var artists: Set<String> = []
        let fit = familiar.filter { services.contains($0.provider) && artists.insert(artist($0)).inserted }
        var order: [ProviderID] = []
        for track in fit where !order.contains(track.provider) { order.append(track.provider) }
        var lists = order.map { service in fit.filter { $0.provider == service }[...] }
        var out: [Track] = []
        while out.count < seeds, lists.contains(where: { !$0.isEmpty }) {
            for i in lists.indices where out.count < seeds {
                if let next = lists[i].popFirst() { out.append(next) }
            }
        }
        return out
    }

    public struct Result: Sendable, Equatable {
        public var tracks: [Track]
        /// The ids of the new ones.
        public var fresh: [String]
    }

    /// The mix: two known songs, then a new one, and so on; with little history as many new ones as known ones. The same
    /// artist never twice in a row while there is another song. Nil when there is too little to make one.
    /// - Parameters:
    ///   - known: what the listener has or heard (`Source.keys`) and yesterday's songs: none of it is new.
    ///   - radios: what the radios of `seeds` brought.
    public static func arrange(_ familiar: [Track], radios: [[Track]], known: Set<String>, day: String, blocks: SuggestionBlocks = SuggestionBlocks(),
                               services: Set<ProviderID>) -> Result? {
        guard familiar.count >= minimum else { return nil }
        var discovery = ShuffleDiscovery()
        for radio in radios {
            _ = discovery.add(radio.filter { services.contains($0.provider) && !blocks.blocks($0) && !known.contains(ShuffleDiscovery.key($0)) })
        }
        let wanted = min(newSongs, familiar.count)
        var fresh: [Track] = []
        while fresh.count < wanted, let next = discovery.take(before: fresh.last, after: nil, queue: familiar, heard: []) { fresh.append(next) }

        var waiting = Array(familiar.prefix(size - fresh.count))
        var chance = DayChance(day + " order")
        for i in waiting.indices.reversed() where i > 0 { waiting.swapAt(i, chance.next(i + 1)) }
        // So many known ones between two new ones.
        let gap = fresh.isEmpty ? Int.max : max(1, min(2, waiting.count / fresh.count))
        var tracks: [Track] = []
        func next(_ list: inout [Track]) {
            let last = tracks.last.map(artist)
            tracks.append(list.remove(at: list.firstIndex { artist($0) != last } ?? 0))
        }
        var new = fresh, since = 0
        while !waiting.isEmpty || !new.isEmpty {
            if !new.isEmpty, since >= gap || waiting.isEmpty {
                next(&new)
                since = 0
            } else {
                next(&waiting)
                since += 1
            }
        }
        return Result(tracks: tracks, fresh: fresh.map(\.id))
    }

    /// Something to play in a mix of songs: not an hour's set, not a jingle, and more than a name from an import.
    static func fits(_ track: Track) -> Bool {
        track.isPlayable && !track.isNameOnly && !(track.duration.map { $0 < 45 || $0 > 720 } ?? false)
    }

    private static func artist(_ track: Track) -> String { SongMatching.normalize(track.artists.first?.name ?? "") }
}

/// Your Mix once more on its day: the listener changed the Main Service, and the day's mix has songs that isn't showing. Once
/// for each change, and only in place of the mix that was there then: one that came from another device since stays, so two
/// devices never replace each other's by turns. Port: windows/src/OpenMusic.Core/Suggestions/DailyMix.cs.
public struct DailyMixAgain: Sendable {
    private struct Written: Equatable, Sendable {
        var day: String
        var at: Int64
    }
    private var wanted: Written?
    private var last: (mix: Written, choice: MainService)?

    public init() {}

    /// The listener chose `choice`.
    /// - Parameters:
    ///   - at: when the day's mix was written; nil: there is none yet.
    ///   - mix: its songs.
    public mutating func changed(to choice: MainService, day: String, at: Int64?, mix: [Track]) {
        wanted = at.map { Written(day: day, at: $0) }
        // One made here for the same choice couldn't do without the others' songs.
        if let last, last.mix == wanted, last.choice == choice { wanted = nil }
        if mix.allSatisfy({ choice.shows($0.provider) }) { wanted = nil }
    }

    /// The mix written at `at` is to be replaced.
    public func isWanted(day: String, at: Int64?) -> Bool { wanted != nil && at.map { Written(day: day, at: $0) } == wanted }

    /// The day's mix was made here, for `choice`.
    public mutating func made(for choice: MainService, day: String, at: Int64?) {
        wanted = nil
        last = at.map { (Written(day: day, at: $0), choice) }
    }
}

/// Chance that is the same for the same text on every device (SplitMix64).
struct DayChance {
    private var state: UInt64

    init(_ text: String) {
        // FNV-1a
        state = 0xcbf2_9ce4_8422_2325
        for byte in text.utf8 { state = (state ^ UInt64(byte)) &* 0x100_0000_01b3 }
    }

    /// 0 ..< `bound`.
    mutating func next(_ bound: Int) -> Int {
        state &+= 0x9e37_79b9_7f4a_7c15
        var z = state
        z = (z ^ (z >> 30)) &* 0xbf58_476d_1ce4_e5b9
        z = (z ^ (z >> 27)) &* 0x94d0_49bb_1331_11eb
        z ^= z >> 31
        return Int(z % UInt64(max(1, bound)))
    }
}

/// Days as `2026-03-14`: they compare as text, and count.
public enum DayText {
    static func of(year: Int, month: Int, day: Int) -> String {
        func two(_ n: Int) -> String { n < 10 ? "0\(n)" : "\(n)" }
        return "\(String(repeating: "0", count: max(0, 4 - String(year).count)))\(year)-\(two(month))-\(two(day))"
    }

    /// Days since 1970, nil when `text` doesn't start with a whole date (a service that only says the year).
    public static func number(_ text: String) -> Int? {
        let parts = text.prefix(10).split(separator: "-", omittingEmptySubsequences: false)
        guard parts.count == 3, parts[0].count == 4, parts[1].count == 2, parts[2].count == 2,
              let y = Int(parts[0]), let m = Int(parts[1]), let d = Int(parts[2]), y > 0, (1...12).contains(m), (1...31).contains(d) else { return nil }
        // Days from the civil date (Howard Hinnant).
        let year = m <= 2 ? y - 1 : y
        let era = year / 400, ofEra = year - era * 400
        let ofYear = (153 * (m + (m > 2 ? -3 : 9)) + 2) / 5 + d - 1
        return era * 146_097 + ofEra * 365 + ofEra / 4 - ofEra / 100 + ofYear - 719_468
    }
}
