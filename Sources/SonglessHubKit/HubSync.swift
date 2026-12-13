import Foundation

// Playing in sync (hub/PROTOCOL.md section 7c): several paired devices play the same song at the same time. The hub
// keeps what plays and when; every device loads the songs itself.

/// `HubSyncState.phase`.
public enum HubSyncPhase {
    /// It is to play: the devices get the song ready and say so. Then the hub names the moment.
    public static let cueing = "cueing"
    /// `positionMs` is heard at hub time `at`, which may still be ahead, and the song goes on from there.
    public static let playing = "playing"
    public static let paused = "paused"
}

/// `HubSyncMember.status`.
public enum HubSyncStatus {
    /// It gets the song ready.
    public static let loading = "loading"
    /// The song is there: it plays with the others, or will.
    public static let ready = "ready"
    /// It can't play this song and waits for the next one (`reason`).
    public static let cannot = "cannot"
    /// Not connected. It is back in when it returns within a few minutes.
    public static let away = "away"
}

/// `HubSyncMember.reason`. Unknown ones may appear.
public enum HubSyncReason {
    /// The device doesn't have the song's service, or isn't signed in there.
    public static let service = "service"
    /// The service's own app plays there (Spotify): it can't be timed.
    public static let notTimed = "notTimed"
    /// It only has another recording of the song, of another length.
    public static let otherVersion = "otherVersion"
    public static let failed = "failed"
}

public struct HubSyncMember: Codable, Sendable, Hashable, Identifiable {
    public var deviceId: String
    /// See `HubSyncStatus`.
    public var status: String
    public var reason: String?
    /// How much later than others its sound is heard, as set there: it plays that much ahead.
    public var delayMs: Int
    /// It is in a Private Session: no device of the group remembers the songs meanwhile.
    public var `private`: Bool?

    public var id: String { deviceId }

    public init(deviceId: String, status: String = HubSyncStatus.loading, reason: String? = nil, delayMs: Int = 0, private: Bool? = nil) {
        self.deviceId = deviceId
        self.status = status
        self.reason = reason
        self.delayMs = delayMs
        self.private = `private`
    }
}

/// What plays together, and when.
public struct HubSyncState: Codable, Sendable, Hashable {
    public var id: String
    /// One more with every state the hub sends: what is older than the last one read is dropped.
    public var seq: Int64
    /// One more with every cue: another song or place, play, pause.
    public var rev: Int64
    public var phase: String
    /// The song's place in the queue.
    public var index: Int
    public var positionMs: Int64
    /// Hub time at which `positionMs` is heard, while playing.
    public var at: Int64?
    /// `off`, `all` or `one`.
    public var `repeat`: String
    public var queueRev: Int64
    /// Only for members, and only when they don't have this `queueRev` yet.
    public var queue: [HubTrack]?
    /// The song at `index`.
    public var track: HubTrack?
    /// The member that fills the queue up (Autoplay).
    public var lead: String
    public var members: [HubSyncMember]

    public init(id: String, seq: Int64 = 0, rev: Int64 = 0, phase: String = HubSyncPhase.paused, index: Int = 0, positionMs: Int64 = 0, at: Int64? = nil,
                repeat: String = "off", queueRev: Int64 = 0, queue: [HubTrack]? = nil, track: HubTrack? = nil, lead: String = "", members: [HubSyncMember] = []) {
        self.id = id
        self.seq = seq
        self.rev = rev
        self.phase = phase
        self.index = index
        self.positionMs = positionMs
        self.at = at
        self.repeat = `repeat`
        self.queueRev = queueRev
        self.queue = queue
        self.track = track
        self.lead = lead
        self.members = members
    }
}

/// `sync.start`: this device begins with its queue. `sync.join` needs only `delayMs` and `private`.
public struct HubSyncStart: Codable, Sendable {
    public var queue: [HubTrack]
    public var index: Int
    public var positionMs: Int64
    public var isPlaying: Bool
    public var `repeat`: String?
    public var delayMs: Int
    /// See `HubSyncMember.private`.
    public var `private`: Bool?

