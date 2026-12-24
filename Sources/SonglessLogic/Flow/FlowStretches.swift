import Foundation

// What is measured in the middle of a song, for a place someone chose there, and the waveform of the whole song. Port:
// windows/src/OpenMusic.Core/Playback/Flow/FlowStretches.cs. The sound itself is fetched and decoded by `FlowAnalyzer`
// (OpenMusicCore), so all of this can be tested without a Mac.

/// What is known of a song around a place chosen in it (`FlowStretches.at`).
public struct FlowPlace: Sendable, Equatable {
    /// The song with the beat there (`FlowInfo.place`), as far as it is known.
    public var info: FlowInfo
    /// Where the piece measured for it begins (s). Nil: none is needed.
    public var stretch: TimeInterval?
    /// The beat is known, or can't be had now: the transition goes by time then. False: measure `stretch`.
    public var isReady: Bool
    /// An older analyzer measured the piece (`BeatAnalyzer.version`): it counts, and is worth measuring again while the song's
    /// audio is open.
    public var isOld: Bool

    /// Nothing better can be had now. Only then is a song put on the beat there: on an old one it could come half a beat beside
    /// the other song.
    public var isSettled: Bool { isReady && !isOld }

    public init(info: FlowInfo, stretch: TimeInterval?, isReady: Bool, isOld: Bool = false) {
        self.info = info
        self.stretch = stretch
        self.isReady = isReady
        self.isOld = isOld
    }
}

/// Cutting a piece out of a song so that its first sample lies exactly where it was asked for: beats are placed by it.
public struct SoundPiece: Sendable {
    /// The segments of a stream that hold the song from one time to another, and where the first of them starts (s). There is
    /// always one.
    public static func covering(_ durations: [TimeInterval], from: TimeInterval, to: TimeInterval) -> (segments: Range<Int>, start: TimeInterval) {
        var first = 0, start = 0.0
        while first < durations.count - 1, start + durations[first] <= from {
            start += durations[first]
            first += 1
        }
        var last = first, end = start
        while last < durations.count, last == first || end < to {
            end += durations[last]
            last += 1
        }
        return (first..<last, start)
    }

    private let from: TimeInterval, rate: Double, count: Int
    /// Mono, `rate` a second, the first one at `from`.
    public private(set) var samples: [Float] = []
    private var skip: Int?

    public init(from: TimeInterval, to: TimeInterval, rate: Double) {
        self.from = from
        self.rate = rate
        count = max(0, Int(((to - from) * rate).rounded()))
    }

    public var isFull: Bool { samples.count >= count }

    /// The next decoded samples; `time`: where the first of them is in the song (only the first ones' counts, the others follow
    /// on). Those before the piece are left out, and a decoder that begins late leaves silence.
    public mutating func add(_ next: some RandomAccessCollection<Float>, at time: TimeInterval) {
        if skip == nil {
            let off = Int(((from - time) * rate).rounded())
            if off < 0 { samples = [Float](repeating: 0, count: min(count, -off)) }
            skip = max(0, off)
        }
        let left = min(skip ?? 0, next.count)
        skip = (skip ?? 0) - left
        samples.append(contentsOf: next.dropFirst(left).prefix(count - samples.count))
    }
}

/// The pieces measured around chosen places, kept in flow-places.json, and the last songs' waveforms. Thread-safe.
public final class FlowStretches: @unchecked Sendable {
    /// One measured piece. `grid` nil: measured, and no beat in it.
    public struct Piece: Sendable {
        public var grid: BeatGrid?
        public var wave: FlowWaveform?

        public init(grid: BeatGrid?, wave: FlowWaveform?) {
            self.grid = grid
            self.wave = wave
        }
    }

    /// The file: the piece used longest ago first.
    private struct Saved: Codable {
        /// `analyzer`: as `FlowInfo.analyzer`.
        struct Place: Codable { var audio: String, start: TimeInterval, grid: BeatGrid?, analyzer: Int? }
        struct Reading: Decodable { var version: Int, places: [LenientEntry<Place>] }
        /// `FlowStretches.version`: another one's isn't used.
        var version: Int
        var places: [Place]
    }

    private struct Key: Hashable { var audio: String, start: TimeInterval }
    private struct Kept {
        var grid: BeatGrid?, analyzer: Int?, used: Int
        /// As `FlowInfo.isCurrent`.
        var isCurrent: Bool { (analyzer ?? 0) >= BeatAnalyzer.version || grid?.isTrusted != true }
    }
    private struct Failure { var at: Date, pause: Bool, link: URL }

    /// Read and changed with the lock.
    private final class Measuring: @unchecked Sendable {
        var task: Task<BeatGrid?, Never>?
        var waiting = 0
    }

