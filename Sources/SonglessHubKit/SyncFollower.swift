import Foundation

/// The player of a device that plays in sync. Times in ms.
@MainActor
public protocol SyncPlaying: AnyObject {
    /// Takes the queue and gets the song at `index` ready at `positionMs`, silent. Then it calls `SyncFollower.loaded`
    /// or `failed`. `plays`: it will play once everybody is ready (for what the player shows).
    func load(_ queue: [HubTrack], index: Int, positionMs: Double, plays: Bool, repeat: String)
    /// Other songs around the one that is loaded, which stays as it is.
    func setQueue(_ queue: [HubTrack], index: Int, repeat: String)
    /// The loaded song silent at another place. Then as after `load`.
    func cue(positionMs: Double, plays: Bool)
    /// `positionMs`, where it was cued, is to be heard in `inMs`.
    func start(positionMs: Double, inMs: Double)
    /// Where the song is right now; nil while nothing is heard (it loads, it ran dry).
    var positionMs: Double? { get }
    /// Plays a little faster or slower; 1 is normal.
    func bend(_ rate: Double)
    /// Hops ahead in the song (below 0: back) while it plays. Only for a player that can't bend.
    func nudge(_ ms: Double)
    /// The group is left or over: the player is the device's own again. `pause`: the others play on.
    func left(pause: Bool)
}

/// What a device tells the hub. Nothing comes back here: `sync.changed` does.
@MainActor
public protocol SyncLinking: AnyObject {
    func set(_ data: HubSyncSet)
    func setQueue(_ data: HubSyncQueue)
    func report(_ data: HubSyncReport)
    func leave()
}

/// One device that plays in sync: follows the hub's timeline, says when its song is ready, starts it at the agreed
/// moment, keeps it there, and passes on what is done on this device. Knows no player and no network, so the tests run
/// several of them with a clock of their own. The same as SyncFollower.cs.
@MainActor
public final class SyncFollower {
    /// After a start or a correction the position says little for a moment.
    private static let settleMs = 1_000.0
    /// A start this late is made at once; what is missing is caught up.
    private static let lateMs = 60.0
    private static let firstLiveLeadMs = 700.0
    private static let maxLiveLeadMs = 6_000.0
    private static let readings = 5

    private let deviceId: String
    private unowned let player: any SyncPlaying
    private unowned let link: any SyncLinking
    private let localNow: () -> Double
    private let limits: SyncLimits
    public var clock = SyncClock()

    private var queue: [HubTrack] = []
    private var appliedQueue: Int64 = 0
    private var rev: Int64 = -1
    private var loadedKey: String?
    /// Where the song stands, silent. nil: somewhere else by now, it has to be cued anew.
    private var cuedAt: Double?
    /// The player waits there for the group's moment, and shows that.
    private var cuedToPlay = false
    private var ready = false
    private var failure: String?
    private var started = false
    private var rate = 1.0
    private var quietUntil = 0.0
    private var drifts: [Double] = []
    /// Coming in while the others play: the hub time at which the cued place is due.
    private var liveAt: Double?
    private var liveLead = firstLiveLeadMs

    public private(set) var room: HubSyncState?
    /// This device plays along.
    public private(set) var isActive = false
    public private(set) var delayMs = 0
    /// This device is in a Private Session.
    public private(set) var isPrivateHere = false
    /// How far off this device was at last (for the log).
    public private(set) var lastDriftMs: Double?
    /// An order of this device is on its way: what the hub said last is over.
    public private(set) var isAsking = false

    public init(deviceId: String, player: any SyncPlaying, link: any SyncLinking, limits: SyncLimits = SyncLimits(), localNow: @escaping () -> Double) {
        self.deviceId = deviceId
        self.player = player
        self.link = link
        self.limits = limits
        self.localNow = localNow
    }

