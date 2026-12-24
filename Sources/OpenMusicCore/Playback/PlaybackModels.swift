import Foundation

public enum RepeatMode: String, CaseIterable, Sendable, Codable {
    case off, all, one
}

/// Where the music in the queue came from. Drives the "Playing from …" label.
public struct PlaybackContext: Hashable, Sendable, Codable {
    public enum Kind: String, Hashable, Sendable, Codable {
        case album, playlist, artist, radio, search, library, likedSongs, autoplay, other
    }

    public var kind: Kind
    /// Provider-native id of the album/playlist/artist, when there is one.
    public var id: String?
    public var title: String
    public var provider: ProviderID?

    public init(kind: Kind, id: String? = nil, title: String, provider: ProviderID? = nil) {
        self.kind = kind
        self.id = id
        self.title = title
        self.provider = provider
    }

    public static func album(_ album: Album) -> PlaybackContext {
        PlaybackContext(kind: .album, id: album.providerID, title: album.title, provider: album.provider)
    }

    public static func playlist(_ playlist: Playlist) -> PlaybackContext {
        PlaybackContext(kind: .playlist, id: playlist.providerID, title: playlist.title, provider: playlist.provider)
    }

    public static func artist(_ artist: Artist) -> PlaybackContext {
        PlaybackContext(kind: .artist, id: artist.providerID, title: artist.name, provider: artist.provider)
    }

    public static func radio(title: String, seedID: String? = nil, provider: ProviderID? = nil) -> PlaybackContext {
        PlaybackContext(kind: .radio, id: seedID, title: title, provider: provider)
    }

    public static let autoplay = PlaybackContext(kind: .autoplay, title: "Autoplay")

    /// "Playing from Discovery", "Playing from Daft Punk Radio", "Autoplay".
    public var label: String {
        switch kind {
        case .autoplay: "Autoplay"
        case .radio: title.hasSuffix("Radio") ? "Playing from \(title)" : "Playing from \(title) Radio"
        default: "Playing from \(title)"
        }
    }
}

/// One entry in the play queue. `uid` keeps duplicates of the same track distinct.
public struct QueueEntry: Identifiable, Hashable, Sendable, Codable {
    public var uid: UUID
    public var track: Track
    /// True when the entry was added by autoplay/radio rather than by the user.
    public var isAutoplay: Bool
    /// True when the user added it with Play Next / Add to Queue / insert, rather than it coming from the played context.
    /// User-queued entries are never shuffled, matching Apple Music's "Playing Next".
    public var isUserQueued: Bool
    /// True when Shuffle & Discover put it between the queue's own songs (`ShuffleDiscovery`).
    public var isDiscovery: Bool
    /// The album/playlist/radio this entry came from.
    public var context: PlaybackContext?
    /// The song `track` is a copy of, while it plays from there because of `PlayerController.playsElsewhere`: it comes back
    /// when the copy can't play or another service is chosen.
    public var playsFor: Track?
    /// What the entry is, when nothing else says so: `PlaylistRepeat`'s words, from the device that sent it, or that the
    /// listener moved it.
    public var origin: String?

    public var id: UUID { uid }

    public init(track: Track, isAutoplay: Bool = false, isUserQueued: Bool = false, isDiscovery: Bool = false, context: PlaybackContext? = nil,
                origin: String? = nil, uid: UUID = UUID()) {
        self.uid = uid
        self.track = track
        self.isAutoplay = isAutoplay
        self.isUserQueued = isUserQueued
        self.isDiscovery = isDiscovery
        self.context = context
        self.origin = origin
    }

    private enum CodingKeys: String, CodingKey { case uid, track, isAutoplay, isUserQueued, isDiscovery, context, playsFor, origin }

    public init(from decoder: any Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        uid = try c.decode(UUID.self, forKey: .uid)
        track = try c.decode(Track.self, forKey: .track)
        isAutoplay = try c.decodeIfPresent(Bool.self, forKey: .isAutoplay) ?? false
        isUserQueued = try c.decodeIfPresent(Bool.self, forKey: .isUserQueued) ?? false
        isDiscovery = try c.decodeIfPresent(Bool.self, forKey: .isDiscovery) ?? false
        context = try c.decodeIfPresent(PlaybackContext.self, forKey: .context)
        playsFor = try c.decodeIfPresent(Track.self, forKey: .playsFor)
        origin = try c.decodeIfPresent(String.self, forKey: .origin)
    }

    /// `isDiscovery`, `playsFor` and `origin` are written only when there is something to say: the JSON stays as other versions know it.
    public func encode(to encoder: any Encoder) throws {
        var c = encoder.container(keyedBy: CodingKeys.self)
        try c.encode(uid, forKey: .uid)
        try c.encode(track, forKey: .track)
        try c.encode(isAutoplay, forKey: .isAutoplay)
        try c.encode(isUserQueued, forKey: .isUserQueued)
        if isDiscovery { try c.encode(true, forKey: .isDiscovery) }
        try c.encodeIfPresent(context, forKey: .context)
        try c.encodeIfPresent(playsFor, forKey: .playsFor)
        try c.encodeIfPresent(origin, forKey: .origin)
    }
}

