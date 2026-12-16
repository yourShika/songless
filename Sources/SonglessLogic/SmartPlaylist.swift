import Foundation

// Smart playlists: a Songless playlist that fills itself by rules (collection `rule`, hub/PROTOCOL.md 7a). What the rules
// find, worked out from what Songless knows; nothing is asked anywhere.
// Port: windows/src/OpenMusic.Core/Library/SmartPlaylist.cs; both run Fixtures/smart-playlists.json.

/// The rules of one smart playlist, as the hub and the backup carry them. The id is the playlist's.
public struct SmartRules: Codable, Hashable, Sendable {
    public enum Kind: String, CaseIterable, Sendable {
        /// Played at least `count` times in the last `days` days (`not`: fewer times).
        case played
        /// Not played in the last `days` days (or never).
        case unheard
        /// Played around this day a year (365 days) ago: at most `days` days before or after it.
        case yearAgo
        case liked, artist, service
        /// Seconds, `from` to `to`.
        case length
        /// Beats per minute, `from` to `to`. Only songs that were measured.
        case tempo
        /// New to Songless in the last `days` days (`not`: longer ago).
        case added
        case downloaded, title
        /// The key on the Camelot wheel, `text` as "8A" (`count` 1: and the keys that go with it). Only songs that were
        /// measured (`SongTraits`).
        case key
        /// Energy 0...100 (`SongTraits.energy`), `from` to `to`. Only songs that were measured.
        case energy
    }

    public enum Order: String, CaseIterable, Sendable {
        case mostPlayed, newest
        /// The song not heard the longest first.
        case longestUnheard
        /// Mixed up anew each day, and the same all day on every device.
        case random
        case tempo
    }

    public struct Rule: Codable, Hashable, Sendable {
        /// A `Kind`, or one of a later version of Songless.
        public var kind: String
        public var days: Int?
        public var count: Int?
        public var text: String?
        public var from: Double?
        public var to: Double?
        /// The opposite.
        public var not: Bool?

        public init(_ kind: Kind, days: Int? = nil, count: Int? = nil, text: String? = nil, from: Double? = nil, to: Double? = nil, not: Bool? = nil) {
            self.kind = kind.rawValue
            self.days = days
            self.count = count
            self.text = text
            self.from = from
            self.to = to
            self.not = not
        }

        public init(from decoder: any Decoder) throws {
            let c = try decoder.container(keyedBy: CodingKeys.self)
            kind = try c.decode(String.self, forKey: .kind)
            days = c.whole(.days, most: 36_500)
            count = c.whole(.count, most: 1_000_000)
            text = try? c.decodeIfPresent(String.self, forKey: .text)
            from = c.real(.from)
            to = c.real(.to)
            not = try? c.decodeIfPresent(Bool.self, forKey: .not)
        }

        /// Filled in so far that it says something. The others are left out.
        public var isComplete: Bool {
            switch Kind(rawValue: kind) {
            case .unheard?, .added?, .yearAgo?: (days ?? 0) > 0
            case .artist?, .service?, .title?: !(text ?? "").trimmingCharacters(in: .whitespaces).isEmpty
            case .length?, .tempo?, .energy?: from != nil || to != nil
            case .key?: SongTraits.key(camelot: text ?? "") != nil
            case .played?, .liked?, .downloaded?: true
            case nil: false
            }
        }
    }

    /// Every rule has to fit, or any one of them.
    public var all: Bool
    public var rules: [Rule]
    /// An `Order`, or one of a later version.
    public var order: String
    /// At most so many songs, or minutes (`unit`). None: `SmartPlaylist.mostSongs` songs.
    public var limit: Int?
    /// "minutes", else songs.
    public var unit: String?
    /// Songs the listener took out: they don't come back.
    public var without: [String]?
    /// When the songs were last found, unix ms: whoever wrote that keeps the playlist up to date in the background.
    public var filled: Int64?

    public init(all: Bool = true, rules: [Rule] = [], order: Order = .mostPlayed, limit: Int? = 100, inMinutes: Bool = false) {
        self.all = all
        self.rules = rules
        self.order = order.rawValue
        self.limit = limit
        unit = inMinutes ? "minutes" : nil
    }

    public init(from decoder: any Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        all = (try? c.decodeIfPresent(Bool.self, forKey: .all)) ?? true
        rules = try c.decode([Rule].self, forKey: .rules)
        order = (try? c.decodeIfPresent(String.self, forKey: .order)) ?? Order.mostPlayed.rawValue
        limit = c.whole(.limit, most: 1_000_000)
        unit = try? c.decodeIfPresent(String.self, forKey: .unit)
        without = try? c.decodeIfPresent([String].self, forKey: .without)
        filled = c.real(.filled).map { Int64($0) }
    }