    /// The group plays, or is about to.
    public var plays: Bool { isActive && room.map { $0.phase != HubSyncPhase.paused } == true }
    /// One of the devices is in a Private Session: none of them remembers the songs.
    public var isPrivate: Bool { isActive && (isPrivateHere || room?.members.contains { $0.private == true } == true) }
    /// The song is being made ready for the group's moment.
    public var isCueing: Bool { plays && !started }
    /// This device fills the queue up for everybody (Autoplay).
    public var isLead: Bool { isActive && room?.lead == deviceId }

    private var hubNow: Double { clock.hubNow(localNow()) }
    private static func key(_ track: HubTrack) -> String { track.provider + ":" + track.id }

    /// When the group's position is due in this device's player: earlier by its speaker's delay.
    private func due(_ hubTime: Double) -> Double { hubTime - Double(delayMs) }

    /// Where the group is now.
    public var groupPositionMs: Double {
        guard let room else { return 0 }
        let position = Double(room.positionMs)
        guard room.phase == HubSyncPhase.playing, let at = room.at else { return position }
        return max(position, position + hubNow - Double(at))
    }

    // MARK: The group

    /// This device starts a group with what it plays, or joins one: `room` is the hub's answer. `own`: it started it, so
    /// its player has the song already.
    public func begin(_ answer: HubSyncState, delayMs: Int, own: [HubTrack]? = nil) {
        // Told of already, before the answer got here.
        let latest = room.flatMap { $0.id == answer.id && $0.seq > answer.seq ? $0 : nil }
        reset()
        room = nil
        isActive = true
        self.delayMs = delayMs
        if let own {
            queue = own
            appliedQueue = answer.queueRev
            // Played until now: it has to be cued.
            loadedKey = own.indices.contains(answer.index) ? Self.key(own[answer.index]) : nil
            ready = true
            cuedAt = nil
        }
        apply(answer)
        if let latest { apply(latest) }
    }

    private func reset() {
        queue = []
        appliedQueue = 0
        rev = -1
        loadedKey = nil
        cuedAt = nil
        ready = false
        failure = nil
        started = false
        liveAt = nil
        liveLead = Self.firstLiveLeadMs
        isAsking = false
        settled()
        rate = 1
    }

    private func settled() {
        drifts = []
        quietUntil = localNow() + Self.settleMs
    }

    /// The hub's latest (`sync.changed`).
    public func apply(_ latest: HubSyncState?) {
        let before = room
        // Overtaken by what came after it.
        if let latest, let before, before.id == latest.id, latest.seq < before.seq { return }
        room = latest
        guard isActive else { return }
        guard let latest, latest.members.contains(where: { $0.deviceId == deviceId }) else { return end(pause: false) }
        if let songs = latest.queue { queue = songs }
        guard queue.indices.contains(latest.index) else { return }
        let plays = latest.phase != HubSyncPhase.paused
        let position = Double(latest.positionMs)
        if latest.rev != rev {
            rev = latest.rev
            isAsking = false
            started = false
            liveAt = nil
            liveLead = Self.firstLiveLeadMs
            stopBending()
            let key = Self.key(queue[latest.index])
            if loadedKey == key, failure == nil {
                if latest.queueRev != appliedQueue { player.setQueue(queue, index: latest.index, repeat: latest.repeat) }
                // Also when the group paused while it got ready: the player doesn't wait for anything any more.
                if cuedAt != position || (cuedToPlay && !plays) { cue(position, plays: plays) } else if ready { report() }
            } else {
                take(key, position, plays: plays)
                player.load(queue, index: latest.index, positionMs: position, plays: plays, repeat: latest.repeat)
            }
        } else {
            if latest.queueRev != appliedQueue || (before != nil && before?.repeat != latest.repeat) {
                player.setQueue(queue, index: latest.index, repeat: latest.repeat)
            }
            // The hub lost sight of this device for a moment, or its word was lost.
            if ready || failure != nil, latest.members.contains(where: { $0.deviceId == deviceId && $0.status == HubSyncStatus.loading }) { report() }
        }
        appliedQueue = latest.queueRev
        startIfDue()
    }

