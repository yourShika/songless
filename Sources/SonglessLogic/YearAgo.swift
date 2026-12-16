import Foundation

/// "A Year Ago Today" (Home › For You): the songs played on this day a year ago, most played first. With fewer than
/// three that day, the days around it (three either side). Nil when the play log has none there (C# `YearAgo`).
public enum YearAgo {
    public struct Day: Sendable {
        public let songs: [Track]
        /// The day a year ago.
        public let day: Date
        /// The days around it, not that day alone.
        public let around: Bool
    }

    public static let around = 3, enough = 3

    public static func songs(_ log: [PlayRecord], now: Date = Date(), calendar: Calendar = .current, limit: Int = 30) -> Day? {
        guard let then = calendar.date(byAdding: .year, value: -1, to: now) else { return nil }
        let start = calendar.startOfDay(for: then)
        guard let end = calendar.date(byAdding: .day, value: 1, to: start) else { return nil }
        let day = ranked(log, from: start, to: end, limit: limit)
        if day.count >= enough { return Day(songs: day, day: start, around: false) }
        guard let wideStart = calendar.date(byAdding: .day, value: -around, to: start),
              let wideEnd = calendar.date(byAdding: .day, value: around, to: end) else { return nil }
        let wide = ranked(log, from: wideStart, to: wideEnd, limit: limit)
        if wide.count > day.count { return Day(songs: wide, day: start, around: true) }
        return day.isEmpty ? nil : Day(songs: day, day: start, around: false)
    }

    /// Played in [from, to): each song once, most plays first, then the one heard first.
    static func ranked(_ log: [PlayRecord], from: Date, to: Date, limit: Int) -> [Track] {
        var counts: [String: (track: Track, plays: Int, first: Date)] = [:]
        for play in log where play.at >= from && play.at < to {
            if let known = counts[play.track.id] {
                counts[play.track.id] = (known.track, known.plays + 1, min(known.first, play.at))
            } else {
                counts[play.track.id] = (play.track, 1, play.at)
            }
        }
        return counts.values.sorted { $0.plays != $1.plays ? $0.plays > $1.plays : $0.first < $1.first }.prefix(limit).map(\.track)
    }
}
