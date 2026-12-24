import Foundation

/// How an album's or playlist's downloads stand: what the row under Play and Shuffle says. The listener's own files don't
/// count (docs/own-files.md, "Downloads").
public struct CollectionDownloads: Hashable, Sendable {
    /// What has become of one song.
    public enum Song: Hashable, Sendable { case none, waiting, saved, failed }

    public enum State: Hashable, Sendable {
        /// Every song is saved, and no page of the list is missing.
        case downloaded
        case downloading
        /// Songs are left to download (or to load first).
        case open
        /// Everything that could be saved is; the rest failed.
        case onlyFailuresLeft
    }

    public var done = 0
    public var busy = 0
    public var failed = 0
    /// Playable songs loaded so far.
    public var loaded = 0
    /// Pages of the list aren't loaded yet.
    public var isPartial: Bool
    /// The songs the service counts in the whole list.
    public var total: Int?

    public init(_ songs: some Sequence<Song>, isPartial: Bool = false, total: Int? = nil) {
        self.isPartial = isPartial
        self.total = total
        for song in songs {
            loaded += 1
            switch song {
            case .none: break
            case .waiting: busy += 1
            case .saved: done += 1
            case .failed: failed += 1
            }
        }
    }

    /// The same for songs that can be the listener's own files. Nil when there is nothing else: no row and no menu item then.
    public init?(_ tracks: [Track], isPartial: Bool = false, total: Int? = nil, standing: (Track) -> Song) {
        let others = Self.downloadable(tracks)
        guard !others.isEmpty || tracks.isEmpty else { return nil }
        self.init(others.map(standing), isPartial: isPartial, total: total)
    }

    /// The songs Download and Keep Downloaded may put into the queue: no own ones, and none that stands in for one.
    public static func downloadable(_ tracks: [Track]) -> [Track] { tracks.filter { !OwnShare.isOwnOrFor($0) } }

    public var state: State {
        if busy > 0 { return .downloading }
        if isPartial { return .open }
        if done == loaded { return .downloaded }
        return done + failed == loaded ? .onlyFailuresLeft : .open
    }

    /// The songs the whole list has, as far as known: the service's count while pages are missing (nil when it gives
    /// none), otherwise the loaded songs.
    public var count: Int? {
        guard isPartial else { return loaded }
        return total.map { max($0, loaded) }
    }
}
