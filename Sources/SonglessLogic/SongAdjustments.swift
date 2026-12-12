import Foundation

// A song's own tempo and its own start and end. Port: windows/src/OpenMusic.Core/Playback/SongAdjustments.cs, the same
// rules, numbers and JSON; both are checked with the same cases (SongAdjustmentTests).

/// How fast a song plays, and whether its pitch stays (practising, rapping along) or goes with it (slowed, sped up).
public struct SongTempo: Codable, Sendable, Hashable {
    public static let range = 0.5...2.0
    /// What the slider and the buttons move by.
    public static let step = 0.05
    public static let normal = SongTempo()

    public let rate: Double
    public var keepPitch: Bool

    public init(rate: Double = 1, keepPitch: Bool = true) {
        self.rate = Self.clamped(rate)
        self.keepPitch = keepPitch
    }

    /// Within `range`, in hundredths; 1 for anything that isn't a number.
    public static func clamped(_ rate: Double) -> Double {
        guard rate.isFinite else { return 1 }
        return (min(range.upperBound, max(range.lowerBound, rate)) * 100).rounded() / 100
    }

    /// At 1x there is nothing to hear of it, whatever the pitch is set to.
    public var isNormal: Bool { rate == 1 }

    /// The next step up or down, on the grid of `step`.
    public func moved(_ steps: Int) -> SongTempo {
        SongTempo(rate: ((rate / Self.step).rounded() + Double(steps)) * Self.step, keepPitch: keepPitch)
    }

    private enum CodingKeys: String, CodingKey { case rate, keepPitch }

    public init(from decoder: any Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        self.init(rate: try c.decode(Double.self, forKey: .rate), keepPitch: try c.decodeIfPresent(Bool.self, forKey: .keepPitch) ?? true)
    }
}

/// Where a song starts and ends for the listener, in ms; either may be missing.
public struct SongTrim: Codable, Sendable, Hashable {
    public static let none = SongTrim()
    /// What has to be left between the two, seconds.
    public static let minLength: TimeInterval = 5

    public let startMs: Int?
    public let endMs: Int?

    public init(startMs: Int? = nil, endMs: Int? = nil) {
        self.startMs = startMs.flatMap { $0 > 0 ? $0 : nil }
        self.endMs = endMs.flatMap { $0 > 0 ? $0 : nil }
    }

    public init(start: TimeInterval?, end: TimeInterval?) {
        self.init(startMs: start.map { Int(($0 * 1000).rounded()) }, endMs: end.map { Int(($0 * 1000).rounded()) })
    }

    public init(from decoder: any Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        self.init(startMs: try c.decodeIfPresent(Int.self, forKey: .startMs), endMs: try c.decodeIfPresent(Int.self, forKey: .endMs))
    }

    private enum CodingKeys: String, CodingKey { case startMs, endMs }

    public var isEmpty: Bool { startMs == nil && endMs == nil }
    public var start: TimeInterval? { startMs.map { Double($0) / 1000 } }
    public var end: TimeInterval? { endMs.map { Double($0) / 1000 } }

    /// What of it holds for a song of `length` seconds (nil: not known yet): a start or an end at or past the song's end
    /// (another cut of it plays), and an end that leaves less than `minLength`, count as none.
    public func fitted(to length: TimeInterval?) -> SongTrim {
        var start = start, end = end
        if let s = start, let length, s > length - Self.minLength { start = nil }
        if let e = end, let length, e > length - 0.05 { end = nil }
        if let e = end, e - (start ?? 0) < Self.minLength - 0.001 { end = nil }
        return SongTrim(start: start, end: end)
    }

    /// The start moved to `seconds`, as far before the end (its own, else the song's) as `minLength` allows. 0: none.
    public func settingStart(_ seconds: TimeInterval, length: TimeInterval?) -> SongTrim {
        var start = max(0, seconds)
        if let last = end ?? length { start = max(0, min(start, last - Self.minLength)) }
        return SongTrim(start: start < 0.05 ? nil : start, end: end)
    }

    /// "Start here": from `seconds` on; an end that comes before there (or right after) goes.
    public func startingHere(_ seconds: TimeInterval, length: TimeInterval?) -> SongTrim {
        ((end ?? .infinity) < seconds + Self.minLength ? SongTrim(startMs: startMs) : self).settingStart(seconds, length: length)
    }

    /// "End here": up to `seconds`; a start that comes after there (or right before) goes.
    public func endingHere(_ seconds: TimeInterval, length: TimeInterval?) -> SongTrim {
        ((start ?? -.infinity) > seconds - Self.minLength ? SongTrim(endMs: endMs) : self).settingEnd(seconds, length: length)
    }

    /// The end moved to `seconds`, at least `minLength` after the start. At the song's end: none.
    public func settingEnd(_ seconds: TimeInterval, length: TimeInterval?) -> SongTrim {
        let end = max((start ?? 0) + Self.minLength, seconds)
        if let length, end >= length - 0.05 { return SongTrim(start: start, end: nil) }
        return SongTrim(start: start, end: end)
    }
}

