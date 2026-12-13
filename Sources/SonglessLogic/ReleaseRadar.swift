import Foundation

/// Something an artist brought out, as a service lists it: an album, EP or single, or on SoundCloud a song.
public struct ArtistRelease: Codable, Hashable, Sendable {
    public var item: MediaItem
    /// The day it came out (`2026-03-14`), or as much as the service says: the year, or nothing.
    public var date: String?

    public init(item: MediaItem, date: String? = nil) {
        self.item = item
        self.date = date
    }

    /// An album with the day its service names, else its year.
    public init(_ album: Album) {
        self.init(item: .album(album), date: album.extra["releaseDate"] ?? album.year.map(String.init))
    }
}

/// "New Releases" of the artists the listener hears and follows: which artists are asked today and what of their answer is
/// new. Kept on this device only (`release-radar.json`). An artist's first answer only says what is already out: new is what
/// wasn't there the last time, and what came out in the last weeks where the service names the day.
/// Port: windows/src/OpenMusic.Core/Suggestions/ReleaseRadar.cs, the same rules.
public struct ReleaseRadar: Codable, Sendable, Equatable {
    /// Artists asked a day, each with one or two small requests, minutes apart.
    public static let perDay = 24
    /// Artists followed this way at most: every one gets its turn within a few days.
    public static let artistLimit = 120
    /// A release stays in the list this many days.
    public static let keptDays = 90
    /// At an artist's first answer, what came out within this many days is new.
    static let recentDays = 45
    static let playsNeeded = 3

    public struct Artist: Codable, Hashable, Sendable {
        public var name: String
        public var provider: ProviderID
        public var id: String

        public init(name: String, provider: ProviderID, id: String) {
            self.name = name
            self.provider = provider
            self.id = id
        }

        var key: String { "\(provider.rawValue):\(id)" }
    }

    public struct Release: Codable, Hashable, Sendable {
        public var item: MediaItem
        /// The artist it was found at.
        public var artist: String
        /// When it came out; the day it was found where the service names no day.
        public var day: String
    }

    struct Asked: Codable, Sendable, Equatable {
        var day: String
        /// What the artist had out, by `MediaItem.id`; nil until they answered once.
        var known: [String]?
    }

    var asked: [String: Asked] = [:]
    /// The day `count` is about.
    var today: String?
    /// Artists asked today.
    var count = 0
    /// The day YouTube asked for a check: it isn't asked again that day.
    var youTubeStopped: String?
    /// The day everyone due was asked: nothing is loaded to find that out again.
    var doneOn: String?
    /// What no notification told of yet, by `MediaItem.id`.
    var untold: [String]?
    /// The day of the last notification.
    var toldOn: String?
    /// The artists followed on each service (`ProviderID.rawValue`), as it last said.
    var followed: [String: Followed]?
    public private(set) var releases: [Release] = []

    struct Followed: Codable, Sendable, Equatable {
        var day: String
        var artists: [Artist]
    }

    public init() {}

    /// What a service said today whom the listener follows there: it isn't asked again that day, also after a restart.
    public mutating func follow(_ artists: [Artist], on service: ProviderID, day: String) {
        followed = (followed ?? [:]).merging([service.rawValue: Followed(day: day, artists: artists)]) { $1 }
    }

    public func knowsFollowed(on service: ProviderID, day: String) -> Bool { followed?[service.rawValue]?.day == day }

    /// Whether a service has to be asked for that today. YouTube isn't after its check, until tomorrow.
    public func asksFollowed(on service: ProviderID, day: String) -> Bool {
        !knowsFollowed(on: service, day: day) && !(service == .youtubeMusic && youTubeStopped == day)
    }

    /// The artists followed on these services, as last known.
    public func followed(on services: [ProviderID]) -> [Artist] { services.flatMap { followed?[$0.rawValue]?.artists ?? [] } }

