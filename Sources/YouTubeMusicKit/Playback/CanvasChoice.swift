import AVFoundation
import CoreGraphics
import Foundation
import OpenMusicCore

/// The listener's own Canvas for a song, chosen in Now Playing: a stretch of a video they picked, or none at all (`off`).
public enum CanvasChoice: Codable, Sendable, Hashable {
    case off
    /// `start` and `length` in seconds of the video; `pan` from -1 (left edge) to 1 (right edge) is where the
    /// portrait slice of a landscape video sits, 0 in the middle.
    case video(id: String, start: TimeInterval, length: TimeInterval, pan: Double)

    /// Numbers a video can have. Another device or an edited backup may say anything, and a huge one can't be counted with.
    public var isPlausible: Bool {
        guard case .video(_, let start, let length, let pan) = self else { return true }
        return abs(start) < 1_000_000 && abs(length) < 1_000_000 && abs(pan) < 1000
    }
}

/// The chosen Canvases, per song (the song as chosen, a stand-in's original). Kept for good: a choice outlives the
/// cached clip, which is cut again from it.
public enum CanvasChoices {
    private static let key = "canvas.choices.v1"
    private static let lock = NSLock()

    public static func choice(for song: String) -> CanvasChoice? {
        lock.lock(); defer { lock.unlock() }
        return all()[song]
    }

    public static func set(_ choice: CanvasChoice?, for song: String) {
        lock.lock(); defer { lock.unlock() }
        var choices = all()
        choices[song] = choice
        // Back to automatic: look again at once, even if nothing was found lately.
        if choice == nil { CanvasMisses.forget(song) }
        if let data = try? JSONEncoder().encode(choices) { UserDefaults.standard.set(data, forKey: key) }
    }

    /// Every choice, by song (for a backup).
    public static var saved: [String: CanvasChoice] {
        lock.lock(); defer { lock.unlock() }
        return all()
    }

    /// The choices in a backup's JSON, by song; entries this version can't read are left out, nil when it isn't one.
    public static func read(_ json: String) -> [String: CanvasChoice]? {
        guard let entries = (try? JSONSerialization.jsonObject(with: Data(json.utf8))) as? [String: Any] else { return nil }
        return entries.compactMapValues { entry in
            guard let entry = entry as? [String: Any], let data = try? JSONSerialization.data(withJSONObject: entry) else { return nil }
            return (try? JSONDecoder().decode(CanvasChoice.self, from: data)).flatMap { $0.isPlausible ? $0 : nil }
        }
    }

    /// A restored backup's choices join the ones here and win for the same song. Returns the songs whose choice changed.
    public static func merge(_ restored: [String: CanvasChoice]) -> Set<String> {
        lock.lock(); defer { lock.unlock() }
        var choices = all()
        let changed = Set(restored.filter { choices[$0.key] != $0.value }.keys)
        guard !changed.isEmpty else { return [] }
        choices.merge(restored) { _, new in new }
        if let data = try? JSONEncoder().encode(choices) { UserDefaults.standard.set(data, forKey: key) }
        return changed
    }

    private static func all() -> [String: CanvasChoice] {
        UserDefaults.standard.data(forKey: key).flatMap { try? JSONDecoder().decode([String: CanvasChoice].self, from: $0) } ?? [:]
    }
}

/// A video's scrub-preview thumbnails: sprite sheets of small frames, a few seconds apart over the whole video.
public struct CanvasStoryboard: Sendable, Hashable {
    public var width: Int
    public var height: Int
    public var count: Int
    public var columns: Int
    public var rows: Int
    /// Seconds between two thumbnails.
    public var interval: TimeInterval
    public var sheets: [URL]

    /// From `storyboards.playerStoryboardSpecRenderer.spec`: `base|w#h#count#cols#rows#ms#name#sigh|…` per level, the
    /// sharpest last. Takes the sharpest level that needs at most `maxSheets` sheets.
    init?(spec: String, length: TimeInterval, maxSheets: Int = 6) {
        let parts = spec.components(separatedBy: "|")
        guard parts.count >= 2 else { return nil }
        var chosen: CanvasStoryboard?
        for level in 0..<(parts.count - 1) {
            let f = parts[level + 1].components(separatedBy: "#")
            guard f.count >= 8, let w = Int(f[0]), let h = Int(f[1]), let count = Int(f[2]), let cols = Int(f[3]), let rows = Int(f[4]),
                  w > 0, h > 0, count > 0, cols > 0, rows > 0 else { continue }
            let perSheet = cols * rows
            let sheetCount = (count + perSheet - 1) / perSheet
            guard sheetCount <= maxSheets || chosen == nil else { continue }
            let urls = (0..<sheetCount).compactMap { i -> URL? in
                let name = f[6].replacingOccurrences(of: "$M", with: String(i))
                return URL(string: parts[0].replacingOccurrences(of: "$L", with: String(level)).replacingOccurrences(of: "$N", with: name) + "&sigh=" + f[7])
            }
            let ms = Double(f[5]) ?? 0
            chosen = CanvasStoryboard(width: w, height: h, count: count, columns: cols, rows: rows,
                                      interval: ms > 0 ? ms / 1000 : max(1, length / Double(count)), sheets: urls)
        }
        guard let chosen else { return nil }
        self = chosen
    }

