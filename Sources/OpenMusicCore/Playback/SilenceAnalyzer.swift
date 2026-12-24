import AVFoundation
import Foundation

/// Where a stream's audio can be read in pieces for `SilenceAnalyzer`, without downloading the whole song.
public enum SilenceSource: Sendable, Hashable {
    /// A fragmented MP4 with a segment index (YouTube's itag 140): its header, index and the segments wanted.
    case indexed(url: URL, headers: [String: String], initRange: ClosedRange<Int>, indexRange: ClosedRange<Int>)
    /// An HLS media playlist of fragmented MP4 segments with an `#EXT-X-MAP` header (SoundCloud's AAC).
    case hls(url: URL, headers: [String: String])
}

/// How long a song is silent at its start and quiet at its end.
public struct SilenceInfo: Codable, Sendable, Hashable {
    /// Seconds before the first sound.
    public var leading: TimeInterval
    /// Seconds of quiet after the last sound, nil when the end wasn't measured.
    public var trailing: TimeInterval?
    /// The last sound's end, when the whole song was measured (a downloaded file).
    public var soundEnd: TimeInterval?
    /// The measured length, when the whole song was measured.
    public var length: TimeInterval?

    public init(leading: TimeInterval, trailing: TimeInterval?, soundEnd: TimeInterval? = nil, length: TimeInterval? = nil) {
        self.leading = leading
        self.trailing = trailing
        self.soundEnd = soundEnd
        self.length = length
    }

    /// Where to start playing: just before the first sound, when the silence before it is long enough to skip.
    public var introSkip: TimeInterval? {
        leading >= SilenceAnalyzer.minIntroSilence ? max(0, leading - SilenceAnalyzer.window) : nil
    }

    /// Where the song should end for a song `duration` long: just after its last sound, when the quiet after it lasts
    /// long enough and starts in the song's last fifth. Nil when nothing should be cut.
    public func endTime(duration: TimeInterval?) -> TimeInterval? {
        guard let trailing, trailing >= SilenceAnalyzer.minTailQuiet else { return nil }
        guard let total = duration ?? length, total > 0 else { return nil }
        let end = (soundEnd ?? (total - trailing)) + SilenceAnalyzer.window
        guard end >= total * (1 - SilenceAnalyzer.tailZone), end < total - 1 else { return nil }
        return end
    }
}

/// Measures where songs are silent: RMS per 50 ms window, a window counting as sound above −45 dBFS.
///
/// - A downloaded file is decoded whole (`AVAssetReader`), once, after it was downloaded.
/// - A stream is measured from two short pieces fetched on their own: about the first 12 s and the last 30 s
///   (`SilenceSource`). Streams without a source (MP3) are left alone.
///
/// Results are kept by song in Application Support, so a song is measured once. Real quiet music is never cut:
/// the end needs 1.5 s or more below the threshold, in the last 20 % of the song; the start 0.6 s or more.
public final class SilenceAnalyzer: @unchecked Sendable {
    public static let shared = SilenceAnalyzer()

    public static let window: TimeInterval = 0.05
    public static let thresholdDB: Float = -45
    public static let minIntroSilence: TimeInterval = 0.6
    public static let minTailQuiet: TimeInterval = 1.5
    public static let tailZone: Double = 0.2
    /// How much of a stream's start and end are fetched to measure.
    static let introPiece: TimeInterval = 12
    static let tailPiece: TimeInterval = 30

    private let lock = NSLock()
    private var results: [String: SilenceInfo] = [:]
    private var running: [String: Task<SilenceInfo?, Never>] = [:]
    private let file: URL?
    private var saveScheduled = false
    private var hooks: MeasurementHooks<SilenceInfo>?

    /// Other devices' measurements count where this one has none, and get this one's.
    public func share(_ hooks: MeasurementHooks<SilenceInfo>) {
        lock.withLock { self.hooks = hooks }
    }

    init(file: URL? = SilenceAnalyzer.defaultURL) {
        self.file = file
        if let file, let data = try? Data(contentsOf: file),
           let saved = try? JSONDecoder().decode([String: SilenceInfo].self, from: data) {
            results = saved
        }
    }

