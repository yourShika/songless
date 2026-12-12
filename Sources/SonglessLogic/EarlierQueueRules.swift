import Foundation

extension Track {
    /// What a song's own settings (tempo, start and end, transitions) are kept under: the listed song's id, also while a
    /// stand-in from another service plays for it.
    public var settingsID: String { extra["substituteFor"] ?? id }
}

/// Which replaced queues are worth keeping ("Earlier Queues"), on what matters about a queue only: the songs, where each
/// came from and the place. Port: `EarlierQueue` in windows/src/OpenMusic.Core/Playback/EarlierQueues.cs, the same rules.
public struct QueueOutline: Sendable, Hashable {
    public struct Song: Sendable, Hashable {
        /// `Track.settingsID`.
        public var id: String
        /// The album, playlist or radio it came from, as text; nil when it came from none with an id.
        public var source: String?
        public var isAutoplay: Bool
        public var isUserQueued: Bool
        public var isDiscovery: Bool

        public init(id: String, source: String? = nil, isAutoplay: Bool = false, isUserQueued: Bool = false, isDiscovery: Bool = false) {
            self.id = id
            self.source = source
            self.isAutoplay = isAutoplay
            self.isUserQueued = isUserQueued
            self.isDiscovery = isDiscovery
        }
    }

    public var songs: [Song]
    public var currentIndex: Int
    /// The current song is a mix or a set left in the middle (`ContinueListening.isLongPlace`).
    public var isInLongSong: Bool

    public init(songs: [Song], currentIndex: Int = 0, isInLongSong: Bool = false) {
        self.songs = songs
        self.currentIndex = currentIndex
        self.isInLongSong = isInLongSong
    }

    /// How many earlier queues are kept.
    public static let limit = 5

    private var own: [Song] { songs.filter { !$0.isAutoplay } }
    private var waiting: ArraySlice<Song> { songs.dropFirst(currentIndex + 1) }

    /// One song alone, or Autoplay's songs alone, is no queue to come back to, unless the one is a long mix that isn't over.
    public var isWorthKeeping: Bool {
        own.count >= 2 || (isInLongSong && songs.indices.contains(currentIndex) && !songs[currentIndex].isAutoplay)
    }

    /// Whether this and `other` are the same list: the same songs, or the same album, playlist or radio with nothing of
    /// the listener's own added to this one (a long playlist starts with its first page and grows).
    public func isSameList(as other: QueueOutline) -> Bool {
        let mine = own, others = other.own
        if Set(mine.map(\.id)) == Set(others.map(\.id)) { return true }
        guard !songs.contains(where: \.isUserQueued), let source = mine.first?.source, !others.isEmpty else { return false }
        return (mine + others).allSatisfy { $0.isDiscovery || $0.source == source }
    }

    /// Whether to offer the way back at once: songs the listener had queued still waited, or one song alone takes the
    /// place of a list that wasn't over. Another album chosen on purpose says nothing.
    public func isMissed(replacedBy other: QueueOutline) -> Bool {
        waiting.contains(where: \.isUserQueued) || (waiting.contains { !$0.isAutoplay } && other.own.count < 2)
    }

    /// The kept queues after `current` was replaced by `replacement`, newest first, or nil when nothing is to be kept.
    /// The list started now, or an older state of the one kept now, isn't an earlier queue any more; one started in a
    /// Private Session (`inPrivate`) is, since it won't come back here.
    public static func keeping<Kept>(_ current: QueueOutline, replacedBy replacement: QueueOutline, inPrivate: Bool = false, in kept: [Kept], as new: @autoclosure () -> Kept,
                                     outline: (Kept) -> QueueOutline) -> [Kept]? {
        guard current.isWorthKeeping, !current.isSameList(as: replacement) else { return nil }
        let others = kept.filter { old in
            let old = outline(old)
            return !old.isSameList(as: current) && (inPrivate || !old.isSameList(as: replacement))
        }
        return Array(([new()] + others).prefix(limit))
    }
}