    init(width: Int, height: Int, count: Int, columns: Int, rows: Int, interval: TimeInterval, sheets: [URL]) {
        self.width = width
        self.height = height
        self.count = count
        self.columns = columns
        self.rows = rows
        self.interval = interval
        self.sheets = sheets
    }

    /// Where the thumbnail nearest `time` sits: which sheet, and the cell's rectangle in it (pixels).
    public func cell(at time: TimeInterval) -> (sheet: Int, rect: CGRect) {
        let index = max(0, min(count - 1, Int(time / interval)))
        let perSheet = columns * rows
        let cell = index % perSheet
        return (index / perSheet, CGRect(x: (cell % columns) * width, y: (cell / columns) * height, width: width, height: height))
    }
}

/// What the Canvas editor needs of a video: a light stream to preview, the stream to cut from, its length, and its
/// thumbnails. Its links last a few hours.
public struct CanvasSource: Sendable {
    public var videoID: String
    public var length: TimeInterval
    /// 720p or less: quick to seek in while choosing.
    public var previewURL: URL
    public var userAgent: String
    public var storyboard: CanvasStoryboard?
    let format: PlayerInfo.Format
}

extension YouTubeMusicProvider {
    /// The song a Canvas belongs to: a stand-in's original, else the song itself.
    public static func canvasKey(_ track: Track) -> String { track.extra["substituteFor"] ?? track.id }

    /// Videos for the Canvas chooser. Nothing while YouTube's bot check is on.
    public func searchCanvasVideos(_ query: String) async throws -> [Track] {
        if YouTubeBotCheck.isPaused { throw ProviderError.unplayable("YouTube asks to confirm you're not a bot") }
        do {
            return try await client.searchVideos(query).filter { $0.isPlayable && $0.extra["musicVideoType"] != "MUSIC_VIDEO_TYPE_PODCAST_EPISODE" }
        } catch {
            YouTubeBotCheck.note(error.localizedDescription)
            throw error
        }
    }

    /// One player request for the editor.
    public func canvasSource(videoID: String) async throws -> CanvasSource {
        if YouTubeBotCheck.isPaused { throw ProviderError.unplayable("YouTube asks to confirm you're not a bot") }
        let info = try await client.player(videoId: videoID, profile: .visionOS)
        guard info.status == "OK" else {
            let why = info.reason ?? info.status
            YouTubeBotCheck.note(why)
            throw ProviderError.unplayable(why)
        }
        guard let format = Self.canvasFormat(info) else { throw ProviderError.unplayable("no H.264 video") }
        let videos = info.formats.filter { $0.mimeType.hasPrefix("video/mp4") && $0.mimeType.contains("avc1") && $0.url != nil && !$0.isCiphered }
        let preview = [136, 298, 135, 134].lazy.compactMap { itag in videos.first { $0.itag == itag } }.first ?? format
        let length = info.lengthSeconds ?? 180
        return CanvasSource(videoID: videoID, length: length, previewURL: preview.url ?? format.url!,
                            userAgent: InnerTubeProfile.visionOS.userAgent,
                            storyboard: info.storyboardSpec.flatMap { CanvasStoryboard(spec: $0, length: length) }, format: format)
    }

    /// Where a chosen stretch is kept: one file per video, stretch and slice.
    nonisolated static func chosenFile(id: String, start: TimeInterval, length: TimeInterval, pan: Double) -> URL {
        canvasFolder.appendingPathComponent("\(id)-\(Int((start * 10).rounded()))-\(Int((length * 10).rounded()))-\(Int((pan * 100).rounded())).mp4")
    }

