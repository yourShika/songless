import AVFoundation
import Foundation
import OpenMusicCore

/// A short, muted loop of a song's music video, shown behind Now Playing like Spotify's Canvas.
public enum CanvasClip: Sendable, Hashable {
    /// Cut once and kept in Caches: loops without using the network again.
    case file(URL)
    /// Cutting failed: loop this range of the remote video instead.
    case stream(URL, start: TimeInterval, length: TimeInterval, userAgent: String)
}

/// Finds a song's YouTube Music copy and its official video from title, artists and length alone.
enum SongMatcher {
    /// Lowercased, without bracketed extras ("(Official Video)", "[Remastered]", "(feat. …)") and punctuation.
    static func normalize(_ text: String) -> String { SongMatching.normalize(text) }

    /// How well `candidate` stands for `target`. Title and an artist must agree; length breaks ties.
    static func score(_ candidate: Track, for target: Track, lengthSlack: TimeInterval) -> Int {
        let want = normalize(target.title)
        let have = normalize(candidate.title)
        guard !want.isEmpty, !have.isEmpty else { return 0 }
        var score = 0
        if have == want { score += 4 } else if have.contains(want) || want.contains(have) { score += 2 } else { return 0 }
        let artists = target.artists.map { normalize($0.name) }.filter { !$0.isEmpty }
        let line = normalize(candidate.artistLine + " " + candidate.title)
        if artists.contains(where: { line.contains($0) }) { score += 3 } else if !artists.isEmpty { return 0 }
        if let a = candidate.duration, let b = target.duration {
            let diff = abs(a - b)
            if diff <= 3 { score += 2 } else if diff <= lengthSlack { score += 1 } else { score -= 3 }
        }
        return score
    }

    static func best(_ candidates: [Track], for target: Track, lengthSlack: TimeInterval, minimum: Int = 6) -> Track? {
        candidates
            .map { ($0, score($0, for: target, lengthSlack: lengthSlack)) }
            .filter { $0.1 >= minimum }
            .max { $0.1 < $1.1 }?.0
    }
}

extension InnerTubeClient {
    /// Search limited to videos (official music videos and uploads).
    func searchVideos(_ query: String) async throws -> [Track] {
        let root = try await post("search", body: ["query": query, "params": "EgWKAQIQAWoMEA4QChADEAQQCRAF"], cacheable: true)
        return PageParser.search(root, scope: .songs).tracks
    }
}

/// Cuts a few seconds out of a remote video into a local file, without re-encoding.
enum CanvasCutter {
    static func cut(_ url: URL, userAgent: String, start: TimeInterval, length: TimeInterval, to file: URL) async throws {
        let asset = AVURLAsset(url: url, options: [AVURLAssetHTTPUserAgentKey: userAgent])
        guard let export = AVAssetExportSession(asset: asset, presetName: AVAssetExportPresetPassthrough) else {
            throw CocoaError(.featureUnsupported)
        }
        export.timeRange = CMTimeRange(start: CMTime(seconds: start, preferredTimescale: 600),
                                       duration: CMTime(seconds: length, preferredTimescale: 600))
        try? FileManager.default.removeItem(at: file)
        try await export.export(to: file, as: .mp4)
    }

    /// `cut`, given up after `seconds`.
    static func cut(_ url: URL, userAgent: String, start: TimeInterval, length: TimeInterval, to file: URL, timeout seconds: Double) async throws {
        try await withThrowingTaskGroup(of: Void.self) { group in
            group.addTask { try await cut(url, userAgent: userAgent, start: start, length: length, to: file) }
            group.addTask {
                try await Task.sleep(for: .seconds(seconds))
                throw CancellationError()
            }
            defer { group.cancelAll() }
            try await group.next()
        }
    }

    /// Keeps the newest 60 clips (8 s of 1080p is about 4 MB, so about 250 MB).
    static func trim(_ folder: URL) {
        let keys: [URLResourceKey] = [.contentModificationDateKey]
        guard let files = try? FileManager.default.contentsOfDirectory(at: folder, includingPropertiesForKeys: keys), files.count > 60 else { return }
        let dated = files.map { ($0, (try? $0.resourceValues(forKeys: Set(keys)).contentModificationDate) ?? .distantPast) }
        for (url, _) in dated.sorted(by: { $0.1 > $1.1 }).dropFirst(60) { try? FileManager.default.removeItem(at: url) }
    }
}

