import Foundation

public enum PlaybackState: String, Hashable, Sendable {
    case idle, loading, playing, paused, buffering, ended, failed
}

/// Events an engine reports to its owner (`PlayerController`).
public enum PlaybackEvent: Sendable {
    case state(PlaybackState)
    /// Periodic progress, at least every 0.5s while playing.
    case time(current: TimeInterval, duration: TimeInterval?)
    /// The current item played to the end on its own.
    case finished
    case failed(String)
}

/// Plays tracks for one provider.
///
/// `AVPlaybackEngine` (in OpenMusicCore) covers providers that can resolve a direct stream URL.
/// Providers that can't (Spotify) supply their own engine.
@MainActor
public protocol PlaybackEngine: AnyObject {
    /// Set by `PlayerController`. Engines call it on the main actor.
    var onEvent: (@MainActor (PlaybackEvent) -> Void)? { get set }

    /// Load and (optionally) start a track. Throws if the track can't be resolved.
    func load(_ track: Track, startAt: TimeInterval, autoplay: Bool) async throws
    func play()
    func pause()
    func stop()
    func seek(to seconds: TimeInterval)
    /// 0...1
    var volume: Float { get set }
    var currentTime: TimeInterval { get }
    var duration: TimeInterval? { get }
    /// Hint for gapless playback / preloading. Engines may ignore it.
    func prepareNext(_ track: Track?)
    /// The last `.failed` was the connection's fault and not the song's. False for engines that can't tell; the default.
    var failedForConnection: Bool { get }
    /// How fast the song's position moves now when that isn't the song's own tempo: a Flow transition plays the next song
    /// bent towards the last one's beat. Nil at the song's own tempo, and for engines that never bend (the default). Read
    /// by the controller with every event (`PlayerController.heardRate`).
    var heardRate: Double? { get }
    /// The song that took over by itself at the end of the last one (a crossfade, Flow, a gapless handover) and waits for the
    /// controller's load of it to adopt it; nil when none (the default).
    var handedOffTrackID: String? { get }
}

public extension PlaybackEngine {
    var failedForConnection: Bool { false }
    var heardRate: Double? { nil }
    var handedOffTrackID: String? { nil }
}

/// Engines that know where the current song starts for the listener (Skip Silence leaves out a silent intro), for
/// Repeat One. Others are sent back to 0 and told to play.
@MainActor
public protocol RestartingEngine: PlaybackEngine {
    /// Plays the current song from its start again and returns where that is. When the engine already went into the
    /// song's own start by itself (Repeat One with a transition, see `preparesItself`), it keeps that copy playing and
    /// returns where the copy is: no seek, no gap.
    func restart() -> TimeInterval
    /// Repeat One may hand it the playing song as the next one (`prepareNext(_:repeating:)`): with a crossfade or Flow it
    /// goes into the song's own start the way it goes into a next song (`RepeatTransition`); without one it ignores it
    /// and the song starts over at its end (`restart`). False: the default (Repeat One prepares nothing).
    var preparesItself: Bool { get }
    /// `prepareNext`, saying whether `track` is the playing song again because of Repeat One (`repeating`) and not the
    /// next queue entry: a song queued twice in a row is a next song like any other (gapless without a transition).
    func prepareNext(_ track: Track?, repeating: Bool)
    /// Repeat One doesn't start the song over after all (it ended again at once, `RepeatTransition.endedAtOnce`): a copy
    /// the engine went into by itself stops, as the song had stopped at its end.
    func dropRepeat()
}

public extension RestartingEngine {
    var preparesItself: Bool { false }
    func prepareNext(_ track: Track?, repeating: Bool) { prepareNext(track) }
    func dropRepeat() {}
}

/// Optional engine feature: telling that the song made ready as the next one can't be opened, as soon as that is known, so that
/// its copy (or another song) is there before the current one ends. C#: `IPrepareReportingEngine`.
@MainActor
public protocol PrepareReportingEngine: PlaybackEngine {
    /// Set by `PlayerController`: the song with this `Track.id` failed to open. Told each time it gave up on it, and never about a song
    /// that isn't the prepared one any more. After an error that is final (`LoadFailures.isFinal`) the engine doesn't try
    /// again by itself, only after another `prepareNext`.
    var onPrepareFailed: (@MainActor (_ trackID: String, _ error: any Error) -> Void)? { get set }
}

