import Foundation
import Observation
import OpenMusicCore

/// Every play, kept for statistics and the yearly Recap: what Songless played from any service, and what Spotify
/// played on its own (its recently played, merged in). History keeps only the last 100 songs; this keeps them all,
/// on this iPhone only.
@MainActor
@Observable
final class PlayLog {
    struct Play: Codable, Hashable, Identifiable {
        var track: Track
        var at: Date
        /// About how long it played (the song's length, at most 10 minutes; 3 minutes when unknown).
        var seconds: Double
        /// On the hub already (sent from here, or heard from there).
        var synced: Bool?
        /// The same for every device: `<provider>:<id>@<unix seconds>`.
        var id: String { "\(track.id)@\(Int(at.timeIntervalSince1970))" }
    }

    /// After plays were added here (the hub sends them on).
    @ObservationIgnored var onChange: (@MainActor () -> Void)?

    private(set) var plays: [Play] = []
    @ObservationIgnored private let file: URL?
    @ObservationIgnored private var saveTask: Task<Void, Never>?
    /// What went wrong reading play-log.json at launch (damaged and set aside, partly read, taken from the .bak), for
    /// the notice. Nil when it read fine or there was none.
    @ObservationIgnored private(set) var loadProblem: SafeJSONFile.Problem? = nil
    /// Plays were taken out on purpose: the next write also replaces play-log.json.bak, so a damaged file later can't
    /// bring them back from there. Cleared once such a write is done.
    @ObservationIgnored private var backUpNextSave = false

    init(file: URL? = PlayLog.defaultURL) {
        self.file = file
        guard let file else { return }
        // A play that can't be read is left out and the rest kept; a damaged file is set aside and the last good
        // version (play-log.json.bak) read instead. Nothing is written over unseen (SafeJSONFile).
        let read = SafeJSONFile.read(file) { data in try PlayLog.decode(data) }
        if let saved = read.value { plays = saved.sorted { $0.at < $1.at } }
        loadProblem = read.problem
        // Partly read: what was read is written back at once (the file as it was is kept aside), so the next launch reads
        // a clean file instead of copying it aside and telling again.
        if let problem = read.problem, problem.partlyRead, !problem.savesBlocked, let data = try? JSONEncoder().encode(plays) {
            try? SafeJSONFile.write(data, to: file)
        }
    }

    /// The plays in play-log.json; one that can't be read is left out and counted. Throws when it isn't a list at all.
    private static func decode(_ data: Data) throws -> (value: [Play], skipped: Int) {
        let entries = try JSONDecoder().decode([LenientPlay].self, from: data)
        let list = entries.compactMap(\.play)
        return (list, entries.count - list.count)
    }

