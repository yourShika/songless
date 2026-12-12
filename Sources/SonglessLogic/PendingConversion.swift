import Foundation

/// A converted playlist on its way to a service: the playlist exists there, and its songs go in one batch after the other.
/// Kept (in a file) until all are in, so a conversion that broke off goes on where it stopped instead of making a second
/// playlist.
public struct PendingConversion: Codable, Hashable, Sendable {
    /// What is converted (the app's own key for it).
    public var source: String
    public var target: ProviderID
    /// The playlist made on the service.
    public var playlist: Playlist
    /// Every song that belongs in it, in order.
    public var tracks: [Track]
    /// How many of them, from the first, are in.
    public private(set) var done: Int
    public var date: Date

    public init(source: String, target: ProviderID, playlist: Playlist, tracks: [Track], date: Date) {
        self.source = source
        self.target = target
        self.playlist = playlist
        self.tracks = tracks
        self.done = 0
        self.date = date
    }

    public var isFinished: Bool { done >= tracks.count }

    /// The songs the next request adds.
    public func next(_ size: Int) -> [Track] { Array(tracks.dropFirst(max(0, done)).prefix(max(1, size))) }

    /// A request for `count` songs went through.
    public mutating func added(_ count: Int) { done = min(tracks.count, done + max(0, count)) }

    /// The last request got no answer, and the service now counts `count` songs in the playlist: exactly one batch more
    /// than known means it went through after all, and those songs aren't added twice.
    public mutating func settle(count: Int, batch size: Int) {
        let batch = next(size).count
        if batch > 0, count == done + batch { added(batch) }
    }
}
