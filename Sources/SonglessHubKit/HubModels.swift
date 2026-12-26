import Foundation

// The wire shapes of protocol version 1 (hub/PROTOCOL.md sections 6 and 7). Optional fields are left out when nil;
// unknown fields are ignored when reading.

public struct HubArtist: Codable, Sendable, Hashable {
    public var name: String
    public var id: String?

    public init(name: String, id: String? = nil) {
        self.name = name
        self.id = id
    }
}

public struct HubAlbum: Codable, Sendable, Hashable {
    public var title: String
    public var id: String?

    public init(title: String, id: String? = nil) {
        self.title = title
        self.id = id
    }
}

/// A song as the hub carries it: the provider's own id and what a device needs to show and play it.
public struct HubTrack: Codable, Sendable, Hashable {
    /// The provider's id (YouTube videoId, Spotify track id, SoundCloud id).
    public var id: String
    /// `youtubeMusic`, `spotify`, `soundcloud` (more may come).
    public var provider: String
    public var title: String
    public var artists: [HubArtist]
    public var album: HubAlbum?
    public var artworkUrl: String?
    public var durationMs: Int64?
    /// What the provider needs to play it (Spotify `uri`, YouTube `setVideoId`, …). At most 16 entries.
    public var extra: [String: String]?
    /// In a queue: what the entry is on the device that sent it, `playlist`, `pick` (Autoplay or Shuffle & Discover brought
    /// it) or `listener` (queued by hand). Nil: something else, or an older app.
    public var origin: String?

    public init(id: String, provider: String, title: String, artists: [HubArtist] = [], album: HubAlbum? = nil,
                artworkUrl: String? = nil, durationMs: Int64? = nil, extra: [String: String]? = nil, origin: String? = nil) {
        self.id = id
        self.provider = provider
        self.title = title
        self.artists = artists
        self.album = album
        self.artworkUrl = artworkUrl
        self.durationMs = durationMs
        self.extra = extra
        self.origin = origin
    }

    public init(from decoder: any Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        id = try c.decode(String.self, forKey: .id)
        provider = try c.decode(String.self, forKey: .provider)
        title = try c.decodeIfPresent(String.self, forKey: .title) ?? ""
        artists = try c.decodeIfPresent([HubArtist].self, forKey: .artists) ?? []
        album = try c.decodeIfPresent(HubAlbum.self, forKey: .album)
        artworkUrl = try c.decodeIfPresent(String.self, forKey: .artworkUrl)
        durationMs = try c.decodeIfPresent(Int64.self, forKey: .durationMs)
        extra = try c.decodeIfPresent([String: String].self, forKey: .extra)
        origin = try c.decodeIfPresent(String.self, forKey: .origin)
    }

    public var artistLine: String { artists.map(\.name).joined(separator: ", ") }
}

/// A window of a device's queue: `tracks[index]` is the current track.
public struct HubQueueSnapshot: Codable, Sendable, Hashable {
    public var tracks: [HubTrack]
    public var index: Int
    /// Length of the whole queue on the device when the window is cut.
    public var total: Int?
    /// The place of `tracks[0]` in the device's whole queue, for commands that name an entry.
    public var start: Int?

    public init(tracks: [HubTrack], index: Int, total: Int? = nil, start: Int? = nil) {
        self.tracks = tracks
        self.index = index
        self.total = total
        self.start = start
    }
}

/// What a device plays. Positions are anchored on the hub's clock.
public struct HubPlaybackState: Codable, Sendable, Hashable {
    public var track: HubTrack?
    /// Position at `positionAt`.
    public var positionMs: Int64
    /// Hub time at which `positionMs` was true.
    public var positionAt: Int64?
    public var isPlaying: Bool
    /// The device loads the song to play it as soon as it can (it doesn't say `isPlaying` until it sounds); false: it doesn't,
    /// it stands paused there. Nil: an older app, whose load the others guess (`RemotePlaying`).
    public var loading: Bool?
    /// How fast the position moves while playing (0.25…4), when the song plays at another tempo. Nil: 1.
    public var rate: Double?
    /// 0…1
    public var volume: Double?
    public var shuffle: Bool?
    /// `off`, `all` or `one`.
    public var `repeat`: String?
    public var queue: HubQueueSnapshot?
    /// Whether the track is liked there; nil when the device can't like it (or is an older app).
    public var liked: Bool?
    /// The device paused and offers its playback to the others (its screen was locked).
    public var offered: Bool?
    /// Hub time at which the listener last used this device for playback; a device that doesn't play takes over what was
    /// used last (`HubSessionFollow`). Nil: not to be taken over (a Private Session, an older app).
    public var playedAt: Int64?
    /// Set by the hub.
    public var updatedAt: Int64?