/// A resolved, directly playable stream.
public struct PlayableStream: Sendable, Hashable {
    public var url: URL
    public var httpHeaders: [String: String]
    public var expiresAt: Date?
    /// Loudness normalization in dB if the provider reports it (YouTube `loudnessDb`).
    public var loudnessDB: Double?
    public var mimeType: String?
    public var bitrate: Int?
    /// The stream's length in seconds if the service reports it (YouTube `videoDetails.lengthSeconds`).
    /// It can differ from the catalog's when the service plays another cut of the song.
    public var duration: TimeInterval?
    /// Where the start and end of the audio can be fetched on their own, for Skip Silence (`SilenceAnalyzer`).
    public var silenceSource: SilenceSource?
    /// The id of the song whose recording it is, when that isn't the track it was asked for: a download may hold another
    /// service's copy. Nil: the track's own.
    public var audioID: String?

    public init(url: URL, httpHeaders: [String: String] = [:], expiresAt: Date? = nil, loudnessDB: Double? = nil, mimeType: String? = nil, bitrate: Int? = nil, duration: TimeInterval? = nil, silenceSource: SilenceSource? = nil, audioID: String? = nil) {
        self.audioID = audioID
        self.duration = duration
        self.silenceSource = silenceSource
        self.url = url
        self.httpHeaders = httpHeaders
        self.expiresAt = expiresAt
        self.loudnessDB = loudnessDB
        self.mimeType = mimeType
        self.bitrate = bitrate
    }

    /// It is on this device: a download, a kept song or one of the listener's own files.
    public var isLocal: Bool { url.isFileURL }
}

/// Turns a track into a playable stream. Implemented by providers that use `AVPlaybackEngine`.
public protocol StreamResolver: Sendable {
    func resolveStream(for track: Track) async throws -> PlayableStream
    /// `forceRefresh: true` skips any cached stream and asks the service again. Recovery after a stream
    /// failed uses it, so a URL revoked before its nominal expiry isn't handed back.
    func resolveStream(for track: Track, forceRefresh: Bool) async throws -> PlayableStream
    /// The same audio as a stream an audio tap can process (a plain file, not HLS), always fresh, for Reduce Vocals
    /// (`VocalReduction`). Nil when the service has none; the default.
    func processableStream(for track: Track) async throws -> PlayableStream?
    /// The same, `forceRefresh: true` skipping a cached one (a recovery: the cached URL may be the one that failed).
    func processableStream(for track: Track, forceRefresh: Bool) async throws -> PlayableStream?
}

public extension StreamResolver {
    /// For resolvers without a cache.
    func resolveStream(for track: Track, forceRefresh: Bool) async throws -> PlayableStream {
        try await resolveStream(for: track)
    }

    func processableStream(for track: Track) async throws -> PlayableStream? { nil }

    /// For resolvers without a cache.
    func processableStream(for track: Track, forceRefresh: Bool) async throws -> PlayableStream? {
        try await processableStream(for: track)
    }
}

/// How to save a song's audio for offline listening: the requests whose bodies, joined in order, make one file
/// AVPlayer plays (a YouTube itag 140 file in 4 MB ranges, a SoundCloud HLS header and its segments).
public struct DownloadPlan: Sendable, Hashable, Codable {
    public struct Part: Sendable, Hashable, Codable {
        public var url: URL
        /// Request headers, a `Range` among them for a piece of one file.
        public var headers: [String: String]
        public init(url: URL, headers: [String: String] = [:]) {
            self.url = url
            self.headers = headers
        }
    }

    public var parts: [Part]
    /// "m4a" or "mp3".
    public var fileExtension: String
    /// The parts are fragmented MP4 segments: their `styp`/`sidx` boxes are left out when they are joined.
    public var segmented: Bool
    public var loudnessDB: Double?
    public var duration: TimeInterval?
    /// Where the audio came from, for the log ("itag 140", "aac_160k").
    public var label: String

    public init(parts: [Part], fileExtension: String, segmented: Bool = false, loudnessDB: Double? = nil, duration: TimeInterval? = nil, label: String = "") {
        self.parts = parts
        self.fileExtension = fileExtension
        self.segmented = segmented
        self.loudnessDB = loudnessDB
        self.duration = duration
        self.label = label
    }

    /// Splits one file of `length` bytes into ranged parts of `chunk` bytes (googlevideo serves whole files slowly,
    /// ranges at full speed).
    public static func ranges(of url: URL, length: Int, chunk: Int = 4 << 20, headers: [String: String]) -> [Part] {
        stride(from: 0, to: length, by: chunk).map { start in
            var h = headers
            h["Range"] = "bytes=\(start)-\(min(length, start + chunk) - 1)"
            return Part(url: url, headers: h)
        }
    }
}

/// Providers whose audio can be saved for offline listening.
public protocol DownloadPlanning: Sendable {
    func downloadPlan(for track: Track) async throws -> DownloadPlan
}
