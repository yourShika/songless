import Foundation

// What one device measured in a song (Flow's beats, Skip Silence's silence), as the hub carries it for the others
// (hub/PROTOCOL.md 7a, collections `beats` and `silence`). No audio here: the app turns its own measurements into these.
// Port: windows/src/OpenMusic.Core/Library/Measurements.cs. Both run the cases in
// Tests/SonglessLogicTests/Fixtures/measurements.json.

/// Who measured, and how.
public enum Measured {
    /// Raise these when a measurement can't be used beside one of the version before, on both apps together: one of another
    /// version isn't used, and an older one is replaced. A beat that only comes out better raises `BeatAnalyzer.version`
    /// instead (`BeatsRecord.analyzer`): old and new apps keep using each other's.
    /// Beats 2 (2026-12-14): the analyzer with bass, notes and surer bars.
    public static let beatsVersion = 2
    public static let silenceVersion = 1
    public static let iPhone = "ios"
    public static let windows = "windows"

    static func short(_ value: Double, _ digits: Int) -> Double {
        let factor = pow(10, Double(digits))
        return (value * factor).rounded() / factor
    }
}

/// The beat at a song's start or end (`BeatGrid`), small enough to share.
public struct GridRecord: Codable, Sendable, Hashable {
    public var bpm: Double?
    public var firstBeat: Double?
    public var barPhase: Int?
    public var confidence: Double?
    /// One byte a beat, base64: the square root of its loudness (so quiet beats keep their detail), 255 for 1.
    public var energy: String?
    /// Bass, middle and top, three bytes a beat, base64, and how much of each note is heard (12 bytes), as in `BeatGrid`.
    public var bands: String?
    public var chroma: String?
    public var barSure: Double?

    public init(bpm: Double, firstBeat: Double, barPhase: Int, confidence: Double, energy: [Float], bands: Data? = nil, chroma: Data? = nil,
                barSure: Double? = nil) {
        self.bpm = Measured.short(bpm, 4)
        self.firstBeat = Measured.short(firstBeat, 4)
        self.barPhase = barPhase
        self.confidence = Measured.short(confidence, 3)
        self.energy = Data(energy.map { UInt8((min(1, max(0, $0.isFinite ? $0 : 0)).squareRoot() * 255).rounded()) }).base64EncodedString()
        self.bands = bands?.base64EncodedString()
        self.chroma = chroma?.base64EncodedString()
        self.barSure = barSure.map { Measured.short($0, 3) }
    }

    public init(from decoder: any Decoder) throws {
        let container = try decoder.container(keyedBy: CodingKeys.self)
        bpm = container.sharedNumber(forKey: .bpm)
        firstBeat = container.sharedNumber(forKey: .firstBeat)
        barPhase = container.sharedNumber(forKey: .barPhase).map { $0 >= 0 && $0 < 4 ? Int($0) : -1 }
        confidence = container.sharedNumber(forKey: .confidence)
        energy = try container.decodeIfPresent(String.self, forKey: .energy)
        bands = try container.decodeIfPresent(String.self, forKey: .bands)
        chroma = try container.decodeIfPresent(String.self, forKey: .chroma)
        barSure = container.sharedNumber(forKey: .barSure)
    }

    public struct Values: Sendable, Hashable {
        public var bpm: Double
        public var firstBeat: Double
        public var barPhase: Int
        public var confidence: Double
        public var energy: [Float]
        public var bands: Data?
        public var chroma: Data?
        public var barSure: Double?

        var period: Double { 60 / bpm }
    }

    /// Nil when it isn't a beat anyone could have measured.
    public var values: Values? {
        guard let bpm, (30...400).contains(bpm), let firstBeat, (0...86_400).contains(firstBeat), let barPhase, (0..<4).contains(barPhase),
              let confidence, (0...1).contains(confidence), let energy, energy.utf8.count <= 4000, let bytes = Data(base64Encoded: energy) else { return nil }
        // These can do without: the rest is still a beat.
        let bands = self.bands.flatMap { $0.utf8.count <= 12_000 ? Data(base64Encoded: $0) : nil }.flatMap { $0.count == bytes.count * 3 ? $0 : nil }
        let chroma = self.chroma.flatMap { $0.utf8.count <= 100 ? Data(base64Encoded: $0) : nil }.flatMap { $0.count == 12 ? $0 : nil }
        return Values(bpm: bpm, firstBeat: firstBeat, barPhase: barPhase, confidence: confidence,
                      energy: bytes.map { Float($0) / 255 * (Float($0) / 255) }, bands: bands, chroma: chroma,
                      barSure: barSure.flatMap { (0...1).contains($0) ? $0 : nil })
    }