    public init(track: HubTrack?, positionMs: Int64, positionAt: Int64? = nil, isPlaying: Bool, loading: Bool? = nil, rate: Double? = nil, volume: Double? = nil,
                shuffle: Bool? = nil, repeat: String? = nil, queue: HubQueueSnapshot? = nil, liked: Bool? = nil,
                offered: Bool? = nil, playedAt: Int64? = nil, updatedAt: Int64? = nil) {
        self.track = track
        self.positionMs = positionMs
        self.positionAt = positionAt
        self.isPlaying = isPlaying
        self.loading = loading
        self.rate = rate
        self.volume = volume
        self.shuffle = shuffle
        self.repeat = `repeat`
        self.queue = queue
        self.liked = liked
        self.offered = offered
        self.playedAt = playedAt
        self.updatedAt = updatedAt
    }

    public init(from decoder: any Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        track = try c.decodeIfPresent(HubTrack.self, forKey: .track)
        positionMs = try c.decodeIfPresent(Int64.self, forKey: .positionMs) ?? 0
        positionAt = try c.decodeIfPresent(Int64.self, forKey: .positionAt)
        isPlaying = try c.decodeIfPresent(Bool.self, forKey: .isPlaying) ?? false
        loading = try c.decodeIfPresent(Bool.self, forKey: .loading)
        rate = try c.decodeIfPresent(Double.self, forKey: .rate)
        volume = try c.decodeIfPresent(Double.self, forKey: .volume)
        shuffle = try c.decodeIfPresent(Bool.self, forKey: .shuffle)
        `repeat` = try c.decodeIfPresent(String.self, forKey: .repeat)
        queue = try c.decodeIfPresent(HubQueueSnapshot.self, forKey: .queue)
        liked = try c.decodeIfPresent(Bool.self, forKey: .liked)
        offered = try c.decodeIfPresent(Bool.self, forKey: .offered)
        playedAt = try c.decodeIfPresent(Int64.self, forKey: .playedAt)
        updatedAt = try c.decodeIfPresent(Int64.self, forKey: .updatedAt)
    }

    /// Live position at hub time `hubNow`: moved on while playing, clamped to the duration.
    public func livePositionMs(at hubNow: Int64) -> Int64 {
        var position = positionMs
        if isPlaying, let at = positionAt {
            position += Self.moved(hubNow - at, rate: rate)
        }
        if let duration = track?.durationMs, duration > 0 { position = min(position, duration) }
        return max(0, position)
    }

    /// How far a song playing at `rate` gets in that many milliseconds.
    static func moved(_ milliseconds: Int64, rate: Double?) -> Int64 {
        let passed = max(0, milliseconds)
        return rate.map { Int64(Double(passed) * min(4, max(0.25, $0))) } ?? passed
    }
}

/// A paired device as the hub sees it.
public struct HubDeviceView: Codable, Sendable, Hashable, Identifiable {
    public var id: String
    public var name: String
    public var kind: String
    public var model: String?
    public var appVersion: String?
    public var online: Bool
    public var lastSeenAt: Int64
    public var pairedAt: Int64
    /// The announced commands (`HubCommandKind.announced`) the device runs, while it's online. Nil for a device or a hub
    /// that doesn't know them.
    public var commands: [String]?
    /// The device is connected only to sync (`HubAccess.library`); `online` stays false, so nobody offers it for playback.
    public var syncing: Bool?

    public init(id: String, name: String, kind: String, model: String? = nil, appVersion: String? = nil, online: Bool,
                lastSeenAt: Int64, pairedAt: Int64, commands: [String]? = nil, syncing: Bool? = nil) {
        self.id = id
        self.name = name
        self.kind = kind
        self.model = model
        self.appVersion = appVersion
        self.online = online
        self.lastSeenAt = lastSeenAt
        self.pairedAt = pairedAt
        self.commands = commands
        self.syncing = syncing
    }

