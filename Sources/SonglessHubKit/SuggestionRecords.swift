import Foundation

// What Songless suggests and what it shouldn't (collections `block`, `find` and `daily`, hub/PROTOCOL.md 7a). Records only;
// the rules are in SonglessLogic (SuggestionBlocks, Finds, DailyMix).
// Port: windows/src/OpenMusic.Core/Suggestions/SuggestionRecords.cs.

/// A song or artist that isn't suggested any more. Its id is `song:<song id>` or `artist:<the name, normalized>`.
public struct BlockRecord: Codable, Sendable, Hashable {
    /// The song, for the list in Settings and to know it on another service.
    public var track: HubTrack?
    /// The artist's name as written.
    public var name: String?
    /// Unix ms.
    public var at: Int64

    public init(track: HubTrack? = nil, name: String? = nil, at: Int64) {
        self.track = track
        self.name = name
        self.at = at
    }

    /// Whatever can't be read is left out: the id alone says what is blocked.
    public init(from decoder: any Decoder) throws {
        let container = try decoder.container(keyedBy: CodingKeys.self)
        track = try? container.decodeIfPresent(HubTrack.self, forKey: .track)
        name = try? container.decodeIfPresent(String.self, forKey: .name)
        at = container.sharedTime(forKey: .at) ?? 0
    }
}

/// A song Songless suggested and the listener heard to the end. Its id is the song's.
public struct FindRecord: Codable, Sendable, Hashable {
    /// What the listener made of it.
    public enum State: String, Codable, Sendable { case new, kept, gone }

    public var track: HubTrack
    /// When it was found, unix ms.
    public var at: Int64
    public var state: State

    public init(track: HubTrack, at: Int64, state: State = .new) {
        self.track = track
        self.at = at
        self.state = state
    }

    public init(from decoder: any Decoder) throws {
        let container = try decoder.container(keyedBy: CodingKeys.self)
        track = try container.decode(HubTrack.self, forKey: .track)
        at = container.sharedTime(forKey: .at) ?? 0
        // A state from a later version: decided somehow, so it doesn't come back as new.
        let raw = (try? container.decodeIfPresent(String.self, forKey: .state)) ?? nil
        state = raw.map { State(rawValue: $0) ?? .kept } ?? .new
    }
}

/// Your Mix of one day; its id is the day (`2026-03-14`). Whichever device makes it first, the others show the same.
public struct DailyMixRecord: Codable, Sendable, Hashable {
    public var tracks: [HubTrack]
    /// The ids (`<provider>:<trackId>`) of the songs in it that are new to the listener.
    public var fresh: [String]
    /// When it was made, unix ms.
    public var at: Int64

    public init(tracks: [HubTrack], fresh: [String], at: Int64) {
        self.tracks = tracks
        self.fresh = fresh
        self.at = at
    }

    public init(from decoder: any Decoder) throws {
        let container = try decoder.container(keyedBy: CodingKeys.self)
        tracks = try container.decode([HubTrack].self, forKey: .tracks)
        fresh = (try? container.decodeIfPresent([String].self, forKey: .fresh)) ?? []
        at = container.sharedTime(forKey: .at) ?? 0
    }
}

extension SharedSpec where Value == BlockRecord {
    public static var block: SharedSpec<BlockRecord> { SharedSpec("block", cap: 2000, whenFull: .refuse) }
}

extension SharedSpec where Value == FindRecord {
    public static var find: SharedSpec<FindRecord> { SharedSpec("find", cap: 500, isAutomatic: true) }
}

extension SharedSpec where Value == DailyMixRecord {
    /// A few days, so yesterday's songs stay out of today's.
    public static var daily: SharedSpec<DailyMixRecord> { SharedSpec("daily", cap: 4, isAutomatic: true, isInBackup: false) }
}