    /// The artists worth asking about, most heard first, then those only followed. One that the listener blocked isn't.
    public static func artists(plays: [PlayRecord], followed: [Artist], now: Date, blocks: SuggestionBlocks = SuggestionBlocks()) -> [Artist] {
        struct Heard {
            var name: String
            var plays = 0
            var last: Date
            var pages: [Artist: Int] = [:]
        }
        var heard: [String: Heard] = [:]
        for play in plays where now.timeIntervalSince(play.at) < 365 * 86400 {
            guard let artist = play.track.artists.first, let key = SuggestionBlocks.artistKey(artist.name) else { continue }
            var entry = heard[key] ?? Heard(name: artist.name, last: play.at)
            entry.plays += 1
            entry.last = max(entry.last, play.at)
            if let id = artist.id, !id.isEmpty {
                entry.pages[Artist(name: artist.name, provider: play.track.provider, id: id), default: 0] += 1
            }
            heard[key] = entry
        }
        var seen: Set<String> = []
        var out: [Artist] = []
        let order = heard.filter { $0.value.plays >= playsNeeded }.sorted {
            ($0.value.plays, $0.value.last, $1.key) > ($1.value.plays, $1.value.last, $0.key)
        }
        for (key, entry) in order {
            // On the service they are heard on most.
            guard let page = entry.pages.max(by: { ($0.value, $1.key.key) < ($1.value, $0.key.key) })?.key,
                  !blocks.blocks(artist: entry.name), seen.insert(key).inserted else { continue }
            out.append(page)
        }
        for artist in followed {
            guard let key = SuggestionBlocks.artistKey(artist.name), !blocks.blocks(artist: artist.name), seen.insert(key).inserted else { continue }
            out.append(artist)
        }
        return Array(out.prefix(artistLimit))
    }

    /// Whom to ask today, in order: first those never asked, then those asked longest ago; none twice a day.
    public func due(_ artists: [Artist], day: String) -> [Artist] {
        let left = Self.perDay - (today == day ? count : 0)
        guard left > 0 else { return [] }
        let waiting = artists.filter { artist in
            (asked[artist.key]?.day ?? "") < day && !(artist.provider == .youtubeMusic && youTubeStopped == day)
        }
        let order = waiting.enumerated().sorted { a, b in
            (asked[a.element.key]?.day ?? "", a.offset) < (asked[b.element.key]?.day ?? "", b.offset)
        }
        return Array(order.prefix(left).map(\.element))
    }

    /// YouTube asked for a check: it is left alone until tomorrow.
    public mutating func stopYouTube(day: String) { youTubeStopped = day }

    /// The day's artists were all asked.
    public mutating func finish(day: String) { doneOn = day }

    public func isDone(day: String) -> Bool { doneOn == day }

    /// An artist couldn't be asked (gone, no connection): it counts as asked today, so the others get their turn.
    public mutating func missed(_ artist: Artist, day: String) {
        countOne(day)
        asked[artist.key] = Asked(day: day, known: asked[artist.key]?.known)
    }

    /// Takes in what an artist has out. Returns what is new.
    @discardableResult
    public mutating func learn(_ found: [ArtistRelease], of artist: Artist, day: String) -> [Release] {
        countOne(day)
        let answered = asked[artist.key]?.known, before = answered ?? []
        let known = Set(before)
        var new: [Release] = []
        for release in found where !known.contains(release.item.id) && isNew(release, first: answered == nil, day: day) {
            let date = release.date.flatMap { DayText.number($0) == nil ? nil : String($0.prefix(10)) }
            let out = Release(item: release.item, artist: artist.name, day: min(date ?? day, day))
            if !(releases + new).contains(where: { Self.isSame($0, out) }) { new.append(out) }
        }
        // What is announced for later is new when its day has come.
        let ids = found.filter { release in release.date.map { Self.age($0, on: day) >= -1 } ?? true }.map(\.item.id)
        asked[artist.key] = Asked(day: day, known: Array((ids + before.filter { !ids.contains($0) }).prefix(200)))
        releases = Self.unique(new + releases).filter { Self.age($0.day, on: day) <= Self.keptDays }
        if !new.isEmpty { untold = (untold ?? []) + new.map(\.item.id) }
        releases.sort { $0.day != $1.day ? $0.day > $1.day : $0.artist < $1.artist }
        return new
    }