    static var defaultURL: URL? {
        guard let support = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask).first else { return nil }
        return support.appendingPathComponent("OpenMusic", isDirectory: true).appendingPathComponent("silence.json")
    }

    /// The key a stream's measurement is kept under: the file for a downloaded song (its audio may come from another
    /// service than the song's), the track otherwise. A kept song (`PlayedSongs`) is the same audio as its stream, and the
    /// listener's own files go by the song: two of them may both be called "01.mp3".
    public static func key(for track: Track, stream: PlayableStream) -> String {
        stream.isLocal && !stream.isOwnFile && !PlayedSongs.shared.holds(stream.url) ? "file:" + stream.url.lastPathComponent : track.id
    }

    public func cached(_ key: String) -> SilenceInfo? {
        lock.lock(); defer { lock.unlock() }
        return results[key]
    }

    /// The song's measurement: this device's, else another one's.
    public func cached(for track: Track, stream: PlayableStream) -> SilenceInfo? {
        if let own = cached(Self.key(for: track, stream: stream)) { return own }
        return lock.withLock { hooks }?.others(FlowAnalyzer.key(for: track, stream: stream))
    }

    /// The same without a stream at hand: `audioID` is the recording that plays for the song (`FlowAnalyzer.key`), which may
    /// be another service's copy.
    public func cached(for track: Track, audioID: String) -> SilenceInfo? {
        cached(DownloadStore.shared.song(playing: track).map { "file:" + $0.file } ?? audioID) ?? lock.withLock { hooks }?.others(audioID)
    }

    /// What was measured on this device itself.
    public func own(_ track: Track) -> SilenceInfo? {
        cached(DownloadStore.shared.song(playing: track).map { "file:" + $0.file } ?? track.id)
    }

    public func forget(_ key: String) {
        lock.lock()
        results.removeValue(forKey: key)
        lock.unlock()
        scheduleSave()
    }

    /// Measures (or returns the kept measurement of) a track's stream. Nil when it can't be measured.
    public func info(for track: Track, stream: PlayableStream) async -> SilenceInfo? {
        let key = Self.key(for: track, stream: stream)
        if let known = cached(for: track, stream: stream) { return known }
        let url = stream.url
        let source = stream.silenceSource
        let expected = stream.duration ?? track.duration
        // `withLock`: plain lock()/unlock() aren't allowed in async code.
        let found: (hit: SilenceInfo?, task: Task<SilenceInfo?, Never>?) = lock.withLock {
            if let hit = results[key] { return (hit, nil) }
            if let existing = running[key] { return (nil, existing) }
            let task = Task.detached(priority: .utility) { () -> SilenceInfo? in
                if stream.isMeasuredByPieces { return try? await Self.measureEnds(stream) }
                if url.isFileURL { return try? await Self.measureFile(url) }
                guard let source else { return nil }
                return try? await Self.measure(source, expectedLength: expected)
            }
            running[key] = task
            return (nil, task)
        }
        if let hit = found.hit { return hit }
        guard let task = found.task else { return nil }
        let info = await task.value
        lock.withLock {
            running.removeValue(forKey: key)
            if let info { results[key] = info }
            if results.count > 4000 { results.removeAll() }
        }
        if let info {
            scheduleSave()
            lock.withLock { hooks }?.onMeasured(FlowAnalyzer.key(for: track, stream: stream), info)
            diag("silence", "\(track.title): silent start \(Self.format(info.leading)), quiet end \(info.trailing.map(Self.format) ?? "?")")
        }
        return info
    }

    /// Measures a downloaded file and keeps the result under its key.
    /// - Parameter audioID: the id of the song whose audio it is: not measured when another device measured the whole song.
    @discardableResult
    public func measureDownloaded(_ url: URL, audioID: String? = nil) async -> SilenceInfo? {
        let hooks = lock.withLock { self.hooks }
        if let audioID, let known = hooks?.others(audioID), known.soundEnd != nil { return known }
        defer { if let audioID, let hooks, let info = cached("file:" + url.lastPathComponent) { hooks.onMeasured(audioID, info) } }
        guard let info = try? await Self.measureFile(url) else { return nil }
        lock.withLock { results["file:" + url.lastPathComponent] = info }
        scheduleSave()
        return info
    }

    private static func format(_ t: TimeInterval) -> String { String(format: "%.2f s", t) }

    private func scheduleSave() {
        lock.lock()
        guard !saveScheduled, file != nil else { lock.unlock(); return }
        saveScheduled = true
        lock.unlock()
        Task.detached(priority: .background) { [self] in
            try? await Task.sleep(for: .seconds(2))
            let snapshot = self.lock.withLock {
                self.saveScheduled = false
                return self.results
            }
            guard let file = self.file, let data = try? JSONEncoder().encode(snapshot) else { return }
            try? FileManager.default.createDirectory(at: file.deletingLastPathComponent(), withIntermediateDirectories: true)
            try? data.write(to: file, options: .atomic)
        }
    }

    // MARK: Measuring

    /// The whole file.
    static func measureFile(_ url: URL) async throws -> SilenceInfo? {
        let m = try await measure(url)
        guard let first = m.first, let last = m.last else { return nil }  // silent throughout: leave it alone
        return SilenceInfo(leading: first, trailing: max(0, m.total - last), soundEnd: last, length: m.total)
    }

    /// The first and last seconds of a long file.
    static func measureEnds(_ stream: PlayableStream) async throws -> SilenceInfo? {
        let asset = stream.makeAsset()
        let length = try await stream.measuredLength(asset)
        func piece(_ from: TimeInterval, _ to: TimeInterval) -> CMTimeRange {
            CMTimeRange(start: CMTime(seconds: from, preferredTimescale: 48_000), end: CMTime(seconds: to, preferredTimescale: 48_000))
        }
        let intro = try await measure(asset, piece(0, FlowAnalyzer.introPiece))
        let tail = try await measure(asset, piece(length - FlowAnalyzer.tailPiece, length))
        // Without a sound in it, at least the whole piece is quiet.
        let trailing = tail.last.map { max(0, tail.total - $0) } ?? tail.total
        return SilenceInfo(leading: intro.first ?? intro.total, trailing: trailing, soundEnd: tail.last == nil ? nil : length - trailing, length: length)
    }

    /// The first and last seconds of a stream, fetched as two small fragmented MP4 files.
    static func measure(_ source: SilenceSource, expectedLength: TimeInterval?) async throws -> SilenceInfo? {
        let pieces = try await StreamPieces.fetch(source, intro: introPiece, tail: tailPiece)
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent("silence-\(UUID().uuidString)", isDirectory: true)
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: folder) }
        let introFile = folder.appendingPathComponent("intro.mp4")
        try pieces.intro.write(to: introFile)
        let intro = try await measure(introFile)
        let leading = intro.first ?? intro.total
        var trailing: TimeInterval?
        if let tail = pieces.tail {
            let tailFile = folder.appendingPathComponent("tail.mp4")
            try tail.write(to: tailFile)
            let m = try await measure(tailFile)
            // No sound at all in the last 30 s: at least that much is quiet.
            trailing = m.last.map { max(0, m.total - $0) } ?? m.total
        }
        return SilenceInfo(leading: leading, trailing: trailing)
    }

    struct Measurement {
        var first: TimeInterval?
        var last: TimeInterval?
        var total: TimeInterval
    }

    /// Decodes `url` to PCM and finds the first and last 50 ms window above the threshold. Times come from counting
    /// samples, not from timestamps, so pieces cut from a stream's middle measure from their own start.
    static func measure(_ url: URL) async throws -> Measurement { try await measure(AVURLAsset(url: url), nil) }

    /// The same of a range of it.
    private static func measure(_ asset: AVURLAsset, _ range: CMTimeRange?) async throws -> Measurement {
        guard let track = try await asset.loadTracks(withMediaType: .audio).first else {
            throw FragmentedMP4.Failure("no audio track")
        }
        let reader = try AVAssetReader(asset: asset)
        let output = AVAssetReaderTrackOutput(track: track, outputSettings: [
            AVFormatIDKey: kAudioFormatLinearPCM,
            AVLinearPCMBitDepthKey: 32,
            AVLinearPCMIsFloatKey: true,
            AVLinearPCMIsBigEndianKey: false,
            AVLinearPCMIsNonInterleaved: false,
        ])
        output.alwaysCopiesSampleData = false
        guard reader.canAdd(output) else { throw FragmentedMP4.Failure("can't read audio") }
        reader.add(output)
        if let range { reader.timeRange = range }
        guard reader.startReading() else { throw reader.error ?? FragmentedMP4.Failure("can't read audio") }
        let threshold = pow(10, thresholdDB / 20)
        let limit = threshold * threshold  // compared with the mean square, no square root per window
        var rate: Double = 0
        var windowFrames = 0
        var frames = 0  // frames before the current window
        var inWindow = 0
        var sum: Float = 0
        var channels = 0
        var first: TimeInterval?
        var last: TimeInterval?
        var samples: [Float] = []

        func closeWindow() {
            guard inWindow > 0, rate > 0 else { return }
            if sum / Float(inWindow * max(1, channels)) > limit {
                let start = Double(frames) / rate
                if first == nil { first = start }
                last = Double(frames + inWindow) / rate
            }
            frames += inWindow
            inWindow = 0
            sum = 0
        }

        while let buffer = output.copyNextSampleBuffer() {
            try Task.checkCancellation()
            guard let format = CMSampleBufferGetFormatDescription(buffer),
                  let asbd = CMAudioFormatDescriptionGetStreamBasicDescription(format)?.pointee,
                  let block = CMSampleBufferGetDataBuffer(buffer) else { continue }
            if rate == 0 {
                rate = asbd.mSampleRate
                channels = max(1, Int(asbd.mChannelsPerFrame))
                windowFrames = max(1, Int(rate * window))
            }
            let bytes = CMBlockBufferGetDataLength(block)
            let count = bytes / MemoryLayout<Float>.size
            guard count > 0 else { continue }
            if samples.count < count { samples = [Float](repeating: 0, count: count) }
            let copied = samples.withUnsafeMutableBytes { raw in
                CMBlockBufferCopyDataBytes(block, atOffset: 0, dataLength: count * MemoryLayout<Float>.size, destination: raw.baseAddress!)
            }
            guard copied == kCMBlockBufferNoErr else { continue }
            let frameCount = count / channels
            samples.withUnsafeBufferPointer { p in
                var i = 0
                for _ in 0..<frameCount {
                    var s: Float = 0
                    for _ in 0..<channels { let x = p[i]; s += x * x; i += 1 }
                    sum += s
                    inWindow += 1
                    if inWindow == windowFrames { closeWindow() }
                }
            }
        }
        closeWindow()
        if reader.status == .failed { throw reader.error ?? FragmentedMP4.Failure("decoding failed") }
        guard rate > 0 else { throw FragmentedMP4.Failure("no audio") }
        return Measurement(first: first, last: last, total: Double(frames) / rate)
    }
}