    /// Whether the device runs `kind`: everyone runs the first seven, the others only when it said so.
    public func runs(_ kind: String) -> Bool {
        HubCommandKind.basic.contains(kind) || commands?.contains(kind) == true
    }

    public init(from decoder: any Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        id = try c.decode(String.self, forKey: .id)
        name = try c.decodeIfPresent(String.self, forKey: .name) ?? ""
        kind = try c.decodeIfPresent(String.self, forKey: .kind) ?? HubDeviceKind.other
        model = try c.decodeIfPresent(String.self, forKey: .model)
        appVersion = try c.decodeIfPresent(String.self, forKey: .appVersion)
        online = try c.decodeIfPresent(Bool.self, forKey: .online) ?? false
        lastSeenAt = try c.decodeIfPresent(Int64.self, forKey: .lastSeenAt) ?? 0
        pairedAt = try c.decodeIfPresent(Int64.self, forKey: .pairedAt) ?? 0
        commands = try c.decodeIfPresent([String].self, forKey: .commands)
        syncing = try c.decodeIfPresent(Bool.self, forKey: .syncing)
    }
}

/// This device as it introduces itself: `name` only when pairing (the hub ignores it in `hello`).
public struct HubDeviceInfo: Codable, Sendable, Hashable {
    public var name: String?
    public var kind: String?
    public var model: String?
    public var appVersion: String?
    /// In `hello`: the commands beyond the first seven this device runs.
    public var commands: [String]?
    /// Made once per installation (`HubSignIn.newInstallId`): signing in again reuses the device's entry on the hub instead
    /// of adding another.
    public var installId: String?

    public init(name: String? = nil, kind: String? = nil, model: String? = nil, appVersion: String? = nil,
                commands: [String]? = nil, installId: String? = nil) {
        self.name = name
        self.kind = kind
        self.model = model
        self.appVersion = appVersion
        self.commands = commands
        self.installId = installId
    }
}

public struct HubInfo: Codable, Sendable, Hashable {
    public var id: String
    public var name: String
    public var version: String

    public init(id: String, name: String, version: String) {
        self.id = id
        self.name = name
        self.version = version
    }

    public init(from decoder: any Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        id = try c.decodeIfPresent(String.self, forKey: .id) ?? ""
        name = try c.decodeIfPresent(String.self, forKey: .name) ?? ""
        version = try c.decodeIfPresent(String.self, forKey: .version) ?? ""
    }
}

/// Something one device asks another to do (section 8).
public struct HubCommand: Codable, Sendable, Hashable {
    public var kind: String
    public var positionMs: Int64?
    public var positionAt: Int64?
    public var volume: Double?
    public var track: HubTrack?
    public var queue: [HubTrack]?
    public var index: Int?
    public var play: Bool?
    public var transferId: String?
    /// `playTrack`: how fast the position moved on since `positionAt` (the hub adds it on transfers). Nil: 1.
    public var rate: Double?
    /// `setShuffle`
    public var shuffle: Bool?
    /// `setRepeat`: `off`, `all` or `one`.
    public var `repeat`: String?
    /// `like`: like the song, or take the like back.
    public var liked: Bool?
    /// `queueNext`, `queueAdd`: the songs, in order.
    public var tracks: [HubTrack]?

    public init(kind: String, positionMs: Int64? = nil, positionAt: Int64? = nil, volume: Double? = nil, track: HubTrack? = nil,
                queue: [HubTrack]? = nil, index: Int? = nil, play: Bool? = nil, transferId: String? = nil,
                shuffle: Bool? = nil, repeat: String? = nil, liked: Bool? = nil, tracks: [HubTrack]? = nil, rate: Double? = nil) {
        self.kind = kind
        self.positionMs = positionMs
        self.positionAt = positionAt
        self.volume = volume
        self.track = track
        self.queue = queue
        self.index = index
        self.play = play
        self.transferId = transferId
        self.shuffle = shuffle
        self.repeat = `repeat`
        self.liked = liked
        self.tracks = tracks
        self.rate = rate
    }

    public static let play = HubCommand(kind: HubCommandKind.play)
    public static let pause = HubCommand(kind: HubCommandKind.pause)
    public static let next = HubCommand(kind: HubCommandKind.next)
    public static let previous = HubCommand(kind: HubCommandKind.previous)
    public static func seek(_ positionMs: Int64) -> HubCommand { HubCommand(kind: HubCommandKind.seek, positionMs: max(0, positionMs)) }
    public static func setVolume(_ volume: Double) -> HubCommand { HubCommand(kind: HubCommandKind.setVolume, volume: min(1, max(0, volume))) }