    /// The file's, as `Measured.beatsVersion`.
    static let version = 2
    /// The most pieces kept (about 3 KB each; the file is written whole).
    public static let most = 400
    /// What couldn't be had isn't tried again from the same link for this long.
    public static let failedFor: TimeInterval = 30 * 60
    /// The songs whose waveform is kept.
    private static let mostWaves = 12

    private let lock = NSLock()
    private let file: URL?
    private let saveDelay: Duration
    private let isPaused: @Sendable () -> Bool
    private var loaded: [Key: Kept]?
    private var measuring: [Key: Measuring] = [:]
    private var failed: [Key: Failure] = [:]
    private var waves: [(audio: String, wave: SongWaveform)] = []
    private var used = 0
    private var saveScheduled = false

    /// - Parameter isPaused: YouTube's bot check rests; a piece refused by it is asked for again once that is over.
    public init(file: URL?, saveDelay: Duration = .seconds(3), isPaused: @escaping @Sendable () -> Bool = { YouTubeBotCheck.isPaused }) {
        self.file = file
        self.saveDelay = saveDelay
        self.isPaused = isPaused
    }

    /// What is known around a place chosen in a song. Nothing is measured by asking.
    /// - Parameters:
    ///   - info: the song as measured, before `starting(at:)` and `ending(at:)` (which leave the beat at the place alone).
    ///   - audioID: the audio that plays for it.
    ///   - place: the place (s) if one holds.
    ///   - leaving: the song is left there; else the transition comes into it.
    ///   - link: the one there is for it: another one than the one a piece couldn't be had from is tried again.
    public func at(_ info: FlowInfo, audioID: String, place: TimeInterval?, leaving: Bool, length: TimeInterval?, link: URL? = nil) -> FlowPlace {
        guard let place else { return FlowPlace(info: info, stretch: nil, isReady: true) }
        var info = info
        if let grid = TransitionPlaces.knownAt(info, place: place, leaving: leaving) {
            info.place = grid
            return FlowPlace(info: info, stretch: nil, isReady: true)
        }
        let key = Key(audio: audioID, start: TransitionPlaces.stretchAt(place, length: length ?? info.length))
        return lock.withLock {
            load()
            if let kept = loaded?[key] {
                used += 1
                loaded?[key]?.used = used
                info.place = kept.grid
                return FlowPlace(info: info, stretch: key.start, isReady: true, isOld: !kept.isCurrent && !hasFailed(key, link))
            }
            return FlowPlace(info: info, stretch: key.start, isReady: hasFailed(key, link))
        }
    }

    public func isMeasuring(_ audioID: String, start: TimeInterval) -> Bool {
        lock.withLock { measuring[Key(audio: audioID, start: start)] != nil }
    }

    /// Measures the piece of a song that begins at `start` (`FlowPlace.stretch`) from the file or the link there is already.
    /// One measurement for all who ask; it stops when the last one doesn't wait any more. Nil: no beat there, or it can't be had
    /// (`at` tells the two apart).
    /// - Parameter measure: fetches and measures it; nil when it can't be read that way.
    public func stretch(_ audioID: String, link: URL, expiresAt: Date?, start: TimeInterval, measure: @escaping @Sendable () async throws -> Piece?) async -> BeatGrid? {
        let key = Key(audio: audioID, start: start)
        let found: (known: BeatGrid?, running: Measuring?, task: Task<BeatGrid?, Never>?) = lock.withLock {
            load()
            // One an older analyzer measured is kept until the new one is there.
            let kept = loaded?[key]
            if let kept, kept.isCurrent { return (kept.grid, nil, nil) }
            if hasFailed(key, link) { return (kept?.grid, nil, nil) }
            if let running = measuring[key] {
                running.waiting += 1
                return (nil, running, running.task)
            }
            // A link about to run out isn't begun with; the player or the preview has a new one soon enough.
            if let expiresAt, expiresAt.timeIntervalSinceNow < 60 {
                fail(key, pause: false, link)
                return (kept?.grid, nil, nil)
            }
            let own = Measuring()
            own.waiting = 1
            let task = Task.detached(priority: .utility) { [self] in await run(key, link, own, measure) }
            own.task = task
            measuring[key] = own
            return (nil, own, task)
        }
        guard let running = found.running, let task = found.task else { return found.known }
        let waits = Waiter()
        let grid = await withTaskCancellationHandler { await task.value } onCancel: { leave(key, running, waits) }
        leave(key, running, waits)
        return grid
    }

    /// Whoever asked counts once, whether it was cancelled or got its answer.
    private final class Waiter: @unchecked Sendable { var hasLeft = false }