    static var defaultURL: URL? {
        FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask).first?.appendingPathComponent("play-log.json")
    }

    var isEmpty: Bool { plays.isEmpty }

    func record(_ played: PlayedTrack) { merge([played]) }

    /// Plays not on the hub yet, oldest first.
    var unsynced: [Play] { plays.filter { $0.synced != true } }

    func markSynced(_ ids: Set<String>) {
        guard !ids.isEmpty else { return }
        for i in plays.indices where ids.contains(plays[i].id) { plays[i].synced = true }
        save()
    }

    /// Plays from another device (already on the hub).
    func mergeRemote(_ remote: [Play]) {
        var added = false
        for var play in remote {
            if plays.contains(where: { $0.track.id == play.track.id && abs($0.at.timeIntervalSince(play.at)) < 90 }) { continue }
            play.synced = true
            let index = plays.lastIndex { $0.at <= play.at }.map { $0 + 1 } ?? 0
            plays.insert(play, at: index)
            added = true
        }
        if added { save() }
    }

    /// Adds plays not in the log yet (the same song within 90 s of one already there is the same play).
    func merge(_ played: [PlayedTrack]) {
        var added = false
        for p in played {
            if plays.contains(where: { $0.track.id == p.track.id && abs($0.at.timeIntervalSince(p.playedAt)) < 90 }) { continue }
            var track = p.track
            track.extra = track.extra.filter { $0.key == "substituteFor" }
            let seconds = min(600, track.duration ?? 180)
            let play = Play(track: track, at: p.playedAt, seconds: seconds)
            let index = plays.lastIndex { $0.at <= p.playedAt }.map { $0 + 1 } ?? 0
            plays.insert(play, at: index)
            added = true
        }
        if added {
            save()
            onChange?()
        }
    }

    /// History's Clear and Remove: the same plays leave the statistics.
    func forget(_ played: [PlayedTrack]) {
        let before = plays.count
        plays.removeAll { play in played.contains { $0.track.id == play.track.id && abs($0.playedAt.timeIntervalSince(play.at)) < 90 } }
        if plays.count != before {
            backUpNextSave = true
            save()
        }
    }

    func forgetAll() {
        plays = []
        backUpNextSave = true
        save()
    }

    /// A write also replaced the .bak: later ones keep the version they replace again.
    private func backedUp() {
        backUpNextSave = false
    }

    private func save() {
        // A file that couldn't be opened at launch is left as it is until the next one.
        guard let file, loadProblem?.savesBlocked != true else { return }
        saveTask?.cancel()
        let snapshot = plays
        let alsoAsBackup = backUpNextSave
        saveTask = Task.detached(priority: .background) { [weak self] in
            try? await Task.sleep(for: .seconds(2))
            guard !Task.isCancelled, let data = try? JSONEncoder().encode(snapshot) else { return }
            // Atomic, keeping the version it replaces as play-log.json.bak (or, after plays were taken out, this one).
            guard (try? SafeJSONFile.write(data, to: file, alsoAsBackup: alsoAsBackup)) != nil, alsoAsBackup else { return }
            await self?.backedUp()
        }
    }
}

/// A play in play-log.json, or nil when that entry can't be read (the rest still load).
private struct LenientPlay: Decodable {
    let play: PlayLog.Play?

    init(from decoder: any Decoder) throws {
        play = try? PlayLog.Play(from: decoder)
    }
}

/// Statistics for a stretch of time, worked out from the play log.
struct ListeningStats {
    struct SongCount: Identifiable { let track: Track; let plays: Int; var id: String { track.id } }
    struct ArtistCount: Identifiable {
        let name: String
        let artistID: String?
        let provider: ProviderID
        let plays: Int
        let minutes: Int
        /// A cover from the artist's most played song (the closest thing to a photo the log has).
        let artwork: Artwork?
        var id: String { name.lowercased() }
    }

    let start: Date
    let end: Date
    let plays: Int
    let minutes: Int
    let songs: Int
    let artists: Int
    let topSongs: [SongCount]
    let topArtists: [ArtistCount]
    /// Minutes per service, most first.
    let services: [(ProviderID, Int)]
    /// Plays per hour of the day (0...23) and per weekday (0 = the locale's first day).
    let hours: [Int]
    let weekdays: [Int]
    let busiestDay: (date: Date, minutes: Int)?
    /// The most days in a row with at least one play.
    let streak: Int
    let firstPlay: PlayLog.Play?
    /// Songs first heard in this stretch (not in the log before it).
    let discoveries: Int
    /// Minutes per month (12 values, for a year).
    let months: [Int]

    var isEmpty: Bool { plays == 0 }

    init(_ log: [PlayLog.Play], from start: Date, to end: Date, calendar: Calendar = .current) {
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

        var months = [Int](repeating: 0, count: 12)
        for p in inRange { months[calendar.component(.month, from: p.at) - 1] += Int(p.seconds / 60) }
        self.months = months
    }

    static func year(_ year: Int, _ log: [PlayLog.Play], calendar: Calendar = .current) -> ListeningStats {
        let start = calendar.date(from: DateComponents(year: year, month: 1, day: 1)) ?? .distantPast
        let end = calendar.date(from: DateComponents(year: year + 1, month: 1, day: 1)) ?? .distantFuture
        return ListeningStats(log, from: start, to: end, calendar: calendar)
    }
}