    /// As `BeatGrid.minConfidence`: Flow mixes on it.
    static let minConfidence = 0.3
    var isTrusted: Bool { (bpm ?? 0) >= 30 && (confidence ?? 0) >= Self.minConfidence }

    /// Every time `offset` seconds earlier. A beat that would come before the song goes.
    func earlier(by offset: Double) -> GridRecord {
        guard var values else { return self }
        values.firstBeat -= offset
        if values.firstBeat < 0 {
            values.firstBeat += values.period
            values.barPhase = (values.barPhase + 3) % 4
            if !values.energy.isEmpty { values.energy.removeFirst() }
            values.bands = values.bands.map { Data($0.dropFirst(3)) }
        }
        return GridRecord(bpm: values.bpm, firstBeat: max(0, values.firstBeat), barPhase: values.barPhase, confidence: values.confidence, energy: values.energy,
                          bands: values.bands, chroma: values.chroma, barSure: values.barSure)
    }
}

/// A song's beats as a device measured them (id: the audio's, `provider:trackId`).
public struct BeatsRecord: Codable, Sendable, Hashable {
    public var v: Int
    /// `Measured.iPhone` or `Measured.windows`: their decoders may start a song some milliseconds apart (`BeatOffsets`).
    public var by: String
    /// The beat as it was first found: what a transition moved by beats is counted on, also by the apps that know no other
    /// (before 2026-12-24).
    public var intro: GridRecord?
    public var tail: GridRecord?
    /// Where it is found now, when that is elsewhere (`FlowInfo.introBefore`).
    public var introNow: GridRecord?
    public var tailNow: GridRecord?
    public var lead: Double?
    public var length: Double?
    /// `FlowInfo.analyzer`: a newer one replaces an older one.
    public var analyzer: Int?

    public init(by: String, intro: GridRecord?, tail: GridRecord?, lead: Double, length: Double?, analyzer: Int? = nil, introNow: GridRecord? = nil,
                tailNow: GridRecord? = nil) {
        v = Measured.beatsVersion
        self.by = by
        self.intro = intro
        self.tail = tail
        self.introNow = introNow
        self.tailNow = tailNow
        self.lead = Measured.short(lead, 4)
        self.length = length.map { Measured.short($0, 3) }
        self.analyzer = analyzer
    }

    public init(from decoder: any Decoder) throws {
        let container = try decoder.container(keyedBy: CodingKeys.self)
        v = try container.decode(Int.self, forKey: .v)
        by = try container.decode(String.self, forKey: .by)
        intro = try container.decodeIfPresent(GridRecord.self, forKey: .intro)
        tail = try container.decodeIfPresent(GridRecord.self, forKey: .tail)
        introNow = try container.decodeIfPresent(GridRecord.self, forKey: .introNow)
        tailNow = try container.decodeIfPresent(GridRecord.self, forKey: .tailNow)
        lead = container.sharedNumber(forKey: .lead)
        length = container.sharedNumber(forKey: .length)
        analyzer = container.sharedNumber(forKey: .analyzer).flatMap { $0 >= 0 && $0 < 1000 ? Int($0) : nil }
    }

    /// False: another version of the analyzer, or a beat that can't be one.
    public var isUsable: Bool { v == Measured.beatsVersion && [intro, tail, introNow, tailNow].allSatisfy { $0 == nil || $0?.values != nil } }

    /// The other app's measurement in this one's time, or nil while a beat's offset isn't known: mixed on a beat that is
    /// off, two songs would gallop.
    public func inTime(of offsets: BeatOffsets) -> BeatsRecord? {
        if intro?.isTrusted == true || introNow?.isTrusted == true, offsets.intro == nil { return nil }
        if tail?.isTrusted == true || tailNow?.isTrusted == true, offsets.tail == nil { return nil }
        var record = self
        record.intro = intro?.earlier(by: offsets.intro ?? 0)
        record.tail = tail?.earlier(by: offsets.tail ?? 0)
        record.introNow = introNow?.earlier(by: offsets.intro ?? 0)
        record.tailNow = tailNow?.earlier(by: offsets.tail ?? 0)
        record.lead = Measured.short(max(0, (lead ?? 0) - (offsets.intro ?? 0.05)), 4)
        return record
    }
}

/// How much later the other app puts a beat than this one, in seconds, at a song's start and at its end. The analysis is the
/// same on both, but each decoder has its own idea of where the first sample is, and that is the same for every song of a
/// service: so it is found by comparing songs both have measured, and counts once three of them agree within 12 ms.
public struct BeatOffsets: Sendable, Hashable {
    public static let needed = 3
    public static let tolerance = 0.012