    public init(queue: [HubTrack] = [], index: Int = 0, positionMs: Int64 = 0, isPlaying: Bool = false, repeat: String? = nil, delayMs: Int = 0,
                private: Bool? = nil) {
        self.queue = queue
        self.index = index
        self.positionMs = positionMs
        self.isPlaying = isPlaying
        self.repeat = `repeat`
        self.delayMs = delayMs
        self.private = `private`
    }
}

/// `sync.set`: another song or place, play or pause, for everyone. What isn't there stays.
public struct HubSyncSet: Codable, Sendable {
    /// Only when the group is still at this `rev`: the end of a song, which every device reaches. The first one counts;
    /// the others get `syncStale`.
    public var baseRev: Int64?
    public var queue: [HubTrack]?
    public var index: Int?
    public var positionMs: Int64?
    public var isPlaying: Bool?
    public var `repeat`: String?

    public init(baseRev: Int64? = nil, queue: [HubTrack]? = nil, index: Int? = nil, positionMs: Int64? = nil, isPlaying: Bool? = nil, repeat: String? = nil) {
        self.baseRev = baseRev
        self.queue = queue
        self.index = index
        self.positionMs = positionMs
        self.isPlaying = isPlaying
        self.repeat = `repeat`
    }
}

/// `sync.queue`: the queue around the song changed; it plays on.
public struct HubSyncQueue: Codable, Sendable {
    /// The queue this one was made from; another one now: `syncStale`.
    public var baseRev: Int64
    public var queue: [HubTrack]
    public var index: Int
    public var `repeat`: String?
}

/// `sync.report`: how this device gets on with `rev`.
public struct HubSyncReport: Codable, Sendable, Equatable {
    public var rev: Int64
    /// `loading`, `ready` or `cannot`.
    public var status: String
    public var reason: String?
    public var delayMs: Int
    /// See `HubSyncMember.private`.
    public var `private`: Bool?
}

private struct SyncChangedData: Decodable { var sync: HubSyncState? }

extension HubClient {
    /// The connected hub keeps devices in sync.
    public var hasSync: Bool { features.contains(HubFeature.sync) }

    public func syncStart(_ data: HubSyncStart) async throws -> HubSyncState { try await syncAnswer(HubMessageType.syncStart, data) }

    /// Plays along, or asks for the whole state again when this device does already.
    public func syncJoin(delayMs: Int, isPrivate: Bool = false) async throws -> HubSyncState {
        try await syncAnswer(HubMessageType.syncJoin, HubSyncStart(delayMs: delayMs, private: isPrivate ? true : nil))
    }

    private func syncAnswer(_ type: String, _ data: HubSyncStart) async throws -> HubSyncState {
        guard let state = try await request(type, data: data).data(as: SyncChangedData.self)?.sync else {
            throw HubError(HubErrorCode.internal, "empty answer to \(type)")
        }
        return state
    }

    public func syncLeave() async throws { _ = try await request(HubMessageType.syncLeave, data: nil as String?) }
    public func syncSet(_ data: HubSyncSet) async throws { _ = try await request(HubMessageType.syncSet, data: data) }
    public func syncQueue(_ data: HubSyncQueue) async throws { _ = try await request(HubMessageType.syncQueue, data: data) }
    public func syncReport(_ data: HubSyncReport) async throws { _ = try await request(HubMessageType.syncReport, data: data) }

    /// This device's time in ms on a clock that never jumps (the one AVPlayer starts on).
    public static var monotonicMs: Double { ProcessInfo.processInfo.systemUptime * 1000 }

    /// One ping for `SyncClock`: sent and answered (`monotonicMs`), and the hub's time in between.
    public func measureClock() async throws -> (sent: Double, serverTime: Double, received: Double) {
        let sent = Self.monotonicMs
        let reply = try await request(HubMessageType.ping, data: nil as String?)
        let received = Self.monotonicMs
        guard let pong = reply.data(as: PongData.self) else { throw HubError(HubErrorCode.internal, "empty pong") }
        return (sent, Double(pong.serverTime), received)
    }

    /// True when the message was about playing in sync.
    func dispatchSync(_ envelope: HubEnvelope) -> Bool {
        guard envelope.type == HubMessageType.syncChanged else { return false }
        sync = envelope.data(as: SyncChangedData.self)?.sync
        onSync?(sync)
        return true
    }
}