/// The start and the end of a stream as two small fragmented MP4 files (header + the segments covering them,
/// timestamps moved to 0).
enum StreamPieces {
    /// The segments that hold the song from one time to another (s), as one file that starts at 0, and where it starts in the
    /// song.
    static func fetch(_ source: SilenceSource, from: TimeInterval, to: TimeInterval) async throws -> (data: Data, start: TimeInterval) {
        switch source {
        case .indexed(let url, let headers, let initRange, let indexRange):
            let (header, spans) = try await index(url, headers: headers, initRange: initRange, indexRange: indexRange)
            let part = SoundPiece.covering(spans.map(\.duration), from: from, to: to)
            return (try await piece(header: header, url: url, headers: headers, spans: Array(spans[part.segments])), part.start)
        case .hls(let url, let headers):
            let playlist = try HLSMediaPlaylist(String(decoding: try await get(url, headers: headers, range: nil), as: UTF8.self), base: url)
            let part = SoundPiece.covering(playlist.segments.map(\.duration), from: from, to: to)
            return (try await joined(playlist, Array(playlist.segments[part.segments]), headers: headers), part.start)
        }
    }

    static func fetch(_ source: SilenceSource, intro: TimeInterval, tail: TimeInterval) async throws -> (intro: Data, tail: Data?, tailStart: TimeInterval?, length: TimeInterval) {
        switch source {
        case .indexed(let url, let headers, let initRange, let indexRange):
            let (header, spans) = try await index(url, headers: headers, initRange: initRange, indexRange: indexRange)
            let total = spans.reduce(0) { $0 + $1.duration }
            let introSpans = prefix(spans, covering: intro)
            let introData = try await piece(header: header, url: url, headers: headers, spans: introSpans)
            // A short song: its start already holds its end.
            guard total > intro + tail / 2 else { return (introData, nil, nil, total) }
            let tailSpans = suffix(spans, covering: tail)
            let tailStart = total - tailSpans.reduce(0) { $0 + $1.duration }
            return (introData, try await piece(header: header, url: url, headers: headers, spans: tailSpans), tailStart, total)
        case .hls(let url, let headers):
            let text = String(decoding: try await get(url, headers: headers, range: nil), as: UTF8.self)
            let playlist = try HLSMediaPlaylist(text, base: url)
            let header = try await get(playlist.map, headers: headers, range: playlist.mapRange)
            let spans = playlist.segments.map { (range: $0, duration: $0.duration) }
            let introData = try await joined(playlist, prefix(spans, covering: intro).map(\.range), headers: headers, header: header)
            let total = playlist.segments.reduce(0) { $0 + $1.duration }
            guard total > intro + tail / 2 else { return (introData, nil, nil, total) }
            let tailSpans = suffix(spans, covering: tail)
            let tailStart = total - tailSpans.reduce(0) { $0 + $1.duration }
            return (introData, try await joined(playlist, tailSpans.map(\.range), headers: headers, header: header), tailStart, total)
        }
    }

