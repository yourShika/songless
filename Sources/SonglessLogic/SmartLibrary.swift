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

    /// What this device knows of the liked songs.
    public enum Liked: Sendable {
        /// Every list in full.
        case whole
        /// A list wasn't read to its end yet, or its service was signed out a short while ago.
        case part
        /// No service with liked songs is signed in.
        case none
    }

    /// A service that was signed out stands for what is missing this long (seconds); after that, the listener went without
    /// it.
    public static let signedOutFor: Int64 = 30 * 86_400
    /// A playlist whose rules only one device can answer is filled by another one when nobody did for this long (ms).
    public static let forgotten: Int64 = 14 * 86_400_000

    /// - Parameters:
    ///   - signedIn: for each signed-in service with liked songs, whether its whole list is known.
    ///   - signedOut: for each other one whose list was read here before, when (unix seconds).
    public static func likedKnown(signedIn: [Bool], signedOut: [Int64], now: Int64) -> Liked {
        if signedIn.contains(false) || signedOut.contains(where: { now - $0 < signedOutFor }) { return .part }
        return signedIn.isEmpty ? .none : .whole
    }

    private static func asks(_ rules: SmartRules, for kinds: Set<SmartRules.Kind>) -> Bool {
        rules.rules.contains { SmartRules.Kind(rawValue: $0.kind).map(kinds.contains) == true }
    }

    /// Whether the liked songs change what the rules find: not when every song has to have been played or downloaded, and no
    /// rule asks for hearts.
    public static func needsLiked(_ rules: SmartRules) -> Bool {
        var only = rules
        only.rules.removeAll { $0.not == true }
        return asks(rules, for: [.liked]) || !(rules.all && asks(only, for: [.played, .yearAgo, .downloaded]))
    }

    /// Whether the rules ask for what only this device knows: its downloads, the day it first saw a song, and the tempos it
    /// measured.
    public static func asksForOwnFacts(_ rules: SmartRules) -> Bool {
        [SmartRules.Order.newest, .tempo].map(\.rawValue).contains(rules.order) || asks(rules, for: [.downloaded, .added, .tempo, .key, .energy])
    }

    /// Whether what is downloaded decides about the songs: such a playlist can't be kept downloaded, it would change with
    /// every song saved for it.
    public static func asksForDownloads(_ rules: SmartRules) -> Bool { asks(rules, for: [.downloaded]) }

    /// This device filled the playlist last.
    public static func isKeeper(_ rules: SmartRules, mine: Int64?) -> Bool { mine != nil && rules.filled == mine }

    /// This device fills the playlists whose rules came out of a backup: the times they were filled last become its own.
    /// Returns the rules that had none, with one: they have to be written.
    public static func takeOver(_ restored: [String: SmartRules], mine: inout [String: Int64], now: Int64) -> [String: SmartRules] {
        for (id, rules) in restored { mine[id] = rules.filled ?? now }
        return restored.filter { $0.value.filled == nil }.mapValues { rules in
            var rules = rules
            rules.filled = now
            return rules
        }
    }

    /// Another device fills this playlist, and opening it here leaves its songs as they are: the rules ask for what only
    /// that one knows.
    /// - Parameter now: unix ms.
    public static func isFilledElsewhere(_ rules: SmartRules, mine: Int64?, now: Int64) -> Bool {
        rules.isUnderstood && asksForOwnFacts(rules) && !isKeeper(rules, mine: mine) && !isForgotten(rules, now: now)
    }

    private static func isForgotten(_ rules: SmartRules, now: Int64) -> Bool { rules.filled.map { now - $0 > forgotten } ?? true }

    /// Whether what the rules found goes into the playlist. One device keeps a playlist up to date (the one that filled it
    /// last), others only when their listener opens it; nobody writes what is there already, so two devices never answer
    /// each other, and nobody writes what it can't know.
    /// - Parameters:
    ///   - here: the playlist's songs now.
    ///   - mine: the `filled` this device wrote last.
    ///   - now: unix ms.
    public static func writes(_ rules: SmartRules, found: [String], here: [String], liked: Liked, mine: Int64?, look: Look, now: Int64) -> Bool {
        guard rules.isUnderstood, found != here else { return false }
        if look == .edited { return true }
        let needsLiked = needsLiked(rules)
        if needsLiked, liked == .part { return false }
        // Nobody is signed in: that doesn't mean nothing is liked.
        if liked == .none, asks(rules, for: [.liked]) { return false }
        if isKeeper(rules, mine: mine) { return true }
        // A device that knows nothing yet (new, or without the plays) doesn't empty what another one found.
        if look == .background || found.isEmpty { return false }
        // Two devices with different downloads would write over each other every time one is opened.
        let knowsLess = asksForOwnFacts(rules) || (needsLiked && liked == .none)
        return !knowsLess || isForgotten(rules, now: now)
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
                             downloads: some Sequence<(track: Track, date: Int64)>, dates: SongDates, bpm: (String) -> Double?,
                             traits: (String) -> (key: Int?, energy: Double?) = { _ in (nil, nil) }) -> [SmartSong] {
        var songs: [SmartSong] = []
        var places: [String: Int] = [:]
        // The song as a list has it, before the one from a play (a play keeps less).
        func place(_ track: Track) -> Int {
            let id = track.id
            if let place = places[id] { return place }
            places[id] = songs.count
            let measured = traits(id)
            songs.append(SmartSong(track, added: dates.date(id), bpm: bpm(id), key: measured.key, energy: measured.energy))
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