    // For devices that announce them (`HubDeviceView.runs`).
    public static func setShuffle(_ on: Bool) -> HubCommand { HubCommand(kind: HubCommandKind.setShuffle, shuffle: on) }
    public static func setRepeat(_ mode: String) -> HubCommand { HubCommand(kind: HubCommandKind.setRepeat, repeat: mode) }
    public static func like(_ track: HubTrack, _ liked: Bool) -> HubCommand {
        HubCommand(kind: HubCommandKind.like, track: track, liked: liked)
    }
    /// At most 500 songs (the hub's limit); the first ones count.
    public static func queueNext(_ tracks: [HubTrack]) -> HubCommand {
        HubCommand(kind: HubCommandKind.queueNext, tracks: Array(tracks.prefix(HubProtocol.maxQueueTracks)))
    }
    public static func queueAdd(_ tracks: [HubTrack]) -> HubCommand {
        HubCommand(kind: HubCommandKind.queueAdd, tracks: Array(tracks.prefix(HubProtocol.maxQueueTracks)))
    }
    /// `index` is the entry's place in the device's whole queue, `track` the song seen there.
    public static func playIndex(_ index: Int, _ track: HubTrack) -> HubCommand {
        HubCommand(kind: HubCommandKind.playIndex, track: track, index: index)
    }
    public static func queueRemove(_ index: Int, _ track: HubTrack) -> HubCommand {
        HubCommand(kind: HubCommandKind.queueRemove, track: track, index: index)
    }
}

// MARK: - Message data, client to hub

struct HelloData: Encodable {
    var token: String
    var `protocol`: Int
    var device: HubDeviceInfo?
}

struct StatePublishData: Encodable {
    var state: HubPlaybackState
}

struct CommandSendData: Encodable {
    var target: String
    var command: HubCommand
    var commandId: String?
}

/// A target's answer to a command.
public struct HubCommandResult: Codable, Sendable, Hashable {
    public var commandId: String
    public var ok: Bool
    public var reason: String?
    public var message: String?

    public init(commandId: String = "", ok: Bool, reason: String? = nil, message: String? = nil) {
        self.commandId = commandId
        self.ok = ok
        self.reason = reason
        self.message = message
    }

    public static let success = HubCommandResult(ok: true)
    public static func failure(_ reason: String, _ message: String? = nil) -> HubCommandResult {
        HubCommandResult(ok: false, reason: reason, message: message.map { String($0.prefix(500)) })
    }
}

struct TransferData: Encodable {
    var from: String
    var to: String
    var positionMs: Int64?
    var play: Bool?
}

struct DeviceRenameData: Encodable {
    var deviceId: String
    var name: String
}

struct DeviceRemoveData: Encodable {
    var deviceId: String
}

// MARK: - Message data, hub to client

public struct HubDeviceStateEntry: Codable, Sendable, Hashable {
    public var deviceId: String
    public var state: HubPlaybackState?
}

public struct HubSnapshot: Codable, Sendable, Hashable {
    public var devices: [HubDeviceView]
    public var states: [HubDeviceStateEntry]
    public var activeDeviceId: String?

    public init(from decoder: any Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        devices = try c.decodeIfPresent([HubDeviceView].self, forKey: .devices) ?? []
        states = try c.decodeIfPresent([HubDeviceStateEntry].self, forKey: .states) ?? []
        activeDeviceId = try c.decodeIfPresent(String.self, forKey: .activeDeviceId)
    }
}

public struct HubWelcome: Decodable, Sendable, Hashable {
    public var `protocol`: Int
    public var deviceId: String
    public var hub: HubInfo
    public var serverTime: Int64
    public var heartbeatSeconds: Int
    public var presenceTimeoutSeconds: Int
    public var snapshot: HubSnapshot
    /// Older hubs send none.
    public var features: [String]?
    /// Where the hub answers away from home, such as its Tailscale address (`HubAddress.isTailnet`). Older hubs and hubs
    /// outside a tailnet send none.
    public var awayUrls: [String]?
    /// True when this connection came in through the hub's internet port.
    public var internet: Bool?
    /// What this connection may do (`HubAccess`). Nil: everything.
    public var access: String?
    /// Where the hub answers at home; only told through the internet port.
    public var home: HubHomeAddress?
    /// The hub's https address on the internet, with a certificate the system trusts. Never one of `awayUrls`: older apps
    /// would pin it and take it for the own network. Nil when it has none (any more).
    public var internetUrl: String?
}

