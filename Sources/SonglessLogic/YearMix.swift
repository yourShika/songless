import Foundation

/// "Your 2026 Mix" (Home › For You, in December): the songs played most this year, over every service. Each service has its
/// share, so one that is heard a lot doesn't fill it alone, and the services take turns in it. From the plays only, nobody
/// is asked; the same plays always give the same mix. Port: windows/src/OpenMusic.Core/Suggestions/YearMix.cs, the same
/// rules, with the same cases in `Fixtures/year-mix.json`.
public enum YearMix {
    public static let size = 50
    /// With fewer songs there is no mix yet.
    public static let minimum = 10
    /// At most so many songs of an artist while there are others.
    public static let perArtist = 4

    /// The year Home offers the mix of: this one in December, else nil.
    public static func year(at now: Date = Date(), zone: TimeZone = .current) -> Int? {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = zone
        let parts = calendar.dateComponents([.year, .month], from: now)
        return parts.month == 12 ? parts.year : nil
    }

    private struct Copy {
        let track: Track
        var plays = 0
        var last = Date.distantPast
    }

    private struct Song {
        let key: String
        var copies: [String: Copy] = [:]
        var plays = 0
        var last = Date.distantPast

        /// The copy heard most, then the one heard last.
        var track: Track {
            copies.values.max { a, b in
                if a.plays != b.plays { return a.plays < b.plays }
                return a.last != b.last ? a.last < b.last : a.track.id > b.track.id
            }!.track
        }
    }

    /// The songs of `year`'s mix in their order; empty when there are fewer than `minimum`.
    /// - Parameters:
    ///   - plays: oldest first or not.
    ///   - services: the services whose songs play here now and are shown, and the listener's own files.
    public static func songs(_ plays: [PlayRecord], year: Int, services: Set<ProviderID>, blocks: SuggestionBlocks = SuggestionBlocks(),
                             zone: TimeZone = .current) -> [Track] {
        let span = RecapSpan.year(year)
        let start = span.start(zone: zone), end = span.end(zone: zone)
        var songs: [String: Song] = [:]
        // What a song of the log is here, once for all its plays; `.some(nil)`: nothing for the mix.
        var known: [String: (song: String, copy: String)?] = [:]
        func look(_ listed: Track) -> (song: String, copy: String)? {
            // Not the copy that played for it, unless only that one can play here now.
            let chosen = listed.chosen
            let track = services.contains(chosen.provider) ? chosen : listed
            guard DailyMix.fits(track), services.contains(track.provider), !blocks.blocks(track) else { return nil }
            // A title of signs alone ("÷") says nothing about which song it is.
            let key = SongMatching.normalize(track.title).isEmpty ? track.id : ShuffleDiscovery.key(track)
            if songs[key, default: Song(key: key)].copies[track.id] == nil { songs[key, default: Song(key: key)].copies[track.id] = Copy(track: track) }
            return (key, track.id)
        }
        for play in plays where play.at >= start && play.at < end {
            let found: (song: String, copy: String)?
            if let before = known[play.track.id] {
                found = before
            } else {
                found = look(play.track)
                known[play.track.id] = .some(found)
            }
            guard let found else { continue }
            songs[found.song]!.plays += 1
            songs[found.song]!.last = max(songs[found.song]!.last, play.at)
            songs[found.song]!.copies[found.copy]!.plays += 1
            songs[found.song]!.copies[found.copy]!.last = max(songs[found.song]!.copies[found.copy]!.last, play.at)
        }

        struct Ranked {
            let track: Track
            let artist: String
            let plays: Int
        }
        let ranked = songs.values.sorted { a, b in
            if a.plays != b.plays { return a.plays > b.plays }
            return a.last != b.last ? a.last > b.last : a.key < b.key
        }.map { song in
            let track = song.track
            return Ranked(track: track, artist: SongMatching.normalize(track.artists.first?.name ?? ""), plays: song.plays)
        }
        guard ranked.count >= minimum else { return [] }
        var artists: [String: Int] = [:]
        var wanted: [Int] = [], spare: [Int] = []
        for (rank, song) in ranked.enumerated() {
            artists[song.artist, default: 0] += 1
            if artists[song.artist]! <= perArtist { wanted.append(rank) } else { spare.append(rank) }
        }

        // Each service's own favorites first (a song heard once is none), then whatever was heard most.
        let share = size / (Set(wanted.map { ranked[$0].track.provider }).count + 1)
        var shares: [ProviderID: Int] = [:]
        var taken = Set<Int>()
        for rank in wanted where ranked[rank].plays > 1 && shares[ranked[rank].track.provider, default: 0] < share {
            shares[ranked[rank].track.provider, default: 0] += 1
            taken.insert(rank)
        }
        for rank in wanted + spare {
            if taken.count >= size { break }
            taken.insert(rank)
        }

        // Every service spread over the whole mix, its favorites first.
        let chosen = taken.sorted()
        let counts = Dictionary(chosen.map { (ranked[$0].track.provider, 1) }, uniquingKeysWith: +)
        var passed: [ProviderID: Int] = [:]
        var waiting = chosen.map { rank -> (rank: Int, place: Double) in
            let service = ranked[rank].track.provider
            let before = passed[service, default: 0]
            passed[service] = before + 1
            return (rank, Double(2 * before + 1) / Double(counts[service]!))
        }.sorted { $0.place != $1.place ? $0.place < $1.place : $0.rank < $1.rank }.map(\.rank)
        var mix: [Int] = []
        while !waiting.isEmpty {
            // The same artist never twice in a row while there is another song.
            let last = mix.last.map { ranked[$0].artist }
            mix.append(waiting.remove(at: waiting.firstIndex { ranked[$0].artist != last } ?? 0))
        }
        return mix.map { ranked[$0].track }
    }
}