    /// A file's header, and where each of its segments lies in it.
    private static func index(_ url: URL, headers: [String: String], initRange: ClosedRange<Int>, indexRange: ClosedRange<Int>) async throws
        -> (header: Data, spans: [(range: Range<Int>, duration: TimeInterval)]) {
        let head = try await get(url, headers: headers, range: 0...indexRange.upperBound)
        guard head.count > indexRange.upperBound else { throw FragmentedMP4.Failure("short header") }
        let index = try FragmentedMP4.parseIndex(head, at: indexRange.lowerBound)
        var offset = indexRange.upperBound + 1 + index.firstOffset
        var spans: [(range: Range<Int>, duration: TimeInterval)] = []
        for ref in index.references {
            spans.append((offset..<(offset + ref.size), ref.duration))
            offset += ref.size
        }
        guard !spans.isEmpty else { throw FragmentedMP4.Failure("empty index") }
        return (Data(head.prefix(initRange.upperBound + 1)), spans)
    }

    private static func joined(_ playlist: HLSMediaPlaylist, _ segments: [HLSMediaPlaylist.Segment], headers: [String: String], header: Data? = nil) async throws -> Data {
        var data: Data
        if let header { data = header } else { data = try await get(playlist.map, headers: headers, range: playlist.mapRange) }
        for segment in segments {
            data.append(FragmentedMP4.strippingSegmentBoxes(try await get(segment.url, headers: headers, range: segment.range)))
        }
        try FragmentedMP4.rebase(&data)
        return data
    }