/// A track the listener actually heard (30 s, or half its length if shorter).
public struct PlayedTrack: Hashable, Sendable, Codable, Identifiable {
    public var track: Track
    public var playedAt: Date
    public var context: PlaybackContext?

    public var id: String { "\(track.id)@\(playedAt.timeIntervalSince1970)" }

    public init(track: Track, playedAt: Date, context: PlaybackContext? = nil) {
        self.track = track
        self.playedAt = playedAt
        self.context = context
    }
}

public enum SleepTimer: Hashable, Sendable {
    case off
    /// Pause at this wall-clock time.
    case at(Date)
    /// Pause when the current track finishes.
    case endOfTrack
    /// Pause when the last song of the playlist or album finishes: the last one not added by Autoplay.
    case endOfList

    public var isActive: Bool { self != .off }
}

/// Coarse change notifications for system integrations (Now Playing, persistence).
/// Not sent for every time tick; SwiftUI should observe `PlayerController` directly.
public enum PlayerChange: Hashable, Sendable {
    /// The current entry changed (or was loaded).
    case track
    /// `state` changed.
    case state
    /// Entries were added, removed or reordered, or shuffle/repeat changed.
    case queue
    /// The position jumped (seek, restore), the duration became known, or how fast the position moves changed (the tempo,
    /// a Flow transition's bend: `heardRate`).
    case timing
}

/// Off, Shuffle, and Shuffle & Discover (`ShuffleDiscovery`).
public enum ShuffleMode: Sendable, Hashable, CaseIterable {
    case off, on, discover

    /// What a tap on the shuffle button sets next.
    public var next: ShuffleMode {
        switch self {
        case .off: .on
        case .on: .discover
        case .discover: .off
        }
    }
}

/// Everything needed to put the player back where it was. Written by `QueuePersistence`.
public struct PlayerSnapshot: Codable, Sendable, Equatable {
    public static let currentVersion = 1

    public var version: Int
    public var queue: [QueueEntry]
    public var currentIndex: Int?
    public var position: TimeInterval
    public var shuffle: Bool
    /// Shuffle & Discover; only written when it is on.
    public var discover: Bool?
    public var repeatMode: RepeatMode
    /// Pre-shuffle order of the queue (uids), so unshuffle still works after a relaunch.
    public var originalOrder: [UUID]?
    public var recentlyPlayed: [PlayedTrack]
    public var savedAt: Date
    /// The queue was started, or got songs, in a Private Session; only written then.
    public var isPrivate: Bool?
    /// Where long sets were left, by song (`PlayerController.longSetSeconds`); only written when there are.
    public var longSpots: [String: TimeInterval]?

    public init(
        queue: [QueueEntry],
        currentIndex: Int?,
        position: TimeInterval,
        shuffle: Bool,
        discover: Bool? = nil,
        repeatMode: RepeatMode,
        originalOrder: [UUID]?,
        recentlyPlayed: [PlayedTrack],
        savedAt: Date,
        isPrivate: Bool? = nil,
        longSpots: [String: TimeInterval]? = nil
    ) {
        self.version = Self.currentVersion
        self.queue = queue
        self.currentIndex = currentIndex
        self.position = position
        self.shuffle = shuffle
        self.discover = discover
        self.repeatMode = repeatMode
        self.originalOrder = originalOrder
        self.recentlyPlayed = recentlyPlayed
        self.savedAt = savedAt
        self.isPrivate = isPrivate
        self.longSpots = longSpots
    }
}

/// Optional engine features. `AVPlaybackEngine` implements all of them; engines that drive
/// another app (Spotify) don't conform and the controller skips them.
@MainActor
public protocol ConfigurableAudioEngine: PlaybackEngine {
    /// Apply `PlayableStream.loudnessDB` so tracks play at a similar level.
    var normalizationEnabled: Bool { get set }
    /// Seconds to overlap the end of a track with the start of the next one. 0 disables.
    var crossfadeDuration: TimeInterval { get set }
    /// CoreAudio device UID to play through, nil for the system default.
    var outputDeviceUID: String? { get set }
}

/// Optional engine feature: reporting a song's real length as soon as its stream is resolved, before it
/// plays. `AVPlaybackEngine` reports the length the service gives with the stream, both for the song it
/// loads and for the next one it prepares, so the queue can show it without another request.
@MainActor
public protocol DurationReportingEngine: PlaybackEngine {
    /// Set by `PlayerController`: the stream for the song with this `Track.id` is this many seconds long.
    var onDurationResolved: (@MainActor (_ trackID: String, _ seconds: TimeInterval) -> Void)? { get set }
}