/// What the engine does to one song: nothing (`none`) unless the listener asked for it.
public struct SongAdjustment: Sendable, Hashable {
    public static let none = SongAdjustment()

    public var tempo: SongTempo
    /// Where it begins when it's played from its start, and where it ends (fitted to its length with `SongTrim.fitted`
    /// once that is known).
    public var trim: SongTrim

    public init(tempo: SongTempo = .normal, trim: SongTrim = .none) {
        self.tempo = tempo
        self.trim = trim
    }
}

/// One small thing remembered per song (its tempo, its start and end), with the time of each change and of each removal
/// (unix ms), so that the hub's sync can join in: the newest change wins there, a removal included.
///
/// JSON: `{"version":1,"records":{"<song id>":{"at":ms,"data":{…}}},"removed":{"<song id>":ms}}`, the same on both apps.
public struct SongRecords<Value: Codable & Sendable & Equatable>: Codable, Sendable, Equatable {
    public struct Entry: Codable, Sendable, Equatable {
        public var at: Int64
        public var data: Value

        public init(at: Int64, data: Value) {
            self.at = at
            self.data = data
        }
    }

    /// So many songs are remembered; over that the ones changed longest ago go (not as removals).
    public static var cap: Int { 5000 }
    static var maxRemoved: Int { 2000 }

    public private(set) var records: [String: Entry] = [:]
    public private(set) var removed: [String: Int64] = [:]

    public init() {}

    public subscript(_ id: String) -> Value? { records[id]?.data }
    public var isEmpty: Bool { records.isEmpty }

    /// Sets or (nil) removes a song's value. Always later than what was known of the song, so a clock that is behind
    /// doesn't lose the change. False when it already says the same.
    @discardableResult
    public mutating func set(_ value: Value?, for id: String, now: Int64) -> Bool {
        let last = max(records[id]?.at ?? 0, removed[id] ?? 0)
        if let value {
            if records[id]?.data == value { return false }
            records[id] = Entry(at: max(now, last + 1), data: value)
            removed[id] = nil
            if records.count > Self.cap, let oldest = records.min(by: { $0.value.at < $1.value.at }) { records[oldest.key] = nil }
        } else {
            guard records.removeValue(forKey: id) != nil else { return false }
            removed[id] = max(now, last + 1)
            if removed.count > Self.maxRemoved, let oldest = removed.min(by: { $0.value < $1.value }) { removed[oldest.key] = nil }
        }
        return true
    }

    /// Takes over from `other` whatever it knows later about a song, a removal included. False when there was nothing.
    @discardableResult
    public mutating func merge(_ other: SongRecords) -> Bool {
        let before = self
        for (id, entry) in other.records where entry.at > max(records[id]?.at ?? 0, removed[id] ?? 0) {
            records[id] = entry
            removed[id] = nil
        }
        for (id, at) in other.removed where at > max(records[id]?.at ?? 0, removed[id] ?? 0) {
            records[id] = nil
            removed[id] = at
        }
        return self != before
    }

    /// Takes these as they are, with their times (the hub's collection settled which change counts); no value is a removal.
    /// False when no song's value changed.
    @discardableResult
    public mutating func take(_ changes: [String: (value: Value?, at: Int64)]) -> Bool {
        var changed = false
        for (id, change) in changes {
            changed = changed || records[id]?.data != change.value
            records[id] = change.value.map { Entry(at: change.at, data: $0) }
            removed[id] = change.value == nil ? change.at : nil
        }
        if records.count > Self.cap {
            for old in records.sorted(by: { $0.value.at < $1.value.at }).prefix(records.count - Self.cap) { records[old.key] = nil }
        }
        if removed.count > Self.maxRemoved {
            for old in removed.sorted(by: { $0.value < $1.value }).prefix(removed.count - Self.maxRemoved) { removed[old.key] = nil }
        }
        return changed
    }

    private enum CodingKeys: String, CodingKey { case version, records, removed }

    /// An entry, or nil when it can't be read (the others still load).
    private struct Lenient: Decodable {
        var entry: Entry?
        init(from decoder: any Decoder) throws { entry = try? Entry(from: decoder) }
    }

    public init(from decoder: any Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        let read = try c.decode([String: Lenient].self, forKey: .records).compactMapValues(\.entry)
        records = read
        removed = (try c.decodeIfPresent([String: Int64].self, forKey: .removed) ?? [:]).filter { read[$0.key] == nil }
    }

    public func encode(to encoder: any Encoder) throws {
        var c = encoder.container(keyedBy: CodingKeys.self)
        try c.encode(1, forKey: .version)
        try c.encode(records, forKey: .records)
        try c.encode(removed, forKey: .removed)
    }
}