    private static func prefix<T>(_ spans: [(range: T, duration: TimeInterval)], covering seconds: TimeInterval) -> [(range: T, duration: TimeInterval)] {
        var out: [(range: T, duration: TimeInterval)] = []
        var covered: TimeInterval = 0
        for span in spans where covered < seconds {
            out.append(span)
            covered += span.duration
        }
        return out
    }

    private static func suffix<T>(_ spans: [(range: T, duration: TimeInterval)], covering seconds: TimeInterval) -> [(range: T, duration: TimeInterval)] {
        Array(prefix(spans.reversed(), covering: seconds).reversed())
    }

    private static func piece(header: Data, url: URL, headers: [String: String], spans: [(range: Range<Int>, duration: TimeInterval)]) async throws -> Data {
        guard let lower = spans.first?.range.lowerBound, let upper = spans.last?.range.upperBound else { throw FragmentedMP4.Failure("no segments") }
        var body = try await get(url, headers: headers, range: lower...(upper - 1))
        guard body.count == upper - lower else { throw FragmentedMP4.Failure("short segments") }
        try FragmentedMP4.rebase(&body)
        var out = header
        out.append(body)
        return out
    }

    static func get(_ url: URL, headers: [String: String], range: ClosedRange<Int>?) async throws -> Data {
        var request = URLRequest(url: url, timeoutInterval: 20)
        for (k, v) in headers { request.setValue(v, forHTTPHeaderField: k) }
        if let range { request.setValue("bytes=\(range.lowerBound)-\(range.upperBound)", forHTTPHeaderField: "Range") }
        let (data, response) = try await URLSession.shared.data(for: request)
        guard let http = response as? HTTPURLResponse, http.statusCode == 200 || http.statusCode == 206 else {
            throw FragmentedMP4.Failure("HTTP \((response as? HTTPURLResponse)?.statusCode ?? 0)")
        }
        if let range, http.statusCode == 200, data.count > range.upperBound {
            return data.subdata(in: range.lowerBound..<(range.upperBound + 1))
        }
        return data
    }
}