extension YouTubeMusicProvider {
    public static let canvasLength: TimeInterval = 8

    /// The YouTube Music copy of a song from another service, shown with the original's title and cover.
    /// Nil when nothing matches well enough (title and artist must agree).
    public func matchSong(_ track: Track) async -> Track? {
        let query: String
        var found: Track?
        if track.provider == .soundcloud {
            // An upload's title holds the artist, the version and junk ("Artist - Song (sped up) [Free DL]").
            let upload = SongMatching.Upload(track)
            query = upload.query
            var best = (try? await client.search(query, scope: .songs)).flatMap { upload.best($0.tracks.filter(\.isPlayable)) }
            if (best?.score ?? 0) < SongMatching.Upload.sureScore, let videos = try? await client.searchVideos(query),
               let video = upload.best(videos.filter(\.isPlayable)), video.score > (best?.score ?? 0) + 4 {
                // Fan edits ("sped up", "hardstyle") are often only uploaded videos.
                best = video
            }
            found = best?.track
        } else {
            query = ([track.artists.first?.name, track.title].compactMap { $0 }).joined(separator: " ")
            if let results = try? await client.search(query, scope: .songs) {
                found = SongMatcher.best(results.tracks.filter(\.isPlayable), for: track, lengthSlack: 10)
            }
            if found == nil, let videos = try? await client.searchVideos(query) {
                // Not on YouTube Music as a song (smaller artists often aren't): the uploaded video of it, same length.
                found = SongMatcher.best(videos.filter(\.isPlayable), for: track, lengthSlack: 15, minimum: 5)
            }
        }
        guard let hit = found else {
            diag("youtube", "no YouTube match for \(query)")
            return nil
        }
        diag("youtube", "stand-in for \(query): \(hit.title) – \(hit.artistLine) (\(hit.providerID))")
        var extra = hit.extra
        extra["substituteFor"] = track.id
        // The service the listener chose it from (Now Playing says "from YouTube Music instead of Spotify").
        extra["substituteFrom"] = track.provider.rawValue
        // Copy Link and Share pass on the original (a Spotify song as its Spotify link).
        extra[WebLink.key] = track.webURL?.absoluteString
        // YouTube's artist and album links, so Go to Artist / Album open YouTube Music pages.
        let artists = hit.artists.isEmpty ? track.artists.map { ArtistRef(id: nil, name: $0.name) } : hit.artists
        return Track(providerID: hit.providerID, provider: .youtubeMusic, title: track.title, artists: artists,
                     album: hit.album, duration: hit.duration ?? track.duration, artwork: track.artwork ?? hit.artwork,
                     isExplicit: track.isExplicit, isPlayable: true, extra: extra)
    }

    /// The song's official music video on YouTube, if it has one.
    public func musicVideoID(for track: Track) async -> String? {
        if track.provider == .youtubeMusic, track.extra["musicVideoType"] == "MUSIC_VIDEO_TYPE_OMV" { return track.providerID }
        let query = ([track.artists.first?.name, track.title].compactMap { $0 }).joined(separator: " ")
        guard let found = try? await client.searchVideos(query) else { return nil }
        let videos = found.filter { $0.extra["musicVideoType"] == "MUSIC_VIDEO_TYPE_OMV" }
        // Videos run longer than the song (intros, outros), so length only weighs in loosely.
        return SongMatcher.best(videos, for: track, lengthSlack: 90, minimum: 5)?.providerID
    }

