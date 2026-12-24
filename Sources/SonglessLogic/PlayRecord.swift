import Foundation

/// One play in the play log (the iPhone's `PlayLog`, Windows' `PlayLog.Play`): what played, when, and for about how
/// long. Saved as JSON (`play-log.json`, default `JSONEncoder` dates) and sent to the hub as a "play" record.
public struct PlayRecord: Codable, Hashable, Identifiable, Sendable {
    public var track: Track
    public var at: Date
    /// About how long it played (the song's length, at most 10 minutes; 3 minutes when unknown).
    public var seconds: Double
    /// On the hub already (sent from here, or heard from there).
    public var synced: Bool?
    /// When it was put back after it had been removed (`PlayRemovals`).
    public var restored: Date?

    public init(track: Track, at: Date, seconds: Double, synced: Bool? = nil) {
        self.track = track
        self.at = at
        self.seconds = seconds
        self.synced = synced
    }

    /// A play from History: the song without its extras (a stand-in keeps the id of the song it stood in for), counted
    /// as its length, at most 10 minutes, 3 minutes when the length is unknown.
    public init(played track: Track, at: Date) {
        var track = track
        track.extra = track.extra.filter { $0.key == "substituteFor" }
        self.init(track: track, at: at, seconds: min(600, track.duration ?? 180))
    }

    /// The same for every device: `<provider>:<id>@<unix seconds>`.
    public var id: String { "\(track.id)@\(Int(at.timeIntervalSince1970))" }

    /// Two plays of the same song this close together are one play (History and Spotify's recently played both report it).
    public static let samePlayWindow: TimeInterval = 90

    public func isSame(trackID: String, at date: Date) -> Bool {
        track.id == trackID && abs(at.timeIntervalSince(date)) < Self.samePlayWindow
    }

    /// Puts `play` into `log` (oldest first) where its time belongs, unless the log has it already. Returns whether it
    /// was added.
    @discardableResult
    public static func insert(_ play: PlayRecord, into log: inout [PlayRecord]) -> Bool {
        if log.contains(where: { $0.isSame(trackID: play.track.id, at: play.at) }) { return false }
        let index = log.lastIndex { $0.at <= play.at }.map { $0 + 1 } ?? 0
        log.insert(play, at: index)
        return true
    }
}

extension PlayRecord {
    /// A version from before own files leaves their plays out of the log and puts the log as it was aside: from there they join
    /// again. Only they: what else is missing was taken out by the listener.
    /// - Parameters:
    ///   - copy: the log that was put aside.
    ///   - log: oldest first.
    /// - Returns: the log with them; nil: it has them all.
    public static func withOwn(from copy: [PlayRecord], _ log: [PlayRecord], _ removals: PlayRemovals) -> [PlayRecord]? {
        var times: [String: [Date]] = [:], fresh: [PlayRecord] = []
        for play in log where play.track.provider == .local { times[play.track.id, default: []].append(play.at) }
        for play in copy where play.track.provider == .local && removals.accepts(play) {
            if times[play.track.id]?.contains(where: { play.isSame(trackID: play.track.id, at: $0) }) == true { continue }
            times[play.track.id, default: []].append(play.at)
            fresh.append(play)
        }
        return fresh.isEmpty ? nil : (log + fresh).sorted { $0.at < $1.at }
    }
}

/// Statistics for a stretch of time, worked out from the play log.
public struct ListeningStats: Sendable {
    public struct SongCount: Identifiable, Sendable {
        public let track: Track
        public let plays: Int
        public var id: String { track.id }
    }
    public struct ArtistCount: Identifiable, Sendable {
        public let name: String
        public let artistID: String?
        public let provider: ProviderID
        public let plays: Int
        public let minutes: Int
        /// A cover from the artist's most played song (the closest thing to a photo the log has).
        public let artwork: Artwork?
        public var id: String { name.lowercased() }
    }

    public let start: Date
    public let end: Date
    public let plays: Int
    public let minutes: Int
    public let songs: Int
    public let artists: Int
    public let topSongs: [SongCount]
    public let topArtists: [ArtistCount]
    /// Minutes per service, most first.
    public let services: [(ProviderID, Int)]
    /// Plays per hour of the day (0...23) and per weekday (0 = the locale's first day).
    public let hours: [Int]
    public let weekdays: [Int]
    public let busiestDay: (date: Date, minutes: Int)?
    /// The most days in a row with at least one play.
    public let streak: Int
    public let firstPlay: PlayRecord?
    /// Songs first heard in this stretch (not in the log before it).
    public let discoveries: Int
    /// Minutes per month (12 values, for a year).
    public let months: [Int]