    /// Another song is on its way into the player.
    private func take(_ key: String, _ position: Double, plays: Bool) {
        loadedKey = key
        ready = false
        failure = nil
        cuedAt = position
        cuedToPlay = plays
    }

    private func cue(_ position: Double, plays: Bool) {
        ready = false
        cuedAt = position
        cuedToPlay = plays
        player.cue(positionMs: position, plays: plays)
    }

    /// The song is ready where it was asked for.
    public func loaded() {
        guard isActive, room != nil else { return }
        ready = true
        failure = nil
        report()
        startIfDue()
    }

    /// The song can't play here: the others play it, this device waits for the next one (`HubSyncReason`).
    public func failed(_ reason: String) {
        guard isActive else { return }
        ready = false
        failure = reason
        started = false
        liveAt = nil
        cuedAt = nil
        report()
    }

    private func report() {
        link.report(HubSyncReport(rev: rev, status: failure != nil ? HubSyncStatus.cannot : ready || started ? HubSyncStatus.ready : HubSyncStatus.loading,
                                  reason: failure, delayMs: delayMs, private: isPrivateHere ? true : nil))
    }

    private func startIfDue() {
        guard !started, ready, !isAsking, let room, room.phase == HubSyncPhase.playing, let at = room.at else { return }
        let left = due(liveAt ?? Double(at)) - hubNow
        if left >= -Self.lateMs, let cuedAt {
            started = true
            cuedToPlay = true
            player.start(positionMs: cuedAt, inMs: max(0, left))
            // It moves on from there: the same place again is another cue.
            self.cuedAt = nil
            quietUntil = localNow() + max(0, left) + Self.settleMs
            drifts = []
            return
        }
        // The others are further on already: in where they are in a moment.
        if liveAt != nil { liveLead = min(liveLead * 2, Self.maxLiveLeadMs) }
        goLive(room, at)
    }

    private func goLive(_ room: HubSyncState, _ at: Int64) {
        let moment = hubNow + liveLead
        liveAt = moment
        let position = Double(room.positionMs) + moment - Double(at)
        // So close to the end it waits for the next song.
        if let length = room.track?.durationMs, length > 0, position > Double(length) - 500 { return }
        cue(position, plays: true)
    }

    // MARK: Staying together

    /// Several times a second: how far off this device is, and what it does about it.
    public func tick() {
        guard isActive, started, let room, room.phase == HubSyncPhase.playing, let at = room.at else { return }
        guard let position = player.positionMs else {
            // It ran dry: nothing it said before counts.
            return settled()
        }
        guard localNow() >= quietUntil else { return }
        drifts.append(Double(room.positionMs) + hubNow - due(Double(at)) - position)
        guard drifts.count >= Self.readings else { return }
        if drifts.count > Self.readings { drifts.removeFirst() }
        let drift = drifts.sorted()[Self.readings / 2]
        lastDriftMs = drift
        switch SyncCorrector.decide(driftMs: drift, rate: rate, limits: limits) {
        case .none:
            break
        case .bend(let to):
            rate = to
            player.bend(to)
            settled()
        case .endBend:
            stopBending()
            settled()
        case .nudge:
            player.nudge(drift)
            settled()
        case .jump:
            stopBending()
            started = false
            liveLead = Self.firstLiveLeadMs
            goLive(room, at)
        }
    }

    private func stopBending() {
        guard rate != 1 else { return }
        rate = 1
        player.bend(1)
    }

    // MARK: What is done on this device

    /// The player went to another song (or to the start of this one) by itself or by the listener's hand, and loads it
    /// silently: the others follow. Afterwards as with `SyncPlaying.load`. `atEnd`: because the last one ended; every
    /// device comes to that, the first one counts. Except when the sleep timer stops there (`plays` false): that counts
    /// also after another device went on to this very song.
    public func localStarted(_ songs: [HubTrack], index: Int, positionMs: Double, plays: Bool, repeat: String, atEnd: Bool) {
        guard isActive, songs.indices.contains(index) else { return }
        stopBending()
        let changed = !Self.sameSongs(songs, queue)
        let position = positionMs.rounded()
        take(Self.key(songs[index]), position, plays: plays)
        started = false
        liveAt = nil
        ask(HubSyncSet(baseRev: atEnd && plays ? rev : nil, queue: changed ? songs : nil, index: index, positionMs: Int64(position), isPlaying: plays, repeat: `repeat`))
        if changed { queue = songs }
    }