    /// A short loop from the song's music video, or nil when it has none. Cut clips are kept by video id.
    public func canvasClip(for track: Track) async -> CanvasClip? {
        let caches = FileManager.default.urls(for: .cachesDirectory, in: .userDomainMask)[0]
        let folder = caches.appendingPathComponent("CanvasHD", isDirectory: true)
        let key = track.extra["substituteFor"] ?? track.id
        // A song played before: its clip straight from the phone, no lookup.
        if let known = CanvasIndex.videoID(for: key) {
            let file = folder.appendingPathComponent("\(known).mp4")
            if FileManager.default.fileExists(atPath: file.path) {
                diag("canvas", "\(track.title): saved clip of \(known)")
                return .file(file)
            }
        }
        guard let videoID = await musicVideoID(for: track) else {
            diag("canvas", "no music video for \(track.title)")
            return nil
        }
        try? FileManager.default.removeItem(at: caches.appendingPathComponent("Canvas", isDirectory: true)) // the old 480p clips
        let file = folder.appendingPathComponent("\(videoID).mp4")
        if FileManager.default.fileExists(atPath: file.path) {
            CanvasIndex.remember(videoID, for: key)
            diag("canvas", "\(track.title): cached clip of \(videoID)")
            return .file(file)
        }
        guard let info = try? await client.player(videoId: videoID, profile: .visionOS), info.status == "OK" else { return nil }
        // H.264 at 1080p, else 720p, else the sharpest H.264 there is. The loop fills a portrait screen from a 16:9
        // video, so only a 9:16 slice of each frame shows: from 1080p that is about 600×1080, from 480p a blurry 270×480.
        let videos = info.formats.filter { $0.mimeType.hasPrefix("video/mp4") && $0.mimeType.contains("avc1") && $0.url != nil && !$0.isCiphered }
        guard let format = [137, 136].lazy.compactMap({ itag in videos.first { $0.itag == itag } }).first ?? videos.max(by: { $0.bitrate < $1.bitrate }),
              let url = format.url else { return nil }
        let length = info.lengthSeconds ?? track.duration ?? 180
        // Past the intro, where most videos are in full swing.
        let start = max(0, min(length * 0.35, length - Self.canvasLength - 5))
        let agent = InnerTubeProfile.visionOS.userAgent
        let partial = folder.appendingPathComponent("\(videoID).part.mp4")
        do {
            try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
            // Not tied to Now Playing: skipping to the next song while it cuts still leaves the clip saved for later.
            let cutting = Task.detached {
                // iOS stops an export when OpenMusic leaves the foreground (waking Spotify does): try again.
                var attempt = 0
                while true {
                    do {
                        if let initRange = format.initRange, let indexRange = format.indexRange {
                            // Just the few segments needed, straight from YouTube (a few MB, seconds).
                            _ = try await CanvasSegments.save(url, userAgent: agent, initRange: initRange, indexRange: indexRange,
                                                              start: start, length: Self.canvasLength, to: partial)
                        } else {
                            try await CanvasCutter.cut(url, userAgent: agent, start: start, length: Self.canvasLength, to: partial, timeout: 30)
                        }
                        break
                    } catch {
                        attempt += 1
                        guard attempt < 3 else { throw error }
                        try? FileManager.default.removeItem(at: partial)
                        try await Task.sleep(for: .seconds(3))
                    }
                }
                try? FileManager.default.removeItem(at: file)
                try FileManager.default.moveItem(at: partial, to: file)
                CanvasCutter.trim(folder)
                CanvasIndex.remember(videoID, for: key)
            }
            try await cutting.value
            diag("canvas", "\(track.title): cut \(videoID) itag \(format.itag) from \(Int(start)) s")
            return .file(file)
        } catch {
            diag("canvas", "\(track.title): cutting \(videoID) failed (\(error.localizedDescription)), streaming instead")
            try? FileManager.default.removeItem(at: partial)
            return .stream(url, start: start, length: Self.canvasLength, userAgent: agent)
        }
    }
}

/// Which music video's clip belongs to which song, kept across launches so a song played before shows its Canvas
/// at once, without searching YouTube again.
enum CanvasIndex {
    private static let key = "canvas.videoIDs"
    private static let lock = NSLock()

    static func videoID(for song: String) -> String? {
        lock.lock(); defer { lock.unlock() }
        return (UserDefaults.standard.dictionary(forKey: key) as? [String: String])?[song]
    }

    static func remember(_ videoID: String, for song: String) {
        lock.lock(); defer { lock.unlock() }
        var all = (UserDefaults.standard.dictionary(forKey: key) as? [String: String]) ?? [:]
        all[song] = videoID
        // Plenty for the 60 clips kept; old songs drop out at random, which is fine (their lookup just runs again).
        while all.count > 400, let any = all.keys.first { all.removeValue(forKey: any) }
        UserDefaults.standard.set(all, forKey: key)
    }
}