/// The hub's address at home. It counts only with https and the certificate's pin (`trusted`): without them this device
/// would hand its token to whatever has that private address in somebody else's network.
public struct HubHomeAddress: Codable, Sendable, Hashable {
    public var url: String?
    public var fingerprint: String?

    var trusted: (url: URL, pin: String)? {
        guard let pin = fingerprint, !pin.isEmpty, let url = HubAddress.https(url) else { return nil }
        return (url, pin)
    }
}

// MARK: Library (section 7a)

/// Any JSON value: a library record's `data`, which only the app reads.
public enum HubJSON: Codable, Sendable, Hashable {
    case null
    case bool(Bool)
    case number(Double)
    case string(String)
    case array([HubJSON])
    case object([String: HubJSON])

    public init(from decoder: any Decoder) throws {
        let container = try decoder.singleValueContainer()
        if container.decodeNil() { self = .null }
        else if let value = try? container.decode(Bool.self) { self = .bool(value) }
        else if let value = try? container.decode(Double.self) { self = .number(value) }
        else if let value = try? container.decode(String.self) { self = .string(value) }
        else if let value = try? container.decode([HubJSON].self) { self = .array(value) }
        else { self = .object(try container.decode([String: HubJSON].self)) }
    }

    public func encode(to encoder: any Encoder) throws {
        var container = encoder.singleValueContainer()
        switch self {
        case .null: try container.encodeNil()
        case .bool(let value): try container.encode(value)
        case .number(let value): try container.encode(value)
        case .string(let value): try container.encode(value)
        case .array(let value): try container.encode(value)
        case .object(let value): try container.encode(value)
        }
    }

    /// Any Encodable as JSON.
    public static func from<T: Encodable>(_ value: T) throws -> HubJSON {
        try JSONDecoder().decode(HubJSON.self, from: JSONEncoder().encode(value))
    }

    /// The JSON read as `T`.
    public func decode<T: Decodable>(_ type: T.Type) throws -> T {
        try JSONDecoder().decode(type, from: JSONEncoder().encode(self))
    }
}

public struct HubLibraryRecord: Codable, Sendable, Hashable {
    public var collection: String
    public var id: String
    /// Unix ms.
    public var updatedAt: Int64
    public var deleted: Bool?
    public var data: HubJSON?
    /// Set by the hub.
    public var revision: Int64?
    public var deviceId: String?

    public init(collection: String, id: String, updatedAt: Int64, deleted: Bool = false, data: HubJSON?) {
        self.collection = collection
        self.id = id
        self.updatedAt = updatedAt
        self.deleted = deleted ? true : nil
        self.data = deleted ? nil : data
    }

    public var isDeleted: Bool { deleted == true }
}

public struct HubLibraryPage: Decodable, Sendable {
    public var records: [HubLibraryRecord]
    public var revision: Int64
    public var more: Bool?
    /// This library's id: another one than before means it was started again, also when the new one's revisions have passed
    /// the old ones. Nil from a hub from before.
    public var library: String?
}

public struct HubLibraryPutResult: Decodable, Sendable {
    public var revision: Int64
    public var applied: Int
}

struct LibrarySyncData: Encodable {
    var since: Int64
    var limit: Int?
    /// About how many bytes the page may have, less than usual, for a slow line. One record alone may be bigger.
    var maxBytes: Int?
}

struct LibraryPutData: Encodable {
    var records: [HubLibraryRecord]
}

extension HubLibraryRecord {
    /// How many records from `start` on go into one put of at most `limit` records and about `bytes`; at least one.
    public static func count(in records: [HubLibraryRecord], from start: Int, limit: Int, bytes: Int) -> Int {
        var size = 0, count = 0
        let encoder = JSONEncoder()
        for record in records[start...].prefix(limit) {
            size += ((try? encoder.encode(record).count) ?? 0) + 1
            if count > 0, size > bytes { break }
            count += 1
        }
        return count
    }
}

