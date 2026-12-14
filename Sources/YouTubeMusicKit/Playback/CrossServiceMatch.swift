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
        (try? await findSong(track)) ?? nil
    }

    /// As `matchSong`, but throws when nothing was found because YouTube Music couldn't be asked: that isn't "no copy"
    /// (Windows: `throwOffline`).
    public func findSong(_ track: Track) async throws -> Track? {
        var failure: (any Error)?
        func songs(_ query: String) async -> [Track]? {
            do { return try await client.search(query, scope: .songs).tracks.filter(\.isPlayable) } catch {
                failure = failure ?? error
                return nil
            }
        }
        func videos(_ query: String) async -> [Track]? {
            do { return try await client.searchVideos(query).filter(\.isPlayable) } catch {
                failure = failure ?? error
                return nil
            }
        }
        let query: String
        var found: Track?
        if track.provider == .soundcloud {
            // An upload's title holds the artist, the version and junk ("Artist - Song (sped up) [Free DL]").
            let upload = SongMatching.Upload(track)
            query = upload.query
            var best = await songs(query).flatMap { upload.best($0) }
            if (best?.score ?? 0) < SongMatching.Upload.sureScore, let uploads = await videos(query),
               let video = upload.best(uploads), video.score > (best?.score ?? 0) + 4 {
                // Fan edits ("sped up", "hardstyle") are often only uploaded videos.
                best = video
            }
            found = best?.track
        } else {
            query = ([track.artists.first?.name, track.title].compactMap { $0 }).joined(separator: " ")
            if let results = await songs(query) {
                found = SongMatcher.best(results, for: track, lengthSlack: 10)
            }
            if found == nil, let uploads = await videos(query) {
                // Not on YouTube Music as a song (smaller artists often aren't): the uploaded video of it, same length.
                found = SongMatcher.best(uploads, for: track, lengthSlack: 15, minimum: 5)
            }
        }
        guard let hit = found else {
            if let failure { throw failure }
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

    /// The song's video for its Canvas: its own when it is one, else the best search result (see `CanvasMatching`).
    public func musicVideoID(for track: Track) async -> String? {
        await canvasCandidates(for: track)?.picks.first?.video.providerID
    }

    /// The videos to try for a song's Canvas, best first: the song's own video when it is one (an official video or
    /// an upload), then the search results that name the song well enough. Nil when the search failed.
    /// One search at most: the song's own video needs none, and when one finds nothing, the next wording is searched on a
    /// later play. `complete`: nothing is left to look at after these.
    func canvasCandidates(for track: Track) async -> (picks: [CanvasMatching.Pick], complete: Bool)? {
        var picks: [CanvasMatching.Pick] = []
        switch CanvasMatching.ownVideoProblem(track) {
        case nil: picks.append(CanvasMatching.Pick(video: track, score: 1000, why: "the song's own video"))
        case "not a video"?, "song without video"?: break
        case let why?: diag("canvas", "\(track.title): its own video is a \(why), looking for another")
        }
        // An official video of its own needs no search.
        if !picks.isEmpty, track.extra["musicVideoType"] == "MUSIC_VIDEO_TYPE_OMV" { return (picks, true) }
        // Nor does the song's own upload: others are looked for once it was turned down.
        if !picks.isEmpty, !CanvasStills.contains(track.providerID) { return (picks, false) }
        let key = track.extra["substituteFor"] ?? track.id
        let queries = CanvasMatching.queries(for: track)
        let at = CanvasSearches.next(key) < queries.count ? CanvasSearches.next(key) : 0
        if !queries.isEmpty {
            let query = queries[at]
            let found: [Track]
            do {
                found = try await client.searchVideos(query)
            } catch {
                YouTubeBotCheck.note(error.localizedDescription)
                diag("canvas", "\(track.title): video search failed (\(error.localizedDescription))")
                return picks.isEmpty ? nil : (picks, false)
            }
            let (ranked, rejected) = CanvasMatching.rank(found.filter(\.isPlayable), for: track)
            var counts: [String: Int] = [:]
            for r in rejected { counts[r.why.components(separatedBy: " (").first ?? r.why, default: 0] += 1 }
            let summary = counts.sorted { $0.value > $1.value }.map { "\($0.value) \($0.key)" }.joined(separator: ", ")
            diag("canvas", "\(track.title): \"\(query)\" gave \(found.count) videos, \(ranked.count) usable\(summary.isEmpty ? "" : "; turned down: \(summary)")")
            for pick in ranked.prefix(3) {
                diag("canvas", "  candidate \(pick.video.providerID) \(pick.video.extra["musicVideoType"]?.replacingOccurrences(of: "MUSIC_VIDEO_TYPE_", with: "") ?? "?") \(pick.video.title) – \(pick.video.artistLine) (\(pick.why))")
            }
            for r in rejected.prefix(3) where !r.why.hasPrefix("title differs") && !r.why.hasPrefix("artist missing") {
                diag("canvas", "  not \(r.video.providerID) \(r.video.title): \(r.why)")
            }
            if !ranked.isEmpty { return (picks + ranked, true) }
            // The next search only when this one found nothing, on a later play.
            let more = at + 1 < queries.count
            CanvasSearches.set(more ? at + 1 : 0, for: key)
            return (picks, !more)
        }
        return (picks, true)
    }

    /// How long a song has to stay on before YouTube is asked for its Canvas: clicking through ten songs otherwise asks for
    /// ten Canvases in half a minute, which is how YouTube comes to ask back (the bot check). A clip that is saved already
    /// shows at once.
    nonisolated(unsafe) public static var canvasAfter: TimeInterval = 8

    /// The wait before a lookup's `first` request, then one request from the Canvas budget; false when nothing may be asked
    /// now (the song was left, YouTube's bot check, or enough was asked lately).
    private static func mayAskForCanvas(_ track: Track, first: Bool) async -> Bool {
        guard !YouTubeBotCheck.isPaused, !YouTubeBotCheck.extrasAreResting else {
            diag("canvas", "\(track.title): YouTube refused lately, not looking now")
            return false
        }
        if first, (try? await Task.sleep(for: .seconds(canvasAfter))) == nil { return false }
        if YouTubeRequests.tryExtra(.canvas) { return true }
        diag("canvas", "\(track.title): not asking YouTube now (\(YouTubeRequests.summary))")
        return false
    }

    /// Set by the app while the network is expensive (cellular, Low Data Mode): Canvas clips are cut from 720p instead
    /// of 1080p, about half the bytes.
    nonisolated(unsafe) public static var canvasOnExpensiveNetwork = false

    /// How many candidates one lookup tries: each is a player request.
    private static let canvasTries = 2

    /// A short loop from the song's video, or nil when it has none worth showing. Asks YouTube's player at most twice per
    /// lookup: it tries the best candidates not turned down before; one whose picture doesn't move (a still with the song
    /// under it), is black, or that YouTube won't give (age gate, removed) is remembered, and the next candidate is tried,
    /// at the latest on a later play. A song without any (or whose video had nothing to cut) is not looked up again for three days;
    /// only a network failure or the bot check is tried again sooner. Cut clips are kept by video id.
    public func canvasClip(for track: Track) async -> CanvasClip? {
        let folder = Self.canvasFolder
        let key = track.extra["substituteFor"] ?? track.id
        // The listener's own choice: none at all, or their stretch of a video (cut again when the cache lost it).
        switch CanvasChoices.choice(for: key) {
        case .off?:
            return nil
        case .video(let id, let start, let length, let pan)?:
            let file = Self.chosenFile(id: id, start: start, length: length, pan: pan)
            if FileManager.default.fileExists(atPath: file.path) { return .file(file) }
            if let clip = await Self.canvasFromElsewhere(key, chosen: CanvasChoices.choice(for: key)) { return clip }
            guard await Self.mayAskForCanvas(track, first: true) else { return nil }
            do {
                return .file(try await cutChosenCanvas(id: id, start: start, length: length, pan: pan))
            } catch {
                diag("canvas", "\(track.title): cutting the chosen Canvas \(id) again failed (\(error.localizedDescription))")
                return nil
            }
        case nil:
            break
        }
        // A song played before: its clip straight from the phone, no lookup. Clips saved before visualizers were
        // turned down are checked once more (one request), and a visualizer goes.
        var askedPlayer = false
        if let known = CanvasIndex.videoID(for: key), !CanvasIndex.isChecked(known), !YouTubeBotCheck.isPaused,
           FileManager.default.fileExists(atPath: folder.appendingPathComponent("\(known).mp4").path), YouTubeRequests.tryExtra(.canvas),
           let info = try? await client.player(videoId: known, profile: .visionOS) {
            if info.status == "OK" {
                askedPlayer = true
                if let why = await Self.notACanvas(info, videoID: known, for: track) {
                    diag("canvas", "\(track.title): the saved clip of \(known) \(why); another is looked for on a later play")
                    CanvasStills.remember(known)
                    CanvasIndex.forget(song: key)
                    try? FileManager.default.removeItem(at: folder.appendingPathComponent("\(known).mp4"))
                    // That was this lookup's one player request.
                    return nil
                }
                CanvasIndex.markChecked(known)
            } else if !YouTubeBotCheck.note(info.reason ?? info.status) {
                // Refused for the video itself (age gate, removed, blocked here): the saved clip stays, and isn't checked
                // again. The bot check (now noted) checks it once the pause is over.
                CanvasIndex.markChecked(known)
            }
        }
        // Clips saved before lyric videos were told by their picture are read once (on the phone, no request).
        if let known = CanvasIndex.videoID(for: key), !CanvasIndex.isTextChecked(known) {
            let file = folder.appendingPathComponent("\(known).mp4")
            if FileManager.default.fileExists(atPath: file.path),
               let reading = await CanvasText.read(AVURLAsset(url: file), length: Self.canvasLength) {
                if reading.isLyrics {
                    diag("canvas", "\(track.title): the saved clip of \(known) is a lyric video (\(reading.summary)), looking for another")
                    CanvasStills.remember(known)
                    CanvasIndex.forget(song: key)
                    try? FileManager.default.removeItem(at: file)
                } else {
                    CanvasIndex.markTextChecked(known)
                }
            }
        }
        if let known = CanvasIndex.videoID(for: key) {
            let file = folder.appendingPathComponent("\(known).mp4")
            if FileManager.default.fileExists(atPath: file.path) {
                diag("canvas", "\(track.title): saved clip of \(known)")
                return .file(file)
            }
            if let clip = await Self.canvasFromElsewhere(key, chosen: nil) { return clip }
            // The clip was cleared from the cache: cut it again, no search (this lookup's one player request).
            guard await Self.mayAskForCanvas(track, first: true) else { return nil }
            switch await cutCanvas(known, for: track, checkStill: false) {
            case .clip(let clip):
                return clip
            case .failed(let why):
                // A network failure or the bot check: cut again on a later play, still without a search.
                diag("canvas", "\(track.title): cutting \(known) again failed (\(why))")
            case .still(let why), .refused(let why):
                // The video makes no Canvas any more: the next play searches, without it.
                diag("canvas", "\(track.title): \(known) \(why); another is looked for on a later play")
                CanvasStills.remember(known)
                CanvasIndex.forget(song: key)
            case .noVideo(let why):
                diag("canvas", "\(track.title): \(known) \(why); not looking again for 3 days")
                CanvasIndex.forget(song: key)
                CanvasMisses.remember(key)
            }
            return nil
        }
        // The saved clip was checked (one player request) and then found a lyric video: another on a later play.
        if askedPlayer { return nil }
        if CanvasMisses.isResting(key) {
            diag("canvas", "\(track.title): no video found lately, not looking again yet")
            return nil
        }
        if let clip = await Self.canvasFromElsewhere(key, chosen: nil) { return clip }
        guard await Self.mayAskForCanvas(track, first: true), let (candidates, complete) = await canvasCandidates(for: track) else { return nil }
        try? FileManager.default.removeItem(at: Self.cachesFolder.appendingPathComponent("Canvas", isDirectory: true)) // the old 480p clips
        // The best ones not turned down before, two per lookup (two player requests).
        let untried = candidates.filter { !CanvasStills.contains($0.video.providerID) }
        if untried.count < candidates.count {
            diag("canvas", "\(track.title): \(candidates.count - untried.count) candidate(s) turned down before, skipped")
        }
        // More than that are left: the next play goes on with them.
        var rests = complete && untried.count <= Self.canvasTries
        for pick in untried.prefix(Self.canvasTries) {
            if Task.isCancelled { return nil }
            let id = pick.video.providerID
            if await client.recentPlayer(videoId: id, profile: .visionOS) == nil,
               !FileManager.default.fileExists(atPath: folder.appendingPathComponent("\(id).mp4").path) {
                guard await Self.mayAskForCanvas(track, first: false) else { return nil }
            }
            switch await cutCanvas(id, for: track, checkStill: true) {
            case .clip(let clip):
                diag("canvas", "\(track.title): Canvas from \(id) \(pick.video.title) (\(pick.why))")
                return clip
            case .still(let why), .refused(let why):
                // Turned down for good (also a video YouTube won't give: age gate, removed, blocked here).
                CanvasStills.remember(id)
                diag("canvas", "\(track.title): \(id) \(why)")
            case .noVideo(let why):
                // Nothing to cut in this answer, which depends on YouTube's answer more than the video: not turned down,
                // but the song rests.
                rests = true
                diag("canvas", "\(track.title): \(id) \(why)")
            case .failed(let why):
                // A network failure or the bot check: the same candidate is tried again on a later play.
                diag("canvas", "\(track.title): \(id) failed (\(why))")
                return nil
            }
        }
        guard rests else { return nil }
        CanvasMisses.remember(key)
        diag("canvas", "no music video for \(track.title) (\(candidates.count) candidates); not looking again for 3 days")
        return nil
    }

    /// Why the video (from its player answer) makes no Canvas: a visualizer by its title or channel, a still picture or
    /// one picture with a ring or bars jumping to the bass by its storyboard. Nil when it looks like a real video.
    static func notACanvas(_ info: PlayerInfo, videoID: String, for track: Track) async -> String? {
        if let title = info.title, CanvasMatching.unusable(title: title, duration: nil) == "visualizer" { return "is a visualizer (\(title))" }
        if let author = info.author, CanvasMatching.isVisualizerChannel(author, for: track) { return "is a visualizer channel's upload (\(author))" }
        guard let spec = info.storyboardSpec, let board = await CanvasStill.storyboard(spec: spec) else { return nil }
        let numbers = String(format: "storyboard differs %.1f, %.0f %% one picture", board.difference, board.sameness * 100)
        if board.difference < CanvasStill.stillStoryboard { return "is a still picture (\(numbers))" }
        if board.sameness >= CanvasStill.visualizerSameness, board.difference < CanvasStill.visualizerDifference {
            return "is one picture with a visualizer (\(numbers))"
        }
        diag("canvas", "\(videoID): \(numbers)")
        return nil
    }

    /// Whether a saved Canvas clip (a download's copy) is a lyric video, read once per file name; false when it was
    /// read before or can't be read.
    public nonisolated static func savedClipIsLyricVideo(_ file: URL) async -> Bool {
        let id = "file:" + file.lastPathComponent
        guard !CanvasIndex.isTextChecked(id), let reading = await CanvasText.read(AVURLAsset(url: file), length: canvasLength) else { return false }
        if reading.isLyrics {
            diag("canvas", "\(file.lastPathComponent) is a lyric video (\(reading.summary))")
            return true
        }
        CanvasIndex.markTextChecked(id)
        return false
    }

    nonisolated static var cachesFolder: URL { FileManager.default.urls(for: .cachesDirectory, in: .userDomainMask)[0] }
    nonisolated static var canvasFolder: URL { cachesFolder.appendingPathComponent("CanvasHD", isDirectory: true) }

    enum CanvasCut {
        case clip(CanvasClip)
        /// The picture doesn't move, is black, a visualizer or a lyric video: never a Canvas.
        case still(String)
        /// YouTube's player won't give the video (age gate, removed, blocked here): never a Canvas either.
        case refused(String)
        /// The answer had no H.264 video to cut (it depends on YouTube's answer, not only the video).
        case noVideo(String)
        /// A network failure or the bot check: worth trying again later.
        case failed(String)
    }

    /// Cuts the loop out of `videoID` (from 35 % in, past most intros) into `CanvasHD/<id>.mp4` and remembers it for the
    /// song. With `checkStill`, a video whose storyboard or clip shows a still picture (or black) is turned down.
    func cutCanvas(_ videoID: String, for track: Track, checkStill: Bool) async -> CanvasCut {
        let folder = Self.canvasFolder
        let key = track.extra["substituteFor"] ?? track.id
        let file = folder.appendingPathComponent("\(videoID).mp4")
        if FileManager.default.fileExists(atPath: file.path) {
            CanvasIndex.remember(videoID, for: key)
            diag("canvas", "\(track.title): cached clip of \(videoID)")
            return .clip(.file(file))
        }
        let info: PlayerInfo
        do {
            // The song that plays was just looked up, and often this is its video.
            if let known = await client.recentPlayer(videoId: videoID, profile: .visionOS) {
                info = known.info
            } else {
                info = try await client.player(videoId: videoID, profile: .visionOS)
            }
        } catch {
            return .failed(error.localizedDescription)
        }
        guard info.status == "OK" else {
            let why = info.reason ?? info.status
            // The bot check isn't the video's fault: tried again once the pause is over.
            if YouTubeBotCheck.note(why) { return .failed(why) }
            return .refused("isn't given by YouTube (\(why))")
        }
        if checkStill, let why = await Self.notACanvas(info, videoID: videoID, for: track) { return .still(why) }
        // No H.264 video with a plain link in this answer: nothing to cut now.
        guard let format = Self.canvasFormat(info, small: Self.canvasOnExpensiveNetwork), let url = format.url else { return .noVideo("has no H.264 video") }
        let length = info.lengthSeconds ?? track.duration ?? 180
        // Past the intro, where most videos are in full swing.
        let start = max(0, min(length * 0.35, length - Self.canvasLength - 5))
        let agent = InnerTubeProfile.visionOS.userAgent
        let partial = folder.appendingPathComponent("\(videoID).part.mp4")
        do {
            try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
            // Not tied to Now Playing: skipping to the next song while it cuts still leaves the clip saved for later.
            let cutting = Task.detached {
                try await Self.saveClip(format: format, url: url, userAgent: agent, start: start, length: Self.canvasLength, to: partial)
            }
            try await cutting.value
        } catch {
            diag("canvas", "\(track.title): cutting \(videoID) failed (\(error.localizedDescription)), streaming instead")
            try? FileManager.default.removeItem(at: partial)
            return .clip(.stream(url, start: start, length: Self.canvasLength, userAgent: agent))
        }
        if checkStill, let measure = await CanvasStill.measure(AVURLAsset(url: partial), length: Self.canvasLength) {
            let numbers = "frames differ \(String(format: "%.1f", measure.difference)), brightness \(Int(measure.brightness))"
            if measure.difference < CanvasStill.stillClip || measure.brightness < CanvasStill.black {
                try? FileManager.default.removeItem(at: partial)
                return .still(measure.brightness < CanvasStill.black ? "is black (\(numbers))" : "is a still picture (\(numbers))")
            }
            diag("canvas", "\(videoID): \(numbers)")
        }
        if checkStill, let reading = await CanvasText.read(AVURLAsset(url: partial), length: Self.canvasLength) {
            if reading.isLyrics {
                try? FileManager.default.removeItem(at: partial)
                return .still("is a lyric video (\(reading.summary))")
            }
            CanvasIndex.markTextChecked(videoID)
        }
        do {
            try? FileManager.default.removeItem(at: file)
            try FileManager.default.moveItem(at: partial, to: file)
        } catch {
            return .failed(error.localizedDescription)
        }
        CanvasCutter.trim(folder)
        CanvasIndex.remember(videoID, for: key)
        diag("canvas", "\(track.title): cut \(videoID) itag \(format.itag) from \(Int(start)) s")
        return .clip(.file(file))
    }

    /// H.264 at 1080p, else 720p, else the sharpest H.264 there is. The loop fills a portrait screen from a 16:9
    /// video, so only a 9:16 slice of each frame shows: from 1080p that is about 600×1080, from 480p a blurry 270×480.
    /// `small` (an expensive network): 720p first, about half the bytes, and never 1080p.
    static func canvasFormat(_ info: PlayerInfo, small: Bool = false) -> PlayerInfo.Format? {
        let videos = info.formats.filter { $0.mimeType.hasPrefix("video/mp4") && $0.mimeType.contains("avc1") && $0.url != nil && !$0.isCiphered }
        let fullHD: Set<Int> = [137, 299]
        if small {
            let smaller = videos.filter { !fullHD.contains($0.itag) }
            return [136, 298].lazy.compactMap { itag in smaller.first { $0.itag == itag } }.first
                ?? smaller.max { $0.bitrate < $1.bitrate } ?? videos.max { $0.bitrate < $1.bitrate }
        }
        return [137, 299, 136, 298].lazy.compactMap { itag in videos.first { $0.itag == itag } }.first ?? videos.max { $0.bitrate < $1.bitrate }
    }

    /// Saves `length` seconds from `start` into `file`: the few DASH segments needed, else an export over the network.
    /// iOS stops an export when the app leaves the foreground (waking Spotify does): tried three times.
    static func saveClip(format: PlayerInfo.Format, url: URL, userAgent: String, start: TimeInterval, length: TimeInterval, to file: URL) async throws {
        var attempt = 0
        while true {
            do {
                if let initRange = format.initRange, let indexRange = format.indexRange {
                    _ = try await CanvasSegments.save(url, userAgent: userAgent, initRange: initRange, indexRange: indexRange,
                                                      start: start, length: length, to: file)
                } else {
                    try await CanvasCutter.cut(url, userAgent: userAgent, start: start, length: length, to: file, timeout: 30)
                }
                return
            } catch {
                attempt += 1
                guard attempt < 3 else { throw error }
                try? FileManager.default.removeItem(at: file)
                try await Task.sleep(for: .seconds(3))
            }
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
        // Kept only after the checks (or chosen by hand): no need to look at it again.
        var checked = UserDefaults.standard.stringArray(forKey: checkedKey) ?? []
        if !checked.contains(videoID) {
            checked.append(videoID)
            if checked.count > 800 { checked.removeFirst(checked.count - 800) }
            UserDefaults.standard.set(checked, forKey: checkedKey)
        }
    }

    static func forget(song: String) {
        lock.lock(); defer { lock.unlock() }
        var all = (UserDefaults.standard.dictionary(forKey: key) as? [String: String]) ?? [:]
        all.removeValue(forKey: song)
        UserDefaults.standard.set(all, forKey: key)
    }

    /// Videos checked for visualizers (newly found ones are checked as they are cut).
    private static let checkedKey = "canvas.checkedVisualizer"

    static func isChecked(_ videoID: String) -> Bool {
        lock.lock(); defer { lock.unlock() }
        return (UserDefaults.standard.stringArray(forKey: checkedKey) ?? []).contains(videoID)
    }

    static func markChecked(_ videoID: String) { mark(videoID, in: checkedKey) }

    /// Clips read for burnt-in lyrics (`CanvasText`).
    // v2: clips passed with the first, stricter rule (4 of 6 frames) are read again; v3: and those read with the
    // fast reader, which can't read Cyrillic or Asian lyrics.
    private static let textCheckedKey = "canvas.checkedText.v3"

    static func isTextChecked(_ videoID: String) -> Bool {
        lock.lock(); defer { lock.unlock() }
        return (UserDefaults.standard.stringArray(forKey: textCheckedKey) ?? []).contains(videoID)
    }

    static func markTextChecked(_ videoID: String) { mark(videoID, in: textCheckedKey) }

    private static func mark(_ videoID: String, in key: String) {
        lock.lock(); defer { lock.unlock() }
        var all = UserDefaults.standard.stringArray(forKey: key) ?? []
        guard !all.contains(videoID) else { return }
        all.append(videoID)
        if all.count > 800 { all.removeFirst(all.count - 800) }
        UserDefaults.standard.set(all, forKey: key)
    }
}
