import Foundation

// What smart playlists choose from: everything this device knows about the listener's songs, put together. Nothing is
// asked anywhere.
// Port: windows/src/OpenMusic.Core/Library/SmartLibrary.cs; both run the same cases (SmartLibraryTests).

/// When songs were new to Songless: in a playlist, among the liked songs or downloaded. Only this device's, in a small file.
/// The services don't say it, so it is the day a song was first seen; what was there at the first look has no date, or the
/// day its playlist was made.
public struct SongDates: Codable, Sendable, Equatable {
    /// Unix seconds by song id; 0: there before, nobody knows since when.
    public private(set) var added: [String: Int64]
    /// The lists looked at before ("liked:spotify:…", "mix:…"): in a new one nothing counts as new.
    public private(set) var lists: Set<String>

    public init() {
        added = [:]
        lists = []
    }

    public init(from decoder: any Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        added = (try? c.decodeIfPresent([String: Int64].self, forKey: .added)) ?? [:]
        lists = (try? c.decodeIfPresent(Set<String>.self, forKey: .lists)) ?? []
    }

    /// - Parameter since: for a list seen the first time, when it was made (unix seconds), as far as that is known.
    /// - Returns: whether something is new.
    @discardableResult
    public mutating func look(at list: String, _ ids: some Sequence<String>, since: Int64? = nil, now: Int64) -> Bool {
        let first = lists.insert(list).inserted
        var changed = first
        for id in ids where added[id] == nil {
            added[id] = first ? since ?? 0 : now
            changed = true
        }
        return changed
    }

    /// Forgets songs that are in no list anymore, once there are many.
    public mutating func forget(except ids: Set<String>, over most: Int = 30_000) {
        if added.count > most { added = added.filter { ids.contains($0.key) } }
    }

    /// Nil: not known.
    public func date(_ id: String) -> Int64? { added[id].flatMap { $0 > 0 ? $0 : nil } }
}

public enum SmartLibrary {
    /// Why the rules are looked at.
    public enum Look: Sendable { case opened, edited, background }

    /// Whether what the rules found goes into the playlist. One device keeps a playlist up to date (the one that filled it
    /// last), others only when their listener opens it; nobody writes what is there already, so two devices never answer
    /// each other.
    /// - Parameters:
    ///   - here: the playlist's songs now.
    ///   - isWhole: everything the rules ask about is known (the liked songs were read).
    ///   - mine: the `filled` this device wrote last.
    public static func writes(_ rules: SmartRules, found: [String], here: [String], isWhole: Bool, mine: Int64?, look: Look) -> Bool {
        guard rules.isUnderstood, found != here else { return false }
        if look == .edited { return true }
        let isKeeper = mine != nil && rules.filled == mine
        if look == .background, !isKeeper { return false }
        // A device that knows nothing yet (new, or without the plays) doesn't empty what another one found.
        return isWhole && (isKeeper || !found.isEmpty)
    }

    /// The tempo a song is found by: its end's, which Flow measures longer, else its start's.
    public static func tempo(of info: FlowInfo?) -> Double? {
        [info?.tail, info?.intro].compactMap { $0 }.first(where: \.isTrusted)?.bpm
    }

    /// Every song once, by its id, with what is known about it.
    /// - Parameters:
    ///   - plays: the play log with the imported histories, as Stats counts them.
    ///   - lists: the songs of the listener's own playlists (not of smart ones: they would feed themselves).
    ///   - downloads: with when they were saved, unix seconds.
    public static func songs(plays: some Sequence<PlayRecord>, liked: some Sequence<Track>, lists: some Sequence<Track>,
                             downloads: some Sequence<(track: Track, date: Int64)>, dates: SongDates, bpm: (String) -> Double?) -> [SmartSong] {
        var songs: [SmartSong] = []
        var places: [String: Int] = [:]
        // The song as a list has it, before the one from a play (a play keeps less).
        func place(_ track: Track) -> Int {
            let id = track.id
            if let place = places[id] { return place }
            places[id] = songs.count
            songs.append(SmartSong(track, added: dates.date(id), bpm: bpm(id)))
            return songs.count - 1
        }
        for track in liked { songs[place(track)].isLiked = true }
        for track in lists { _ = place(track) }
        for (track, date) in downloads {
            let i = place(track)
            songs[i].isDownloaded = true
            if date > 0 { songs[i].added = min(songs[i].added ?? date, date) }
        }
        for play in plays { songs[place(play.track.chosen)].plays.append(Int64(play.at.timeIntervalSince1970)) }
        // The log is in its order; an import comes before it.
        for i in songs.indices where zip(songs[i].plays, songs[i].plays.dropFirst()).contains(where: { $0 > $1 }) { songs[i].plays.sort() }
        return songs
    }
}
