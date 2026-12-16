import Foundation

/// The stretch a Recap tells about: a year, a month, or a week from Monday to Sunday (in every region). A date on the
/// calendar and not a moment, so one that was closed stays closed in another time zone. Windows: RecapSpan.cs, with the
/// same cases in `Fixtures/recap-spans.json`.
public enum RecapSpan: Hashable, Sendable, Identifiable {
    case year(Int)
    case month(year: Int, month: Int)
    /// The week's Monday.
    case week(year: Int, month: Int, day: Int)

    public enum Kind: String, Hashable, Sendable, CaseIterable { case week, month, year }

    public var kind: Kind {
        switch self {
        case .year: .year
        case .month: .month
        case .week: .week
        }
    }

    /// "2026", "2026-11", "2026-11-30".
    public var id: String {
        switch self {
        case .year(let year): String(year)
        case .month(let year, let month): "\(year)-\(Self.two(month))"
        case .week(let year, let month, let day): "\(year)-\(Self.two(month))-\(Self.two(day))"
        }
    }

    public init?(id: String) {
        let parts = id.split(separator: "-", omittingEmptySubsequences: false).map { Int($0) }
        guard parts.count <= 3, let year = parts.first ?? nil, (1...9999).contains(year), !parts.contains(nil) else { return nil }
        switch parts.count {
        case 1: self = .year(year)
        case 2:
            guard (1...12).contains(parts[1]!) else { return nil }
            self = .month(year: year, month: parts[1]!)
        default:
            let utc = Self.calendar(TimeZone(secondsFromGMT: 0)!)
            guard let date = utc.date(from: DateComponents(year: year, month: parts[1]!, day: parts[2]!)),
                  case let week = Self.week(of: date, utc), week.id == id else { return nil }
            self = week
        }
    }

    private static func two(_ number: Int) -> String { number < 10 ? "0\(number)" : String(number) }

    /// Gregorian with weeks from Monday, whatever the region says.
    static func calendar(_ zone: TimeZone) -> Calendar {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = zone
        calendar.firstWeekday = 2
        return calendar
    }

    private static func week(of date: Date, _ calendar: Calendar) -> RecapSpan {
        let back = (calendar.component(.weekday, from: date) + 5) % 7
        // By days, not seconds: a week with a clock change is an hour shorter or longer.
        let monday = calendar.date(byAdding: .day, value: -back, to: calendar.startOfDay(for: date)) ?? date
        let parts = calendar.dateComponents([.year, .month, .day], from: monday)
        return .week(year: parts.year ?? 1, month: parts.month ?? 1, day: parts.day ?? 1)
    }

    /// The stretch `now` lies in.
    public static func current(_ kind: Kind, at now: Date, zone: TimeZone = .current) -> RecapSpan {
        let calendar = Self.calendar(zone)
        let parts = calendar.dateComponents([.year, .month], from: now)
        switch kind {
        case .year: return .year(parts.year ?? 1)
        case .month: return .month(year: parts.year ?? 1, month: parts.month ?? 1)
        case .week: return week(of: now, calendar)
        }
    }

    /// The last one that is over.
    public static func last(_ kind: Kind, at now: Date, zone: TimeZone = .current) -> RecapSpan { current(kind, at: now, zone: zone).moved(by: -1) }

    public func moved(by steps: Int) -> RecapSpan {
        switch self {
        case .year(let year): return .year(year + steps)
        case .month(let year, let month):
            let months = year * 12 + month - 1 + steps
            return .month(year: months / 12, month: months % 12 + 1)
        case .week(let year, let month, let day):
            let utc = Self.calendar(TimeZone(secondsFromGMT: 0)!)
            guard let monday = utc.date(from: DateComponents(year: year, month: month, day: day)),
                  let moved = utc.date(byAdding: .day, value: 7 * steps, to: monday) else { return self }
            return Self.week(of: moved, utc)
        }
    }