    public var intro: Double?
    public var tail: Double?

    public init(intro: Double? = nil, tail: Double? = nil) {
        self.intro = intro
        self.tail = tail
    }

    /// - Parameter pairs: the same songs, measured by the other app and by this one.
    public static func between(_ pairs: [(other: BeatsRecord, own: BeatsRecord)]) -> BeatOffsets {
        let all = pairs.filter { $0.other.v == Measured.beatsVersion && $0.own.v == Measured.beatsVersion }
        return BeatOffsets(intro: agreed(all.compactMap { apart($0.other.intro, $0.own.intro, alike: $0.other.analyzer == $0.own.analyzer) }),
                           tail: agreed(all.compactMap { apart($0.other.tail, $0.own.tail, alike: $0.other.analyzer == $0.own.analyzer) }))
    }

    /// How far the beats are apart, at most half a beat. Nil when they can't be compared: no clear beat, or another tempo
    /// was found. Measured by two versions (not `alike`), one may be on the half beat: that isn't the decoder's doing, so it
    /// doesn't count.
    private static func apart(_ other: GridRecord?, _ own: GridRecord?, alike: Bool) -> Double? {
        guard let other, let own, other.isTrusted, own.isTrusted, let a = other.values, let b = own.values, abs(a.bpm - b.bpm) <= b.bpm * 0.001 else { return nil }
        let apart = a.firstBeat - b.firstBeat
        let step = alike ? b.period : b.period / 2
        return apart - (apart / step).rounded() * step
    }

    private static func agreed(_ apart: [Double]) -> Double? {
        guard apart.count >= needed else { return nil }
        let sorted = apart.sorted()
        let middle = sorted[sorted.count / 2]
        let near = sorted.count { abs($0 - middle) <= tolerance }
        return near >= needed && near * 4 >= sorted.count * 3 ? middle : nil
    }
}

/// Where a song is silent as a device measured it (id: the audio's, `provider:trackId`).
public struct SilenceRecord: Codable, Sendable, Hashable {
    public var v: Int
    public var by: String
    public var leading: Double?
    public var trailing: Double?
    /// Only when the whole song was measured (a downloaded file), as `length`.
    public var soundEnd: Double?
    public var length: Double?

    public init(by: String, leading: Double, trailing: Double?, soundEnd: Double?, length: Double?) {
        v = Measured.silenceVersion
        self.by = by
        self.leading = Measured.short(leading, 3)
        self.trailing = trailing.map { Measured.short($0, 3) }
        self.soundEnd = soundEnd.map { Measured.short($0, 3) }
        self.length = length.map { Measured.short($0, 3) }
    }

    public init(from decoder: any Decoder) throws {
        let container = try decoder.container(keyedBy: CodingKeys.self)
        v = try container.decode(Int.self, forKey: .v)
        by = try container.decode(String.self, forKey: .by)
        leading = container.sharedNumber(forKey: .leading)
        trailing = container.sharedNumber(forKey: .trailing)
        soundEnd = container.sharedNumber(forKey: .soundEnd)
        length = container.sharedNumber(forKey: .length)
    }

    public var isWhole: Bool { soundEnd != nil }

    /// For a device of this kind. The other app's decoder may start the song up to a twentieth of a second apart, and
    /// Windows listens in mono at a quarter of the rate: its sound counts as starting that much earlier and ending that
    /// much later, so nothing heard is ever cut. Nil when it can't be used.
    public func usable(on device: String) -> SilenceRecord? {
        guard v == Measured.silenceVersion, let leading, (0...86_400).contains(leading), (trailing ?? 0) >= 0, (soundEnd ?? 0) >= 0, (length ?? 0) >= 0 else { return nil }
        let margin = by == device ? 0 : 0.05
        return SilenceRecord(by: by, leading: max(0, leading - margin), trailing: trailing.map { max(0, $0 - margin) }, soundEnd: soundEnd.map { $0 + margin }, length: length)
    }
}

extension SharedSpec where Value == BeatsRecord {
    public static var beats: Self { SharedSpec("beats", cap: 3000, isAutomatic: true, isInBackup: false, isBulk: true) }
}

extension SharedSpec where Value == SilenceRecord {
    public static var silence: Self { SharedSpec("silence", cap: 4000, isAutomatic: true, isInBackup: false, isBulk: true) }
}

