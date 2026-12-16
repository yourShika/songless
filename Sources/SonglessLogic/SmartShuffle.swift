import Foundation

/// Shuffle that sounds less random by accident (C# `SmartShuffle`): the same artist not twice in a row when another can
/// come between, songs heard in the last days further back, and of the next few that may come, the one closest in
/// tempo to the song before (half or double the tempo counts as close).
public enum SmartShuffle {
    /// How long a song counts as just heard; heard now it comes this much later (a share of the list).
    public static let recentDays = 7.0, recentWeight = 0.5
    /// For each place: up to this many candidates with another artist, among the next ones in random order.
    public static let choices = 3, lookAhead = 12

    public static func order<T>(_ items: [T], artist: (T) -> String?, lastPlayed: (T) -> Date?, tempo: (T) -> Double?,
                                now: Date = Date(), using random: inout some RandomNumberGenerator) -> [T] {
        // Each song a random place, one heard lately further back (the more lately, the further).
        var left = items.map { (item: $0, key: Double.random(in: 0..<1, using: &random) + recency(lastPlayed($0), now: now) * recentWeight) }
            .sorted { $0.key < $1.key }.map(\.item)
        var result: [T] = []
        result.reserveCapacity(items.count)
        var lastArtist: String?
        var lastTempo: Double?
        while !left.isEmpty {
            var picks: [Int] = []
            var i = 0
            while i < left.count, i < lookAhead, picks.count < choices {
                if lastArtist == nil || fold(artist(left[i])) != lastArtist { picks.append(i) }
                i += 1
            }
            var at = picks.first ?? 0
            if let before = lastTempo {
                var best = Double.greatestFiniteMagnitude
                for i in picks {
                    if let bpm = tempo(left[i]), distance(before, bpm) < best { (best, at) = (distance(before, bpm), i) }
                }
            }
            let next = left.remove(at: at)
            result.append(next)
            lastArtist = fold(artist(next))
            lastTempo = tempo(next)
        }
        return result
    }

    public static func order<T>(_ items: [T], artist: (T) -> String?, lastPlayed: (T) -> Date?, tempo: (T) -> Double?, now: Date = Date()) -> [T] {
        var random = SystemRandomNumberGenerator()
        return order(items, artist: artist, lastPlayed: lastPlayed, tempo: tempo, now: now, using: &random)
    }

    /// 1 heard just now, 0 a week ago or never.
    public static func recency(_ played: Date?, now: Date) -> Double {
        guard let played else { return 0 }
        return min(1, max(0, 1 - now.timeIntervalSince(played) / 86_400 / recentDays))
    }

    /// Beats a minute apart; half or double the tempo is near.
    public static func distance(_ a: Double, _ b: Double) -> Double { min(abs(a - b), abs(a - 2 * b), abs(2 * a - b)) }

    private static func fold(_ name: String?) -> String { (name ?? "").trimmingCharacters(in: .whitespaces).lowercased() }
}