    public var isInMinutes: Bool { unit == "minutes" }

    /// False: a later version of Songless wrote rules this one doesn't know. The songs stay as that one found them.
    public var isUnderstood: Bool { Order(rawValue: order) != nil && rules.allSatisfy { Kind(rawValue: $0.kind) != nil } }

    /// Whether `other` finds the same songs: the same rules, whenever they were filled.
    public func asksTheSame(as other: SmartRules) -> Bool {
        var a = self, b = other
        (a.filled, b.filled) = (nil, nil)
        return a == b
    }

    /// Songs taken out by hand stay out, at most so many (the first ones are forgotten).
    public static let mostLeftOut = 1000

    public mutating func leaveOut(_ ids: [String]) {
        var list = without ?? []
        for id in ids where !list.contains(id) { list.append(id) }
        without = list.isEmpty ? nil : Array(list.suffix(Self.mostLeftOut))
    }

    /// Undo of `leaveOut`.
    public mutating func takeBack(_ ids: [String]) {
        let list = (without ?? []).filter { !ids.contains($0) }
        without = list.isEmpty ? nil : list
    }
}

private extension KeyedDecodingContainer {
    /// A number that can be counted with: whatever another app or an edited backup wrote there (`SharedLedger.real`).
    func real(_ key: Key) -> Double? {
        guard let value = try? decodeIfPresent(Double.self, forKey: key), value.isFinite, abs(value) <= 9_000_000_000_000_000 else { return nil }
        return value
    }

    func whole(_ key: Key, most: Int) -> Int? { real(key).map { Int(min(Double(most), max(0, $0))) } }
}

/// What Songless knows about one song, for the rules.
public struct SmartSong: Sendable {
    public var track: Track
    /// When it played, unix seconds, oldest first.
    public var plays: [Int64]
    public var isLiked: Bool
    public var isDownloaded: Bool
    /// When it was new to Songless (unix seconds), when that is known.
    public var added: Int64?
    /// Its tempo, once measured.
    public var bpm: Double?
    /// Its key and energy, once measured (`SongTraits`).
    public var key: Int?
    public var energy: Double?

    public init(_ track: Track, plays: [Int64] = [], isLiked: Bool = false, isDownloaded: Bool = false, added: Int64? = nil, bpm: Double? = nil,
                key: Int? = nil, energy: Double? = nil) {
        self.key = key
        self.energy = energy
        self.track = track
        self.plays = plays
        self.isLiked = isLiked
        self.isDownloaded = isDownloaded
        self.added = added
        self.bpm = bpm
    }
}

/// Every song the rules choose from. Built once (it compares all songs), then asked as often as the rules change.
public struct SmartPool: Sendable {
    /// One recording: what is known about it from all its copies, and the copies.
    struct Entry: Sendable {
        var facts: SmartSong
        var copies: [Copy]
    }

    struct Copy: Sendable {
        var track: Track
        /// Which copy is taken when the rules leave the choice: a downloaded one, a liked one, the one played most.
        var worth: Int
        var title: String
        var artists: [String]
    }

    let entries: [Entry]
    public var count: Int { entries.count }

    /// Every artist there is a song of, the one with the most songs first.
    public var artists: [String] {
        var counts: [String: Int] = [:]
        for entry in entries { for artist in entry.facts.track.artists where !artist.name.isEmpty { counts[artist.name, default: 0] += 1 } }
        return counts.sorted { $0.value != $1.value ? $0.value > $1.value : $0.key < $1.key }.map(\.key)
    }

    public init(_ songs: [SmartSong]) {
        let playable = songs.filter { $0.track.isPlayable && !$0.track.isNameOnly }
        entries = SameSongs.recordings(playable.map(\.track)).map { places in
            let same = places.map { playable[$0] }
            var facts = same[0]
            for song in same.dropFirst() {
                facts.plays += song.plays
                facts.isLiked = facts.isLiked || song.isLiked
                facts.isDownloaded = facts.isDownloaded || song.isDownloaded
                facts.added = [facts.added, song.added].compactMap { $0 }.min()
                facts.bpm = facts.bpm ?? song.bpm
                facts.key = facts.key ?? song.key
                facts.energy = facts.energy ?? song.energy
            }
            if same.count > 1 { facts.plays.sort() }
            var seen = Set<String>()
            return Entry(facts: facts, copies: same.filter { seen.insert($0.track.id).inserted }.map { song in
                Copy(track: song.track, worth: (song.isDownloaded ? 2_000_000 : 0) + (song.isLiked ? 1_000_000 : 0) + min(999_999, song.plays.count),
                     title: SmartPlaylist.fold(song.track.title), artists: song.track.artists.map { SmartPlaylist.fold($0.name) })
            })
        }
    }
}