    private func leave(_ key: Key, _ running: Measuring, _ waiter: Waiter) {
        lock.withLock {
            guard !waiter.hasLeft else { return }
            waiter.hasLeft = true
            running.waiting -= 1
            guard running.waiting == 0 else { return }
            if measuring[key] === running { measuring[key] = nil }
            running.task?.cancel()
        }
    }

    private func run(_ key: Key, _ link: URL, _ running: Measuring, _ measure: @Sendable () async throws -> Piece?) async -> BeatGrid? {
        var piece: Piece?, paused = false
        do {
            piece = try await YouTubeBotCheck.$background.withValue(true) { try await measure() }
            // Nobody waits for it any more: no failure.
            try Task.checkCancellation()
            let grid = piece?.grid
            diag("flow", "measured at \(Int(key.start)) s: \(piece == nil ? "not to be had" : grid.map { String(format: "%.1f BPM (%.0f %%)", $0.bpm, $0.confidence * 100) } ?? "no beat")")
        } catch {
            if Task.isCancelled { return nil }
            paused = YouTubeBotCheck.isBotCheck(error.localizedDescription)
            diag("flow", "couldn't measure a place: \(paused ? "YouTube's bot check, measured once it's over" : error.localizedDescription)")
        }
        let grid: BeatGrid? = lock.withLock {
            if measuring[key] === running { measuring[key] = nil }
            guard let piece else {
                fail(key, pause: paused, link)
                return loaded?[key]?.grid
            }
            failed[key] = nil
            load()
            used += 1
            loaded?[key] = Kept(grid: piece.grid, analyzer: BeatAnalyzer.version, used: used)
            if let count = loaded?.count, count > Self.most, let oldest = loaded?.min(by: { $0.value.used < $1.value.used })?.key { loaded?[oldest] = nil }
            _ = join([piece.wave], of: key.audio)
            return piece.grid
        }
        if piece != nil { scheduleSave() }
        return grid
    }

    /// With the lock.
    private func hasFailed(_ key: Key, _ link: URL?) -> Bool {
        guard let failure = failed[key] else { return false }
        if failure.pause { return isPaused() }
        return Date().timeIntervalSince(failure.at) < Self.failedFor && (link == nil || link == failure.link)
    }

    /// With the lock.
    private func fail(_ key: Key, pause: Bool, _ link: URL) {
        if failed.count > 500 { failed.removeAll() }
        failed[key] = Failure(at: Date(), pause: pause, link: link)
    }

    // MARK: The file

    /// With the lock: read when first asked for.
    private func load() {
        guard loaded == nil else { return }
        var all: [Key: Kept] = [:]
        if let file, let data = try? Data(contentsOf: file), let saved = try? JSONDecoder().decode(Saved.Reading.self, from: data), saved.version == Self.version {
            for place in saved.places.compactMap(\.value) where place.grid.map({ $0.bpm > 0 }) ?? true {
                used += 1
                all[Key(audio: place.audio, start: place.start)] = Kept(grid: place.grid, analyzer: place.analyzer, used: used)
            }
        }
        loaded = all
    }

    private func scheduleSave() {
        guard let file else { return }
        let first: Bool = lock.withLock {
            defer { saveScheduled = true }
            return !saveScheduled
        }
        guard first else { return }
        Task.detached(priority: .background) { [self] in
            try? await Task.sleep(for: saveDelay)
            let saved: Saved = lock.withLock {
                saveScheduled = false
                let places = (loaded ?? [:]).sorted { $0.value.used < $1.value.used }.map { Saved.Place(audio: $0.key.audio, start: $0.key.start, grid: $0.value.grid, analyzer: $0.value.analyzer) }
                return Saved(version: Self.version, places: places)
            }
            guard let data = try? JSONEncoder().encode(saved) else { return }
            try? FileManager.default.createDirectory(at: file.deletingLastPathComponent(), withIntermediateDirectories: true)
            try? data.write(to: file, options: .atomic)
        }
    }

    // MARK: Waveforms

    /// The song's waveform as far as it is known.
    public func wave(of audioID: String) -> SongWaveform { lock.withLock { waves.first { $0.audio == audioID }?.wave } ?? .empty }

    /// Adds measured pieces to a song's waveform.
    @discardableResult
    public func add(_ pieces: [FlowWaveform?], of audioID: String) -> SongWaveform { lock.withLock { join(pieces, of: audioID) } }

    /// With the lock.
    private func join(_ pieces: [FlowWaveform?], of audioID: String) -> SongWaveform {
        let at = waves.firstIndex { $0.audio == audioID }
        var wave = at.map { waves.remove(at: $0).wave } ?? .empty
        for piece in pieces { wave = wave.with(piece) }
        waves.append((audioID, wave))
        if waves.count > Self.mostWaves { waves.removeFirst() }
        return wave
    }
}
