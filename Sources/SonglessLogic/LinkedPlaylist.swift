import Foundation

// Keep Linked: a Songless playlist that follows a playlist on a service (collection `link`, hub/PROTOCOL.md 7a). One way
// only: new songs there come in, nothing is ever written to the service.
// Port: windows/src/OpenMusic.Core/Library/LinkedPlaylist.cs; both run Fixtures/linked-playlists.json.

/// What a linked playlist follows and how far it got, as the hub and the backup carry it. The id is the playlist's.
public struct PlaylistLink: Codable, Hashable, Sendable {
    /// What happens here to a song that was removed there.
    public enum Removal: String, CaseIterable, Sendable {
        /// Songless shows them, and the listener chooses.
        case ask
        case keep, remove
    }

    public struct Source: Codable, Hashable, Sendable {
        public var provider: String
        public var id: String
        public var title: String

        public init(provider: String, id: String, title: String) {
            self.provider = provider
            self.id = id
            self.title = title
        }
    }

    public var source: Source
    /// A `Removal`, or one of a later version (which counts as `ask`).
    public var removed: String
    /// Also look by itself, at most once a day. Off until the listener turns it on.
    public var daily: Bool?
    /// When the playlist there was last compared, unix ms.
    public var checked: Int64?
    /// What the service calls that version of the playlist, when it says: the same one needs no second look.
    public var version: String?
    /// The songs that were there then. What isn't among them and is in the playlist is the listener's own.
    public var songs: [String]?
    /// Songs that were there too, but the playlist here had them already when they appeared there: they stay the listener's
    /// own, and are never asked about nor removed.
    public var own: [String]?
    /// Songs that are no longer there and wait for the listener's choice.
    public var gone: [String]?

    public init(source: Source, removed: Removal = .ask, daily: Bool = false, checked: Int64? = nil, version: String? = nil, songs: [String]? = nil) {
        self.source = source
        self.removed = removed.rawValue
        self.daily = daily ? true : nil
        self.checked = checked
        self.version = version
        self.songs = songs
    }

    public init(from decoder: any Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        source = try c.decode(Source.self, forKey: .source)
        removed = (try? c.decodeIfPresent(String.self, forKey: .removed)) ?? Removal.ask.rawValue
        daily = try? c.decodeIfPresent(Bool.self, forKey: .daily)
        let time = (try? c.decodeIfPresent(Double.self, forKey: .checked)) ?? nil
        checked = time.flatMap { $0.isFinite && abs($0) <= 9_000_000_000_000_000 ? Int64($0) : nil }
        version = try? c.decodeIfPresent(String.self, forKey: .version)
        songs = try? c.decodeIfPresent([String].self, forKey: .songs)
        own = try? c.decodeIfPresent([String].self, forKey: .own)
        gone = try? c.decodeIfPresent([String].self, forKey: .gone)
    }

    public var removal: Removal { Removal(rawValue: removed) ?? .ask }

    /// More songs than that a link doesn't follow: its record has to fit the hub's.
    public static let mostSongs = 10_000
    /// Opening the playlist looks again after this long, and by itself after a day.
    public static let openedAgain: Int64 = 30 * 60_000
    public static let dailyAgain: Int64 = 24 * 3_600_000

    /// Whether it is time to look (unix ms). A time in the future (a clock that was wrong) counts as long ago.
    /// - Parameter tried: when this device last looked by itself, with or without success: once a day is once a day.
    public func isDue(now: Int64, opened: Bool, tried: Int64? = nil) -> Bool {
        func isOver(_ last: Int64?, _ after: Int64) -> Bool {
            guard let last, last <= now else { return true }
            return now - last >= after
        }
        if opened { return isOver(checked, Self.openedAgain) }
        return daily == true && isOver(checked, Self.dailyAgain) && isOver(tried, Self.dailyAgain)
    }

    /// What looking found.
    public struct Change: Sendable {
        /// New there: they come in at the end, in their order.
        public var add: [Track] = []
        /// Removed there, and to be removed here.
        public var remove: [String] = []
        /// The link as it is after that.
        public var link: PlaylistLink

        public var isEmpty: Bool { add.isEmpty && remove.isEmpty }
    }

    /// Compares what is there now with what was there last time.
    /// - Parameters:
    ///   - there: the playlist's songs on the service.
    ///   - isWhole: all of them were loaded. With a part, songs come in, but none counts as removed.
    ///   - here: the ids of the songs in the Songless playlist.
    public func compare(there: [Track], isWhole: Bool, here: [String], version: String? = nil, now: Int64) -> Change {
        var link = self
        link.checked = now
        let songs = Mix.songs(there)
        let ids = songs.map(\.id)
        let wasOwn = Set(own ?? []), asked = Set(gone ?? [])
        let known = Set(self.songs ?? []).union(wasOwn), mine = Set(here), now = Set(ids)
        // A playlist that is empty all of a sudden was made private, or the service said nothing: no reason to lose songs.
        let isWhole = isWhole && !(ids.isEmpty && !known.isEmpty)
        var change = Change(link: link)
        change.add = songs.filter { !known.contains($0.id) && !mine.contains($0.id) }
        func keep(_ all: some Sequence<String>) {
            // One that waited and is back came from there.
            func isOwn(_ id: String) -> Bool { wasOwn.contains(id) || (!known.contains(id) && mine.contains(id) && !asked.contains(id)) }
            let kept = Array(all.prefix(Self.mostSongs)), own = kept.filter(isOwn)
            change.link.songs = kept.filter { !isOwn($0) }
            change.link.own = own.isEmpty ? nil : own
        }
        guard isWhole else {
            keep((self.songs ?? []) + (own ?? []) + ids.filter { !known.contains($0) })
            change.link.version = nil
            return change
        }
        let waiting = (gone ?? []).filter { mine.contains($0) && !now.contains($0) }
        let vanished = (self.songs ?? []).filter { mine.contains($0) && !now.contains($0) && !waiting.contains($0) }
        keep(ids)
        change.link.version = version
        switch removal {
        case .ask: change.link.gone = waiting + vanished
        case .keep: change.link.gone = nil
        case .remove:
            change.remove = waiting + vanished
            change.link.gone = nil
        }
        if change.link.gone?.isEmpty == true { change.link.gone = nil }
        return change
    }

    /// The listener's choice for songs that are removed there. "Remove" also takes the ones that were waiting, "keep" lets
    /// them stay.
    /// - Returns: the songs to take out now.
    public mutating func choose(_ removal: Removal) -> [String] {
        removed = removal.rawValue
        guard removal != .ask, let waiting = gone else { return [] }
        gone = nil
        return removal == .remove ? waiting : []
    }

    /// The listener chose for songs that are no longer there (kept or removed): they aren't asked about again.
    public mutating func settle(_ ids: [String]) {
        let left = (gone ?? []).filter { !ids.contains($0) }
        gone = left.isEmpty ? nil : left
    }
}
