import Foundation

/// Every liked song of the signed-in services, kept on the phone: for the hearts and for Search › Your Music, which
/// otherwise would only know each list's first page.
public struct LikedIndex: Codable, Hashable, Sendable {
    /// One service's liked songs, newest first.
    public struct Service: Codable, Hashable, Sendable {
        /// Whose they are (the account's id). Another account's are never shown.
        public var account: String
        public var tracks: [Track]
        /// The whole list has been read. Before that it is what was found so far.
        public var complete: Bool
        /// When the whole list was last read.
        public var read: Date?

        public init(account: String, tracks: [Track] = [], complete: Bool = false, read: Date? = nil) {
            self.account = account
            self.tracks = tracks
            self.complete = complete
            self.read = read
        }

        /// A like or unlike made in the app.
        public mutating func apply(_ track: Track, liked: Bool) {
            if !liked {
                tracks.removeAll { $0.id == track.id }
            } else if !tracks.contains(where: { $0.id == track.id }) {
                tracks.insert(track, at: 0)
            }
        }
    }

    /// By `ProviderID.rawValue`.
    public private(set) var services: [String: Service] = [:]

    public init() {}

    public subscript(id: ProviderID) -> Service? {
        get { services[id.rawValue] }
        set { services[id.rawValue] = newValue }
    }

    /// The ids of every song liked on `accounts` (each service's account now).
    public func ids(for accounts: [ProviderID: String]) -> Set<String> {
        var ids = Set<String>()
        for (id, account) in accounts {
            guard let service = self[id], service.account == account else { continue }
            ids.formUnion(service.tracks.map(\.id))
        }
        return ids
    }
}

/// What "Play my liked songs" starts with: the lists kept on this device. Only a service whose list isn't known in full is
/// asked, and without a connection what was found of it so far has to do.
public struct LikedStart: Sendable {
    public private(set) var songs: [Track] = []
    /// Services to ask for their first page.
    public private(set) var ask: [ProviderID] = []
    /// A service's songs aren't known and can't be asked for now.
    public private(set) var isCutOff = false

    public init(_ lists: [(id: ProviderID, songs: [Track], isComplete: Bool)], online: Bool) {
        for list in lists {
            if list.isComplete || !online {
                songs += list.songs
                if !list.isComplete, list.songs.isEmpty { isCutOff = true }
            } else {
                ask.append(list.id)
            }
        }
    }
}

/// Reading one service's liked songs, page by page from the newest. The whole list when nothing is known yet, when the
/// last try stopped halfway, or a week after the last time (songs unliked elsewhere); otherwise only until the pages
/// meet what is known already, which is usually the first one.
public struct LikedWalk: Sendable {
    public static let wholeListEvery: TimeInterval = 7 * 86_400
    public static let maxPages = 400

    private let known: LikedIndex.Service
    private let places: [String: Int]
    private var found: [Track] = []
    private var seen: Set<String> = []
    private var pages = 0
    /// The last page's last song in the known list, once the pages met it.
    private var met: Int?
    private var reachedEnd = false
    private var atLimit = false
    /// The whole list is read, not only what's new.
    public let isWhole: Bool

    public init(_ known: LikedIndex.Service?, account: String, now: Date = Date()) {
        let mine = known.flatMap { $0.account == account ? $0 : nil }
        self.known = mine ?? LikedIndex.Service(account: account)
        places = Dictionary((mine?.tracks ?? []).enumerated().map { ($1.id, $0) }, uniquingKeysWith: { first, _ in first })
        isWhole = mine?.read.map { now.timeIntervalSince($0) > Self.wholeListEvery } ?? true
    }

    /// Takes a page and returns the token to go on with, nil when the walk is over.
    public mutating func take(_ page: [Track], asked: String?, next: String?) -> String? {
        pages += 1
        found += page.filter { seen.insert($0.id).inserted }
        guard let next, next != asked else {
            reachedEnd = true
            return nil
        }
        if !isWhole, let last = meets(page) {
            met = last
            return nil
        }
        if pages >= Self.maxPages {
            atLimit = true
            return nil
        }
        return next
    }

    /// Every song of the page is known and they follow each other as they did (a few unliked ones between them are
    /// fine): from here on the known list holds. A song liked again moved to the top, so it alone proves nothing.
    private func meets(_ page: [Track]) -> Int? {
        let at = page.map { places[$0.id] }
        guard !at.isEmpty, !at.contains(nil) else { return nil }
        let places = at.compactMap { $0 }
        guard zip(places, places.dropFirst()).allSatisfy({ $0 < $1 }), let first = places.first, let last = places.last,
              last - first < page.count + max(1, page.count / 2) else { return nil }
        return last
    }

    /// The liked songs as known now: after the walk, in the middle of it, or after it broke off.
    public func service(now: Date = Date()) -> LikedIndex.Service {
        var out = known
        if reachedEnd {
            out.tracks = found
            out.complete = true
            out.read = now
            return out
        }
        let rest = met.map { known.tracks.dropFirst($0 + 1) } ?? known.tracks[...]
        out.tracks = found + rest.filter { !seen.contains($0.id) }
        if atLimit {
            out.complete = false
            out.read = now
        }
        return out
    }
}