public enum SmartPlaylist {
    /// More than that a playlist that fills itself doesn't hold.
    public static let mostSongs = 1000

    /// The songs the rules find, in their order.
    /// - Parameters:
    ///   - now: unix seconds.
    ///   - day: `day(_:calendar:)`, for the random order.
    ///   - seed: the playlist's id, so that two playlists aren't mixed alike.
    public static func find(_ rules: SmartRules, in pool: SmartPool, now: Int64, day: String, seed: String) -> [Track] {
        let asked = rules.rules.filter(\.isComplete).map { Asked($0) }
        guard rules.isUnderstood, !asked.isEmpty else { return [] }
        let without = Set(rules.without ?? [])
        // Most Played counts the plays the rules are about: "in the last 30 days" lists that month's favorites.
        func days(_ kind: SmartRules.Kind) -> Int? {
            rules.rules.filter { $0.kind == kind.rawValue && $0.not != true }.compactMap(\.days).filter { $0 > 0 }.min()
        }
        let since = days(.played).map { now - Int64($0) * 86_400 }
        let then = since == nil ? days(.yearAgo).map { yearAgo($0, now) } : nil

        var found: [Found] = []
        for entry in pool.entries {
            var best: SmartPool.Copy?
            for copy in entry.copies {
                guard !without.contains(copy.track.id) else {
                    // The song was taken out, not one copy of it.
                    best = nil
                    break
                }
                guard best.map({ copy.worth > $0.worth }) ?? true else { continue }
                let fits = rules.all ? asked.allSatisfy { $0.fits(copy, entry.facts, now) } : asked.contains { $0.fits(copy, entry.facts, now) }
                if fits { best = copy }
            }
            guard let best else { continue }
            found.append(Found(track: best.track, id: best.track.id, facts: entry.facts,
                               plays: then.map { plays(entry.facts.plays, in: $0) } ?? plays(entry.facts.plays, since: since)))
        }
        sort(&found, SmartRules.Order(rawValue: rules.order) ?? .mostPlayed, seed: day + "|" + seed + "|")
        return cut(found.map(\.track), rules)
    }

    struct Found {
        var track: Track
        var id: String
        var facts: SmartSong
        var plays: Int
        var lastPlay: Int64 { facts.plays.last ?? Int64.min }
    }

    private static func sort(_ found: inout [Found], _ order: SmartRules.Order, seed: String) {
        switch order {
        case .mostPlayed:
            found.sort { a, b in a.plays != b.plays ? a.plays > b.plays : a.lastPlay != b.lastPlay ? a.lastPlay > b.lastPlay : a.id < b.id }
        case .newest:
            found.sort { a, b in
                let x = a.facts.added ?? Int64.min, y = b.facts.added ?? Int64.min
                return x != y ? x > y : a.lastPlay != b.lastPlay ? a.lastPlay > b.lastPlay : a.id < b.id
            }
        case .longestUnheard:
            found.sort { a, b in a.lastPlay != b.lastPlay ? a.lastPlay < b.lastPlay : a.id < b.id }
        case .random:
            found = found.map { (hash(seed + $0.id), $0) }.sorted { $0.0 != $1.0 ? $0.0 < $1.0 : $0.1.id < $1.1.id }.map(\.1)
        case .tempo:
            found.sort { a, b in
                let x = a.facts.bpm ?? .infinity, y = b.facts.bpm ?? .infinity
                return x != y ? x < y : a.id < b.id
            }
        }
    }

    /// As many as the limit lets in. A song of unknown length counts three minutes.
    private static func cut(_ tracks: [Track], _ rules: SmartRules) -> [Track] {
        guard let limit = rules.limit, limit > 0 else { return Array(tracks.prefix(mostSongs)) }
        guard rules.isInMinutes else { return Array(tracks.prefix(min(limit, mostSongs))) }
        var left = Double(limit) * 60
        var kept: [Track] = []
        for track in tracks.prefix(mostSongs) {
            left -= track.duration.flatMap { $0 > 0 ? $0 : nil } ?? 180
            if left < 0, !kept.isEmpty { break }
            kept.append(track)
        }
        return kept
    }