    private func ask(_ data: HubSyncSet) {
        isAsking = true
        link.set(data)
    }

    /// The queue is over, and nothing follows: everybody stops, at its start again. `sleeps`: the sleep timer stops there,
    /// also when another device went on meanwhile.
    public func localEnded(sleeps: Bool = false) {
        guard isActive, !queue.isEmpty else { return }
        started = false
        cuedAt = nil
        ask(HubSyncSet(baseRev: sleeps ? nil : rev, index: 0, positionMs: 0, isPlaying: false))
    }

    /// Paused on this device: everybody pauses where the group is.
    public func localPaused() {
        guard plays else { return }
        let position = Int64(groupPositionMs.rounded())
        started = false
        cuedAt = nil
        ask(HubSyncSet(positionMs: position, isPlaying: false))
    }

    /// Play on this device: everybody plays. When they do already (this device was stopped by a call, an unplugged
    /// speaker), it comes back in.
    public func localResumed() {
        guard isActive, let room else { return }
        if room.phase == HubSyncPhase.paused { return ask(HubSyncSet(isPlaying: true)) }
        if failure != nil || loadedKey == nil {
            guard queue.indices.contains(room.index) else { return }
            take(Self.key(queue[room.index]), Double(room.positionMs), plays: true)
            player.load(queue, index: room.index, positionMs: Double(room.positionMs), plays: true, repeat: room.repeat)
            return
        }
        started = false
        liveAt = nil
        startIfDue()
    }

    public func localSeeked(_ positionMs: Double) {
        guard isActive else { return }
        started = false
        cuedAt = nil
        ask(HubSyncSet(positionMs: Int64(max(0, positionMs).rounded())))
    }

    /// Songs were added, moved or taken out around the one that plays.
    public func localQueue(_ songs: [HubTrack], index: Int, repeat: String) {
        guard isActive, let room, songs.indices.contains(index), !Self.sameSongs(songs, queue) || `repeat` != room.repeat else { return }
        link.setQueue(HubSyncQueue(baseRev: room.queueRev, queue: songs, index: index, repeat: `repeat`))
        queue = songs
    }

    /// The group was further on than this device's last order (`syncStale`): the whole state, asked for again
    /// (`sync.join`), comes over what this device did.
    public func refused(_ room: HubSyncState) {
        isAsking = false
        appliedQueue = -1
        apply(room)
    }

    /// The delay of this device's speaker changed: the others hear nothing of it.
    public func setDelay(_ ms: Int) {
        guard delayMs != ms else { return }
        delayMs = ms
        guard isActive else { return }
        report()
        // Not bit by bit while the slider moves: the next tick after it rests sees how far off it is.
        settled()
    }

    /// A Private Session began or ended on this device: the others follow it.
    public func setPrivate(_ isPrivate: Bool) {
        guard isPrivateHere != isPrivate else { return }
        isPrivateHere = isPrivate
        if isActive { report() }
    }

    public func leave() {
        guard isActive else { return }
        link.leave()
        end(pause: (room?.members.count ?? 0) > 1)
    }

    /// The group is over without this device's doing (the hub started anew).
    public func lost() { end(pause: false) }

    private func end(pause: Bool) {
        guard isActive else { return }
        stopBending()
        isActive = false
        reset()
        player.left(pause: pause)
    }

    private static func sameSongs(_ a: [HubTrack], _ b: [HubTrack]) -> Bool {
        a.count == b.count && zip(a, b).allSatisfy { $0.id == $1.id && $0.provider == $1.provider }
    }
}
