import Foundation
import OpenMusicCore

/// What Songless remembers of YouTube from one launch to the next, so that starting the app again asks nothing twice (iOS
/// ends it often): the visitor id it was given, the stream links that still hold (about six hours), and the pause after
/// the bot check. A file in the app's cache; without it everything is asked for again.
final class YouTubeMemory: @unchecked Sendable {
    struct SavedStream: Codable {
        struct Silence: Codable {
            var url: URL
            var initRange: [Int]
            var indexRange: [Int]
        }

        var url: URL
        var headers: [String: String]
        var expires: Date
        var loudness: Double?
        var mime: String?
        var bitrate: Int?
        var duration: TimeInterval?
        var silence: Silence?
        var client: String
        var itag: Int?

        init?(_ resolution: YouTubeStreamResolver.Resolution) {
            let stream = resolution.stream
            guard let expires = stream.expiresAt, !stream.url.isFileURL else { return nil }
            url = stream.url
            headers = stream.httpHeaders
            self.expires = expires
            loudness = stream.loudnessDB
            mime = stream.mimeType
            bitrate = stream.bitrate
            duration = stream.duration
            client = resolution.client
            itag = resolution.itag
            if case .indexed(let url, _, let initRange, let indexRange)? = stream.silenceSource {
                silence = Silence(url: url, initRange: [initRange.lowerBound, initRange.upperBound],
                                  indexRange: [indexRange.lowerBound, indexRange.upperBound])
            }
        }

        var resolution: YouTubeStreamResolver.Resolution {
            var source: SilenceSource?
            if let silence, silence.initRange.count == 2, silence.indexRange.count == 2,
               silence.initRange[0] <= silence.initRange[1], silence.indexRange[0] <= silence.indexRange[1] {
                source = .indexed(url: silence.url, headers: headers, initRange: silence.initRange[0]...silence.initRange[1],
                                  indexRange: silence.indexRange[0]...silence.indexRange[1])
            }
            return .init(stream: PlayableStream(url: url, httpHeaders: headers, expiresAt: expires, loudnessDB: loudness, mimeType: mime,
                                                bitrate: bitrate, duration: duration, silenceSource: source), client: client, itag: itag)
        }

        /// Only what YouTube's own servers hand out, with more than ten minutes left: the file is no place to name
        /// another server.
        var isUsable: Bool {
            expires.timeIntervalSinceNow > 600 && Self.isYouTube(url) && (silence.map { Self.isYouTube($0.url) } ?? true)
        }

        static func isYouTube(_ url: URL) -> Bool {
            guard url.scheme == "https", let host = url.host?.lowercased() else { return false }
            return host.hasSuffix(".googlevideo.com") || host.hasSuffix(".youtube.com")
        }
    }

    struct Content: Codable {
        var version = 1
        var visitor: String?
        var pause: YouTubeBotCheck.Saved?
        /// By video id: what plays as it is, and the plain file (`processableStream`).
        var streams: [String: SavedStream] = [:]
        var files: [String: SavedStream] = [:]
    }

    static let maxStreams = 150

    private let file: URL
    private let delay: TimeInterval
    private let lock = NSLock()
    private var content: Content
    private var scheduled = false

    init(file: URL, delay: TimeInterval = 1) {
        self.file = file
        self.delay = delay
        var content = Content()
        if let data = try? Data(contentsOf: file) {
            if let saved = try? JSONDecoder().decode(Content.self, from: data), saved.version == 1 {
                content = saved
                content.streams = saved.streams.filter { $0.value.isUsable }
                content.files = saved.files.filter { $0.value.isUsable }
            } else {
                diag("youtube", "couldn't read what was remembered")
            }
        }
        self.content = content
        if let pause = content.pause { YouTubeBotCheck.restore(pause) }
        YouTubeBotCheck.changed = { [weak self] in self?.schedule() }
    }

    var saved: Content {
        lock.lock(); defer { lock.unlock() }
        return content
    }

    func set(visitor: String?) {
        change { $0.visitor = visitor }
    }

    func set(_ resolution: YouTubeStreamResolver.Resolution?, for videoId: String, asFile: Bool) {
        let saved = resolution.flatMap { SavedStream($0) }
        change { content in
            if asFile { content.files[videoId] = saved } else { content.streams[videoId] = saved }
        }
    }

    private func change(_ edit: (inout Content) -> Void) {
        lock.lock()
        edit(&content)
        Self.trim(&content.streams)
        Self.trim(&content.files)
        lock.unlock()
        schedule()
    }

    private static func trim(_ streams: inout [String: SavedStream]) {
        while streams.count > maxStreams, let oldest = streams.min(by: { $0.value.expires < $1.value.expires })?.key {
            streams[oldest] = nil
        }
    }

    private func schedule() {
        lock.lock()
        let start = !scheduled
        scheduled = true
        lock.unlock()
        guard start else { return }
        Task.detached(priority: .utility) { [delay] in
            try? await Task.sleep(for: .seconds(delay))
            self.save()
        }
    }

    func save() {
        lock.lock(); defer { lock.unlock() }
        scheduled = false
        content.pause = YouTubeBotCheck.saved
        guard let data = try? JSONEncoder().encode(content) else { return }
        try? FileManager.default.createDirectory(at: file.deletingLastPathComponent(), withIntermediateDirectories: true)
        // Read again when iOS wakes the app behind the lock screen.
        #if os(iOS)
        try? data.write(to: file, options: [.atomic, .completeFileProtectionUntilFirstUserAuthentication])
        #else
        try? data.write(to: file, options: .atomic)
        #endif
    }
}