public struct HubLibraryChanged: Decodable, Sendable {
    public var records: [HubLibraryRecord]
    public var revision: Int64
}

/// The next message is a large one, of about so many bytes.
struct LibraryComingData: Decodable {
    var bytes: Int
}

struct ErrorData: Codable {
    var code: String
    var message: String?
    var reason: String?
    var retryAfterMs: Int64?
}

struct PongData: Decodable {
    var serverTime: Int64
}

struct DeviceUpdatedData: Decodable {
    var device: HubDeviceView
}

struct DeviceIDData: Decodable {
    var deviceId: String?
}

struct StateChangedData: Decodable {
    var deviceId: String
    var state: HubPlaybackState?
}

/// A command another device sent to this one.
public struct HubIncomingCommand: Codable, Sendable, Hashable {
    public var commandId: String
    /// The device that sent it.
    public var from: String
    public var command: HubCommand
    /// Hub time after which the hub ignores the result.
    public var expiresAt: Int64

    public init(commandId: String, from: String, command: HubCommand, expiresAt: Int64) {
        self.commandId = commandId
        self.from = from
        self.command = command
        self.expiresAt = expiresAt
    }
}

struct CommandAckData: Decodable {
    var commandId: String?
}

/// The answer to a transfer.
public struct HubTransferResult: Decodable, Sendable, Hashable {
    public var transferId: String
    public var from: String
    public var to: String
    public var positionMs: Int64
    /// False only when the source was playing and its pause failed.
    public var sourcePaused: Bool
}

/// A one-time code for another device, from `pairing.create`.
public struct HubPairingCodeData: Decodable, Sendable, Hashable {
    public var code: String
    /// Hub time.
    public var expiresAt: Int64
    /// The `songless://pair?…` link (for a QR code).
    public var uri: String?
    public var fingerprint: String?
    public var hubUrl: String?
}

struct RevokedData: Decodable {
    var reason: String?
}

// MARK: - HTTP bodies

/// `GET /v1/info`.
public struct HubInfoResponse: Decodable, Sendable, Hashable {
    public var id: String
    public var name: String
    public var version: String
    public var protocols: [Int]
    /// The hub terminates TLS itself (false behind a proxy).
    public var tls: Bool
    /// The pin of the hub's own certificate.
    public var fingerprint: String?
    /// Whether the hub has an account to sign in with. Nil: a hub from before accounts.
    public var signIn: Bool?

    enum CodingKeys: String, CodingKey { case id, name, version, protocols, tls, fingerprint, signIn }

    public init(from decoder: any Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        id = try c.decodeIfPresent(String.self, forKey: .id) ?? ""
        name = try c.decodeIfPresent(String.self, forKey: .name) ?? ""
        version = try c.decodeIfPresent(String.self, forKey: .version) ?? ""
        protocols = try c.decodeIfPresent([Int].self, forKey: .protocols) ?? [HubProtocol.version]
        tls = try c.decodeIfPresent(Bool.self, forKey: .tls) ?? false
        fingerprint = try c.decodeIfPresent(String.self, forKey: .fingerprint)
        signIn = try c.decodeIfPresent(Bool.self, forKey: .signIn)
    }
}

/// `POST /v1/login`.
struct LoginRequest: Encodable, CustomStringConvertible, CustomDebugStringConvertible, CustomReflectable {
    var name: String
    var password: String
    var device: HubDeviceInfo

    // Neither one: a password also ends up in the name field.
    var description: String { "LoginRequest(<redacted>)" }
    var debugDescription: String { description }
    var customMirror: Mirror { Mirror(self, children: []) }
}

/// What the hub answers to a right password. The fields after `hub` are as in `HubWelcome`.
public struct HubLoginResponse: Decodable, Sendable, Hashable, CustomStringConvertible {
    public var deviceId: String
    public var token: String
    public var hub: HubInfo
    public var internet: Bool?
    public var access: String?
    public var home: HubHomeAddress?
    public var awayUrls: [String]?
    public var internetUrl: String?

    public var description: String { "HubLoginResponse(device \(deviceId), token <redacted>)" }
}

struct PairRequest: Encodable {
    var code: String
    var device: HubDeviceInfo
}

struct PairResponse: Decodable {
    var deviceId: String
    var token: String
    var hub: HubInfo
}

struct HTTPErrorBody: Decodable {
    var error: ErrorData
}