    public var isEmpty: Bool { plays == 0 }

    public init(_ log: [PlayRecord], from start: Date, to end: Date, calendar: Calendar = .current) {
        self.start = start
        self.end = end
        let inRange = log.filter { $0.at >= start && $0.at < end }
        plays = inRange.count
        let seconds = inRange.reduce(0) { $0 + $1.seconds }
        minutes = Int(seconds / 60)
        songs = Set(inRange.map(\.track.id)).count

        var songPlays: [String: (Track, Int)] = [:]
        for p in inRange { songPlays[p.track.id, default: (p.track, 0)].1 += 1 }
        topSongs = songPlays.values.sorted { $0.1 != $1.1 ? $0.1 > $1.1 : $0.0.title < $1.0.title }
            .prefix(25).map { SongCount(track: $0.0, plays: $0.1) }

        var artistPlays: [String: (name: String, id: String?, provider: ProviderID, plays: Int, seconds: Double, songs: [String: (Track, Int)])] = [:]
        for p in inRange {
            guard let artist = p.track.artists.first else { continue }
            let key = artist.name.lowercased()
            var entry = artistPlays[key] ?? (artist.name, artist.id, p.track.provider, 0, 0, [:])
            entry.plays += 1
            entry.seconds += p.seconds
            // The first play that names the artist's page; some plays come without it.
            if entry.id == nil, let id = artist.id {
                entry.id = id
                entry.provider = p.track.provider
            }
            entry.songs[p.track.id, default: (p.track, 0)].1 += 1
            artistPlays[key] = entry
        }
        artists = artistPlays.count
        topArtists = artistPlays.values.sorted { $0.plays != $1.plays ? $0.plays > $1.plays : $0.name < $1.name }.prefix(10).map { a in
            let cover = a.songs.values.max { $0.1 < $1.1 }?.0.artwork
            return ArtistCount(name: a.name, artistID: a.id, provider: a.provider, plays: a.plays, minutes: Int(a.seconds / 60), artwork: cover)
        }

        var perService: [ProviderID: Double] = [:]
        for p in inRange { perService[p.track.provider, default: 0] += p.seconds }
        services = perService.map { ($0.key, Int($0.value / 60)) }.sorted { $0.1 > $1.1 }

        var hours = [Int](repeating: 0, count: 24), weekdays = [Int](repeating: 0, count: 7)
        var perDay: [Date: Double] = [:]
        for p in inRange {
            hours[calendar.component(.hour, from: p.at)] += 1
            let weekday = (calendar.component(.weekday, from: p.at) - calendar.firstWeekday + 7) % 7
            weekdays[weekday] += 1
            perDay[calendar.startOfDay(for: p.at), default: 0] += p.seconds
        }
        self.hours = hours
        self.weekdays = weekdays
        busiestDay = perDay.max { $0.value < $1.value }.map { ($0.key, Int($0.value / 60)) }

        let days = perDay.keys.sorted()
        var best = days.isEmpty ? 0 : 1, run = 1
        for i in days.indices.dropFirst() {
            if let next = calendar.date(byAdding: .day, value: 1, to: days[i - 1]), calendar.isDate(next, inSameDayAs: days[i]) {
                run += 1
                best = max(best, run)
            } else {
                run = 1
            }
        }
        streak = best
        firstPlay = inRange.first
        let before = Set(log.filter { $0.at < start }.map(\.track.id))
        discoveries = Set(inRange.map(\.track.id)).subtracting(before).count

        // Seconds added up first, minutes at the end: cut per play, up to a minute of each went missing
        // (audit 2026-12-20, BUG-28).
        var monthSeconds = [Double](repeating: 0, count: 12)
        for p in inRange { monthSeconds[calendar.component(.month, from: p.at) - 1] += p.seconds }
        self.months = monthSeconds.map { Int($0 / 60) }
    }

    /// Years with enough listening for a Recap (at least 10 plays), newest first.
    public static func recapYears(_ log: [PlayRecord], calendar: Calendar = .current) -> [Int] {
        var counts: [Int: Int] = [:]
        for play in log { counts[calendar.component(.year, from: play.at), default: 0] += 1 }
        return counts.filter { $0.value >= 10 }.keys.sorted(by: >)
    }

    public static func year(_ year: Int, _ log: [PlayRecord], calendar: Calendar = .current) -> ListeningStats {
        let start = calendar.date(from: DateComponents(year: year, month: 1, day: 1)) ?? .distantPast
        let end = calendar.date(from: DateComponents(year: year + 1, month: 1, day: 1)) ?? .distantFuture
        return ListeningStats(log, from: start, to: end, calendar: calendar)
    }
}
