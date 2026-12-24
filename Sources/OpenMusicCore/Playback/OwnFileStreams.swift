import AVFoundation
import Foundation

/// Where the listener's own files are (docs/own-files.md), for the engine: the app knows them (`locate`), the engine plays,
/// measures and blends them as it does downloads. Nothing here asks a service, and nothing ever writes to a file or deletes one.
@MainActor
public final class OwnFileStreams {
    public static let shared = OwnFileStreams()

    /// The file of an own song on this device, its length as its reader measured it, and how loud it is once that is known
    /// (dB as `PlayableStream.loudnessDB`). Nil when it isn't here. Set by the app; asked often, so from memory.
    public var locate: @MainActor (Track) -> (url: URL, seconds: Double, loudness: Double?)? = { _ in nil }
    /// A song's loudness was measured (its `Track.id`, dB), once: the app keeps it for `locate`.
    public var measured: @MainActor (String, Double) -> Void = { _, _ in }

    /// What was measured since the app started, for streams looked up before.
    private var found: [String: Double] = [:]
    private var running: [String: Task<Double?, Never>] = [:]
    /// Silent ones, or not to be read: not tried again until the next launch.
    private var unmeasurable: Set<String> = []

    init() {}

    /// The song's file as a stream; nil when it isn't here (now).
    public func stream(for track: Track) -> PlayableStream? {
        guard track.provider == .local, let file = locate(track), file.url.isFileURL,
              FileManager.default.fileExists(atPath: file.url.path) else { return nil }
        return PlayableStream(url: file.url, loudnessDB: file.loudness ?? found[track.id], mimeType: Self.mimeType(file.url),
                              duration: file.seconds > 0 ? file.seconds : nil, audioID: track.id)
    }

    /// Why it doesn't play: gone, not to be read, or there and broken.
    static func failure(of file: URL) -> OwnFileError {
        guard FileManager.default.fileExists(atPath: file.path) else { return .missing }
        return FileManager.default.isReadableFile(atPath: file.path) ? .damaged : .unreadable
    }

    func loudness(of id: String) -> Double? { found[id] }

    /// Measures how loud an own file is, once, and tells the app. Nil when it can't be told.
    func measure(_ stream: PlayableStream) async -> Double? {
        guard stream.isOwnFile, let id = stream.audioID else { return nil }
        if let known = stream.loudnessDB ?? found[id] { return known }
        if let task = running[id] { return await task.value }
        guard !unmeasurable.contains(id) else { return nil }
        let task = Task(priority: .utility) { await LoudnessAnalyzer.relativeDB(of: stream) }
        running[id] = task
        let db = await task.value
        running[id] = nil
        guard let db, db.isFinite else {
            unmeasurable.insert(id)
            return nil
        }
        found[id] = db
        measured(id, db)
        return db
    }

    private static func mimeType(_ file: URL) -> String? {
        switch file.pathExtension.lowercased() {
        case "mp3": "audio/mpeg"
        case "m4a", "mp4", "m4b": "audio/mp4"
        case "aac": "audio/aac"
        case "flac": "audio/flac"
        case "wav": "audio/wav"
        case "aif", "aiff", "aifc": "audio/aiff"
        case "ogg", "oga", "opus": "audio/ogg"
        default: nil
        }
    }
}

/// Why one of the listener's files doesn't play. The words never name the file.
public enum OwnFileError: LocalizedError, Sendable, Equatable {
    case missing, unreadable, damaged

    public var errorDescription: String? {
        switch self {
        case .missing: String(localized: "File not found.", bundle: .app)
        case .unreadable: String(localized: "Songless isn't allowed to read this file.", bundle: .app)
        case .damaged: String(localized: "This file is damaged.", bundle: .app)
        }
    }
}

extension PlayableStream {
    /// One of the listener's own files, not a download or a kept song.
    var isOwnFile: Bool { isLocal && audioID?.hasPrefix("\(ProviderID.local.rawValue):") == true }

    /// A long own file (a set, an audiobook) is measured by pieces: it would be decoded for a minute, and held in memory, for
    /// its first and last seconds.
    var isMeasuredByPieces: Bool { isOwnFile && (duration ?? 0) >= PlayerController.longSetSeconds }

    /// The stream as AVFoundation opens it.
    func makeAsset() -> AVURLAsset {
        var options: [String: Any] = [:]
        if !httpHeaders.isEmpty { options["AVURLAssetHTTPHeaderFieldsKey"] = httpHeaders }
        // An MP3 with a changing bitrate and no table: its places and length are guessed otherwise.
        if isOwnFile { options[AVURLAssetPreferPreciseDurationAndTimingKey] = true }
        return AVURLAsset(url: url, options: options)
    }

    /// How long the file is by AVFoundation, which the player goes by (`AVPlaybackEngine.playableDuration`).
    func measuredLength(_ asset: AVURLAsset) async throws -> TimeInterval {
        let reported = try await asset.load(.duration).seconds
        guard let length = AVPlaybackEngine.playableDuration(reported: reported, expected: duration) ?? duration else {
            throw FragmentedMP4.Failure("no length")
        }
        return length
    }

    /// An error for the log. The system's words can name the file, which for an own one stays out of it.
    func logged(_ error: any Error) -> String {
        isOwnFile ? "\((error as NSError).domain) \((error as NSError).code)" : error.localizedDescription
    }
}