    /// Midnight on its first day, where the listener is now.
    public func start(zone: TimeZone = .current) -> Date {
        let parts = switch self {
        case .year(let year): DateComponents(year: year, month: 1, day: 1)
        case .month(let year, let month): DateComponents(year: year, month: month, day: 1)
        case .week(let year, let month, let day): DateComponents(year: year, month: month, day: day)
        }
        return Self.calendar(zone).date(from: parts) ?? .distantPast
    }

    /// The midnight after its last day.
    public func end(zone: TimeZone = .current) -> Date { moved(by: 1).start(zone: zone) }

    // MARK: Which ones there are

    /// Fewer plays than this say nothing about a stretch (the year keeps its ten).
    public var leastPlays: Int { kind == .week ? 5 : 10 }

    func playCount(_ log: [PlayRecord], zone: TimeZone) -> Int { log.between(start(zone: zone), end(zone: zone)).count }

    /// The ones that are over and have enough plays, newest first. `log`: oldest first.
    public static func past(_ kind: Kind, in log: [PlayRecord], now: Date = Date(), zone: TimeZone = .current, limit: Int = 12) -> [RecapSpan] {
        guard let first = log.first else { return [] }
        var found: [RecapSpan] = []
        var span = last(kind, at: now, zone: zone)
        // Two years of weeks: a play with a wrong date long ago doesn't make it count through centuries.
        for _ in 0..<104 where found.count < limit && span.end(zone: zone) > first.at {
            if span.playCount(log, zone: zone) >= span.leastPlays { found.append(span) }
            span = span.moved(by: -1)
        }
        return found
    }

    /// The Recap Home offers: the last month in the first week of a month, the last week from Monday to Wednesday, until
    /// it is closed. Only with enough plays.
    /// The year's Recap Home offers: in December this year's, in January the last one's, until it is closed. Only
    /// with enough plays in it.
    public static func dueYear(_ log: [PlayRecord], closed: Set<String>, now: Date = Date(), zone: TimeZone = .current) -> RecapSpan? {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = zone
        let month = calendar.component(.month, from: now), year = calendar.component(.year, from: now)
        guard month == 12 || month == 1 else { return nil }
        let span = RecapSpan.year(month == 12 ? year : year - 1)
        guard !closed.contains(span.id), span.playCount(log, zone: zone) >= span.leastPlays else { return nil }
        return span
    }

    public static func due(_ log: [PlayRecord], closed: Set<String>, now: Date = Date(), zone: TimeZone = .current) -> RecapSpan? {
        let calendar = Self.calendar(zone)
        let month = last(.month, at: now, zone: zone), week = last(.week, at: now, zone: zone)
        if calendar.component(.day, from: now) <= 7, !closed.contains(month.id), month.playCount(log, zone: zone) >= month.leastPlays { return month }
        if (calendar.component(.weekday, from: now) + 5) % 7 < 3, !closed.contains(week.id), week.playCount(log, zone: zone) >= week.leastPlays { return week }
        return nil
    }
}

extension [PlayRecord] {
    /// The plays from `start` up to `end`, in a log that is oldest first.
    public func between(_ start: Date, _ end: Date) -> ArraySlice<PlayRecord> {
        let from = firstIndex(notBefore: start)
        return self[from..<Swift.max(from, firstIndex(notBefore: end))]
    }

    private func firstIndex(notBefore date: Date) -> Int {
        var low = startIndex, high = endIndex
        while low < high {
            let middle = (low + high) / 2
            if self[middle].at < date { low = middle + 1 } else { high = middle }
        }
        return low
    }
}

/// A Recap's pages. The year has them all, as ever; a week and a month are shorter and leave out what little listening
/// can't fill.
public enum RecapPage: String, Hashable, Sendable {
    case intro, minutes, services, topArtist, artists, topSong, songs, clock, discoveries, months, days, summary
    /// A year's first song and the song played most on one day; only in a `RecapMix`.
    case firstSong, onRepeat
}