    /// How many plays since then; `plays` oldest first.
    static func plays(_ plays: [Int64], since: Int64?) -> Int {
        guard let since else { return plays.count }
        var low = 0, high = plays.count
        while low < high {
            let middle = (low + high) / 2
            if plays[middle] < since { low = middle + 1 } else { high = middle }
        }
        return plays.count - low
    }

    /// How many plays in that time; `plays` oldest first.
    static func plays(_ plays: [Int64], in time: ClosedRange<Int64>) -> Int {
        self.plays(plays, since: time.lowerBound) - self.plays(plays, since: time.upperBound + 1)
    }

    /// The time around this moment a year ago, so many days before and after it.
    static func yearAgo(_ days: Int, _ now: Int64) -> ClosedRange<Int64> {
        let then = now - 365 * 86_400, around = Int64(max(0, days)) * 86_400
        return then - around...then + around
    }

    /// The listener's day, "2026-12-12".
    public static func day(_ date: Date, calendar: Calendar = .current) -> String {
        var calendar = Calendar(identifier: .gregorian).with(calendar.timeZone)
        calendar.locale = nil
        let c = calendar.dateComponents([.year, .month, .day], from: date)
        func two(_ n: Int?) -> String { (n ?? 0) < 10 ? "0\(n ?? 0)" : "\(n ?? 0)" }
        return "\(c.year ?? 0)-\(two(c.month))-\(two(c.day))"
    }

    /// FNV-1a over the UTF-8 bytes, mixed once more so that ids which differ only at their end don't follow each other.
    static func hash(_ text: String) -> UInt64 {
        var h: UInt64 = 0xcbf2_9ce4_8422_2325
        for byte in text.utf8 { h = (h ^ UInt64(byte)) &* 0x100_0000_01b3 }
        h ^= h >> 33
        h = h &* 0xff51_afd7_ed55_8ccd
        h ^= h >> 33
        return h
    }

    static func fold(_ text: String) -> String { SongMatching.Upload.fold(text).trimmingCharacters(in: .whitespaces) }

    /// A complete rule, ready to be asked for thousands of songs.
    private struct Asked {
        let kind: SmartRules.Kind
        let rule: SmartRules.Rule
        let text: String

        init(_ rule: SmartRules.Rule) {
            self.rule = rule
            kind = SmartRules.Kind(rawValue: rule.kind) ?? .liked
            text = kind == .service ? (rule.text ?? "") : SmartPlaylist.fold(rule.text ?? "")
        }

        func fits(_ copy: SmartPool.Copy, _ facts: SmartSong, _ now: Int64) -> Bool {
            let since = (rule.days ?? 0) > 0 ? now - Int64(rule.days ?? 0) * 86_400 : nil
            let yes: Bool
            switch kind {
            case .played: yes = SmartPlaylist.plays(facts.plays, since: since) >= max(1, rule.count ?? 1)
            case .unheard: return SmartPlaylist.plays(facts.plays, since: since) == 0
            case .yearAgo: yes = SmartPlaylist.plays(facts.plays, in: SmartPlaylist.yearAgo(rule.days ?? 0, now)) > 0
            case .liked: yes = facts.isLiked
            case .downloaded: yes = facts.isDownloaded
            case .service: yes = copy.track.provider.rawValue == text
            case .artist: yes = copy.artists.contains { $0.contains(text) }
            case .title: yes = copy.title.contains(text)
            case .length:
                guard let length = copy.track.duration, length > 0 else { return false }
                return isInside(length)
            case .tempo:
                guard let bpm = facts.bpm else { return false }
                return isInside(bpm)
            case .energy:
                guard let energy = facts.energy else { return false }
                return isInside(energy)
            case .key:
                guard let key = facts.key, let wanted = SongTraits.key(camelot: text) else { return false }
                yes = rule.count == 1 ? SongTraits.fits(wanted, key) : wanted == key
            case .added:
                guard let added = facts.added, let since else { return false }
                yes = added >= since
            }
            return yes != (rule.not == true)
        }

        private func isInside(_ value: Double) -> Bool { value >= rule.from ?? -.infinity && value <= rule.to ?? .infinity }
    }
}

private extension Calendar {
    func with(_ zone: TimeZone) -> Calendar {
        var calendar = self
        calendar.timeZone = zone
        return calendar
    }
}