/// An HLS media playlist of fragmented MP4 segments: the `#EXT-X-MAP` header and each segment with its length.
public struct HLSMediaPlaylist: Sendable {
    public struct Segment: Sendable, Hashable {
        public var url: URL
        public var duration: TimeInterval
        public var range: ClosedRange<Int>?
    }

    public var map: URL
    public var mapRange: ClosedRange<Int>?
    public var segments: [Segment]

    public init(_ text: String, base: URL) throws {
        var map: URL?
        var mapRange: ClosedRange<Int>?
        var segments: [Segment] = []
        var duration: TimeInterval = 0
        var range: ClosedRange<Int>?
        var lastEnd = 0
        for raw in text.split(whereSeparator: \.isNewline) {
            let line = raw.trimmingCharacters(in: .whitespaces)
            if line.hasPrefix("#EXT-X-KEY"), !line.contains("METHOD=NONE") {
                throw FragmentedMP4.Failure("encrypted stream")
            } else if line.hasPrefix("#EXT-X-MAP:") {
                let attrs = Self.attributes(String(line.dropFirst("#EXT-X-MAP:".count)))
                map = attrs["URI"].flatMap { URL(string: $0, relativeTo: base)?.absoluteURL }
                mapRange = attrs["BYTERANGE"].flatMap { Self.byteRange($0, after: 0) }
            } else if line.hasPrefix("#EXTINF:") {
                duration = Double(line.dropFirst("#EXTINF:".count).split(separator: ",").first ?? "") ?? 0
            } else if line.hasPrefix("#EXT-X-BYTERANGE:") {
                range = Self.byteRange(String(line.dropFirst("#EXT-X-BYTERANGE:".count)), after: lastEnd)
            } else if !line.isEmpty, !line.hasPrefix("#"), let url = URL(string: line, relativeTo: base)?.absoluteURL {
                segments.append(Segment(url: url, duration: duration, range: range))
                if let range { lastEnd = range.upperBound + 1 }
                duration = 0
                range = nil
            }
        }
        guard let map else { throw FragmentedMP4.Failure("not a fragmented MP4 playlist") }
        guard !segments.isEmpty else { throw FragmentedMP4.Failure("no segments") }
        self.map = map
        self.mapRange = mapRange
        self.segments = segments
    }

    /// "length@offset" (offset defaults to just after the previous range).
    private static func byteRange(_ text: String, after previousEnd: Int) -> ClosedRange<Int>? {
        let parts = text.split(separator: "@")
        guard let length = parts.first.flatMap({ Int($0) }), length > 0 else { return nil }
        let start = parts.count > 1 ? Int(parts[1]) ?? previousEnd : previousEnd
        return start...(start + length - 1)
    }

    static func attributes(_ text: String) -> [String: String] {
        var out: [String: String] = [:]
        var key = "", value = ""
        var inKey = true, quoted = false
        func flush() {
            if !key.isEmpty { out[key] = value }
            key = ""; value = ""; inKey = true
        }
        for ch in text {
            if inKey {
                if ch == "=" { inKey = false } else { key.append(ch) }
            } else if ch == "\"" {
                quoted.toggle()
            } else if ch == ",", !quoted {
                flush()
            } else {
                value.append(ch)
            }
        }
        flush()
        return out
    }
}