/// The measurements every device shares: a song one of them measured isn't fetched and measured again on the others. What
/// this device measured stays in the analyzers' own files and counts first; the rest comes from the collections. Nothing is
/// written during a Private Session. Songs go by the id of the audio that plays (a stand-in's, a download's). Safe to ask
/// from any thread.
public final class MeasurementSharing: @unchecked Sendable {
    private let beats: SharedCollection<BeatsRecord>
    private let silences: SharedCollection<SilenceRecord>
    private let device: String
    private let ownBeats: @Sendable (String) -> BeatsRecord?
    private let lock = NSLock()
    private var allBeats: [String: BeatsRecord]
    private var allSilences: [String: SilenceRecord]
    /// Songs this device and the other app both measured, by service.
    private var pairs: [String: [String: (other: BeatsRecord, own: BeatsRecord)]] = [:]
    private var offsets: [String: BeatOffsets] = [:]
    private var ready: [String: BeatsRecord] = [:]

    /// - Parameters:
    ///   - device: `Measured.iPhone` or `Measured.windows`.
    ///   - ownBeats: what this device measured itself, by the audio's id.
    @MainActor
    public init(_ store: SharedRecordStore, device: String, ownBeats: @escaping @Sendable (String) -> BeatsRecord?) {
        beats = store[.beats]
        silences = store[.silence]
        self.device = device
        self.ownBeats = ownBeats
        allBeats = beats.all
        allSilences = silences.all
        for (id, record) in allBeats where record.by != device { _ = compare(id, record, ownBeats(id)) }
        beats.onChange { [weak self] in self?.beatsChanged($0.ids) }
        silences.onChange { [weak self] _ in
            guard let self else { return }
            let all = silences.all
            lock.withLock { self.allSilences = all }
        }
    }

    @MainActor
    private func beatsChanged(_ ids: some Sequence<String>) {
        let all = beats.all
        // Asked before the lock: it is another one's.
        let own = Dictionary(uniqueKeysWithValues: Set(ids).map { ($0, all[$0]?.by == device ? nil : ownBeats($0)) })
        lock.withLock {
            allBeats = all
            for (id, own) in own {
                ready[id] = nil
                if let record = all[id] { _ = compare(id, record, own) }
            }
        }
    }

    /// Another device's beats for the song, good enough to mix on; nil: none, so it is measured here.
    public func beats(of id: String) -> BeatsRecord? {
        lock.withLock {
            if let known = ready[id] { return known }
            guard let record = allBeats[id], record.isUsable,
                  let found = record.by == device ? record : record.inTime(of: offsets[Self.service(id)] ?? BeatOffsets()) else { return nil }
            ready[id] = found
            return found
        }
    }

    /// Another device's beats to show (the tempo is right even where the beat may be off by some milliseconds).
    public func shownBeats(of id: String) -> BeatsRecord? {
        lock.withLock { allBeats[id].flatMap { $0.isUsable ? $0 : nil } }
    }

    public func silence(of id: String) -> SilenceRecord? {
        lock.withLock { allSilences[id]?.usable(on: device) }
    }

    /// This device measured the song, or plays it and measured it before (outside a Private Session then: what is written
    /// now is what the listener plays now). Only what no device has yet is shared, or has from an older analyzer.
    @MainActor
    public func share(_ id: String, beats measured: BeatsRecord?, silence: SilenceRecord?) {
        // One of the version before isn't worth sharing: the others measure better themselves.
        if let measured, measured.v == Measured.beatsVersion {
            if let record = beats[id], record.v >= Measured.beatsVersion,
               !(record.v == Measured.beatsVersion && (measured.analyzer ?? 0) > (record.analyzer ?? 0)) {
                lock.withLock { if compare(id, record, measured) { ready = [:] } }
            } else {
                beats.set(measured, for: id)
            }
        }
        if let silence {
            let other = silences[id]
            // A whole file says more than a stream's two pieces.
            if other == nil || other!.v < silence.v || (other!.v == silence.v && silence.isWhole && !other!.isWhole) { silences.set(silence, for: id) }
        }
    }

    private static func service(_ id: String) -> String { String(id.prefix { $0 != ":" }) }

    /// Another pair to learn the offset from. True when it moved.
    private func compare(_ id: String, _ record: BeatsRecord, _ own: BeatsRecord?) -> Bool {
        guard let own, record.by != device, record.v == Measured.beatsVersion else { return false }
        let service = Self.service(id)
        // Enough to know: the rest would say the same.
        if (pairs[service]?.count ?? 0) >= 60, pairs[service]?[id] == nil { return false }
        pairs[service, default: [:]][id] = (record, own)
        let now = BeatOffsets.between(Array(pairs[service, default: [:]].values))
        guard now != offsets[service] ?? BeatOffsets() else { return false }
        offsets[service] = now
        ready = [:]
        return true
    }
}