    /// What to show, newest first: nothing of an artist the listener doesn't want suggested.
    public func shown(day: String, blocks: SuggestionBlocks = SuggestionBlocks()) -> [Release] {
        Self.unique(releases).filter { release in
            guard Self.age(release.day, on: day) <= Self.keptDays, !blocks.blocks(artist: release.artist) else { return false }
            if case .track(let track) = release.item { return !blocks.blocks(track) }
            return true
        }
    }

    /// Something was found that no notification told of.
    public var hasUntold: Bool { untold?.isEmpty == false }

    /// What a notification says now: everything found since the last one, newest first. Once a day at most; what comes
    /// later that day waits for the next one.
    public mutating func tell(day: String, blocks: SuggestionBlocks = SuggestionBlocks()) -> [Release] {
        guard let untold, toldOn != day else { return [] }
        let new = shown(day: day, blocks: blocks).filter { untold.contains($0.item.id) }
        self.untold = nil
        if !new.isEmpty { toldOn = day }
        return new
    }

    /// The notification is off: what was found so far isn't told when it is turned on.
    public mutating func keepQuiet() { untold = nil }

    /// Forgets the artists the listener doesn't hear any more.
    public mutating func forgetOthers(than artists: [Artist]) {
        let keys = Set(artists.map(\.key))
        asked = asked.filter { keys.contains($0.key) }
    }

    private mutating func countOne(_ day: String) {
        if today != day {
            today = day
            count = 0
        }
        count += 1
    }

    /// Not there the last time, and young enough: a service also adds an artist's old records, and shuffles what it shows.
    private func isNew(_ release: ArtistRelease, first: Bool, day: String) -> Bool {
        if let date = release.date, DayText.number(date) != nil {
            let age = Self.age(date, on: day)
            // Tomorrow's is out already: the services' day begins before the one west of them.
            return age >= -1 && age <= (first ? Self.recentDays : Self.keptDays)
        }
        guard !first, let year = release.date.flatMap({ Int($0.prefix(4)) }), let now = Int(day.prefix(4)) else { return false }
        // In January the last days' releases still carry last year.
        return year >= now || (year == now - 1 && day.dropFirst(5).hasPrefix("01"))
    }

    static func age(_ day: String, on today: String) -> Int {
        guard let then = DayText.number(day), let now = DayText.number(today) else { return 0 }
        return now - then
    }

    /// The same release: one by two artists found at both, one on two services, or twice in an answer (a deluxe edition
    /// beside the album keeps its name).
    private static func isSame(_ a: Release, _ b: Release) -> Bool {
        if a.item.id == b.item.id { return true }
        guard SongMatching.normalize(a.item.title) == SongMatching.normalize(b.item.title) else { return false }
        let one = SuggestionBlocks.artistKey(a.artist) ?? "", other = SuggestionBlocks.artistKey(b.artist) ?? ""
        return one == other || artists(of: a.item).contains(other) || artists(of: b.item).contains(one)
    }

    private static func artists(of item: MediaItem) -> [String] {
        let artists = switch item {
        case .track(let track): track.artists
        case .album(let album): album.artists
        default: [ArtistRef]()
        }
        return artists.compactMap { SuggestionBlocks.artistKey($0.name) }
    }

    /// Each once, whatever a file says: lists tell them apart by the item's id.
    private static func unique(_ releases: [Release]) -> [Release] {
        var ids: Set<String> = []
        return releases.filter { ids.insert($0.item.id).inserted }
    }
}