/// What a Recap shows: the numbers of its stretch, and for a week or a month its days and how it compares.
public struct RecapNumbers: Sendable {
    public let span: RecapSpan
    public let stats: ListeningStats
    /// Minutes for each day of a week or a month; empty for a year.
    public let days: [Int]
    /// Minutes in the week or month before; nil for a year, and when nothing was played then.
    public let minutesBefore: Int?
    /// The log goes back further than the stretch, so it knows what was new in it.
    public let knowsWhatIsNew: Bool
    /// A year's first song; nil for a week or a month.
    public let firstSong: Track?
    /// For a year, the song played most often on one day (at least `RecapMix.repeatPlays` times; the first of the
    /// day and song that tie), with that day's start.
    public let onRepeat: (track: Track, day: Date, plays: Int)?

    /// - Parameter log: oldest first.
    public init(_ span: RecapSpan, _ log: [PlayRecord], zone: TimeZone = .current) {
        self.span = span
        let start = span.start(zone: zone), end = span.end(zone: zone)
        knowsWhatIsNew = log.first.map { $0.at < start } ?? false
        if case .year(let year) = span {
            var calendar = Calendar.current
            calendar.timeZone = zone
            stats = .year(year, log, calendar: calendar)
            days = []
            minutesBefore = nil
            let plays = log.between(start, end)
            firstSong = plays.first?.track
            var counts: [String: (track: Track, day: Date, plays: Int)] = [:]
            var best: (track: Track, day: Date, plays: Int)?
            for play in plays {
                let day = calendar.startOfDay(for: play.at)
                let key = "\(play.track.id)@\(day.timeIntervalSince1970)"
                let count = (counts[key]?.plays ?? 0) + 1
                counts[key] = (play.track, day, count)
                if count > (best?.plays ?? 0) { best = (play.track, day, count) }
            }
            onRepeat = best.flatMap { $0.plays >= RecapMix.repeatPlays ? $0 : nil }
            return
        }
        firstSong = nil
        onRepeat = nil
        let calendar = RecapSpan.calendar(zone)
        stats = ListeningStats(log, from: start, to: end, calendar: calendar)
        var seconds = [Double](repeating: 0, count: max(1, calendar.dateComponents([.day], from: start, to: end).day ?? 1))
        for play in log.between(start, end) {
            let day = calendar.dateComponents([.day], from: start, to: calendar.startOfDay(for: play.at)).day ?? 0
            if seconds.indices.contains(day) { seconds[day] += play.seconds }
        }
        days = seconds.map { Int($0 / 60) }
        let before = span.moved(by: -1)
        let minutes = Int(log.between(before.start(zone: zone), start).reduce(0) { $0 + $1.seconds } / 60)
        minutesBefore = minutes > 0 ? minutes : nil
    }

    /// The day with the most minutes (0 is the first; the first of several).
    public var bestDay: Int? {
        guard let most = days.max(), most > 0 else { return nil }
        return days.firstIndex(of: most)
    }

    public var pages: [RecapPage] {
        var pages: [RecapPage] = [.intro, .minutes]
        guard span.kind != .year else {
            if !stats.services.isEmpty { pages.append(.services) }
            if !stats.topArtists.isEmpty { pages += [.topArtist, .artists] }
            if !stats.topSongs.isEmpty { pages += [.topSong, .songs] }
            pages += [.clock, .discoveries]
            if stats.months.filter({ $0 > 0 }).count >= 2 { pages.append(.months) }
            return pages + [.summary]
        }
        if days.filter({ $0 > 0 }).count >= 2 { pages.append(.days) }
        if stats.services.count >= 2 { pages.append(.services) }
        if !stats.topArtists.isEmpty { pages.append(.topArtist) }
        if stats.topArtists.count >= 3 { pages.append(.artists) }
        if (stats.topSongs.first?.plays ?? 0) >= 2 { pages.append(.topSong) }
        if stats.topSongs.count >= 3 { pages.append(.songs) }
        if span.kind == .month { pages.append(.clock) }
        if knowsWhatIsNew, stats.discoveries > 0 { pages.append(.discoveries) }
        return pages + [.summary]
    }
}