    /// Cuts a chosen stretch exactly (and its portrait slice, when moved off the middle) and returns the file. With no
    /// `source`, asks YouTube for the video first (a choice whose clip was cleared from the cache). `song`: its `canvasKey`,
    /// when a lookup cuts it and not the listener.
    public func cutChosenCanvas(id: String, start: TimeInterval, length: TimeInterval, pan: Double, source: CanvasSource? = nil, song: String? = nil) async throws -> URL {
        let file = Self.chosenFile(id: id, start: start, length: length, pan: pan)
        if FileManager.default.fileExists(atPath: file.path) { return file }
        let resolved: CanvasSource
        if let source { resolved = source } else { resolved = try await canvasSource(videoID: id) }
        if let song, !Self.mayAskCanvas(song) { throw CancellationError() }
        let source = resolved
        guard let url = source.format.url else { throw ProviderError.unplayable("no video link") }
        let folder = Self.canvasFolder
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        let partial = folder.appendingPathComponent("\(id).choice.part.mp4")
        let staged = folder.appendingPathComponent("\(id).choice.mp4")
        let agent = source.userAgent
        let format = source.format
        // Not tied to the editor: closing it while it cuts still saves the clip.
        try await Task.detached {
            defer {
                try? FileManager.default.removeItem(at: partial)
                try? FileManager.default.removeItem(at: staged)
            }
            var done = false
            if let initRange = format.initRange, let indexRange = format.indexRange,
               let saved = try? await CanvasSegments.save(url, userAgent: agent, initRange: initRange, indexRange: indexRange,
                                                          start: start, length: length + 0.5, to: partial) {
                // Just the needed segments (seconds), then the exact stretch out of them.
                done = (try? await CanvasCutter.export(AVURLAsset(url: partial), start: saved.offset, length: length, pan: pan, to: staged)) != nil
            }
            if !done {
                // Another attempt at YouTube.
                if let song, await !Self.mayAskCanvas(song) { throw CancellationError() }
                try await CanvasCutter.export(url, userAgent: agent, start: start, length: length, pan: pan, to: staged, timeout: 60)
            }
            try? FileManager.default.removeItem(at: file)
            try FileManager.default.moveItem(at: staged, to: file)
        }.value
        CanvasCutter.trim(folder)
        diag("canvas", "cut chosen \(id) from \(Int(start)) s, \(Int(length)) s, slice \(String(format: "%.2f", pan))")
        return file
    }
}

extension CanvasCutter {
    /// Writes `length` seconds from `start` of `asset` to `file`, exactly. With `pan` off the middle, crops the
    /// picture to a 9:16 slice at that place (re-encoded), else copies the frames as they are.
    static func export(_ asset: AVAsset, start: TimeInterval, length: TimeInterval, pan: Double, to file: URL) async throws {
        guard let source = try await asset.loadTracks(withMediaType: .video).first else { throw CocoaError(.featureUnsupported) }
        // Only the stretch, at 0: the instructions below then cover exactly what is written.
        let composition = AVMutableComposition()
        guard let track = composition.addMutableTrack(withMediaType: .video, preferredTrackID: kCMPersistentTrackID_Invalid) else {
            throw CocoaError(.featureUnsupported)
        }
        let range = CMTimeRange(start: CMTime(seconds: start, preferredTimescale: 600), duration: CMTime(seconds: length, preferredTimescale: 600))
        try track.insertTimeRange(range, of: source, at: .zero)
        let (natural, turn, rate) = try await source.load(.naturalSize, .preferredTransform, .nominalFrameRate)
        track.preferredTransform = turn
        try? FileManager.default.removeItem(at: file)
        let slice = crops(pan)
        guard let export = AVAssetExportSession(asset: composition, presetName: slice ? AVAssetExportPresetHighestQuality : AVAssetExportPresetPassthrough) else {
            throw CocoaError(.featureUnsupported)
        }
        if slice {
            let shown = CGRect(origin: .zero, size: natural).applying(turn)
            let w = abs(shown.width), h = abs(shown.height)
            let cropW = (min(w, h * 9 / 16) / 2).rounded(.down) * 2
            let center = w / 2 + pan * (w - cropW) / 2
            let x0 = min(max(0, center - cropW / 2), w - cropW)
            let video = AVMutableVideoComposition()
            video.renderSize = CGSize(width: cropW, height: h)
            video.frameDuration = CMTime(value: 1, timescale: CMTimeScale(max(24, min(60, rate.rounded()))))
            let instruction = AVMutableVideoCompositionInstruction()
            instruction.timeRange = CMTimeRange(start: .zero, duration: range.duration)
            let layer = AVMutableVideoCompositionLayerInstruction(assetTrack: track)
            // Move the rotated picture to the origin, then the slice to the left edge.
            layer.setTransform(turn.concatenating(CGAffineTransform(translationX: -shown.minX - x0, y: -shown.minY)), at: .zero)
            instruction.layerInstructions = [layer]
            video.instructions = [instruction]
            export.videoComposition = video
        }
        try await export.export(to: file, as: .mp4)
    }

    /// `export` straight from the network, given up after `seconds`.
    static func export(_ url: URL, userAgent: String, start: TimeInterval, length: TimeInterval, pan: Double, to file: URL, timeout seconds: Double) async throws {
        try await withThrowingTaskGroup(of: Void.self) { group in
            group.addTask {
                try await export(AVURLAsset(url: url, options: [AVURLAssetHTTPUserAgentKey: userAgent]), start: start, length: length, pan: pan, to: file)
            }
            group.addTask {
                try await Task.sleep(for: .seconds(seconds))
                throw CancellationError()
            }
            defer { group.cancelAll() }
            try await group.next()
        }
    }
}
