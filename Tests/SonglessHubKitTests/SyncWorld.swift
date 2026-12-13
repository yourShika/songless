import Foundation
@testable import SonglessHubKit

// A hub and its devices in a time of their own: messages take as long as they take, clocks run wrong, players start
// late. Everything random comes from one seed, so a run repeats. As hub/tests/Songless.Hub.Tests/Support/SyncWorld.cs;
// `SyncRoomModel` is the hub's side (hub/src/Songless.Hub/Engine/SyncRoom.cs) as far as these tests need it.

struct SeededRandom: RandomNumberGenerator {
    var state: UInt64
    mutating func next() -> UInt64 {
        state &+= 0x9E37_79B9_7F4A_7C15
        var z = state
        z = (z ^ (z >> 30)) &* 0xBF58_476D_1CE4_E5B9
        z = (z ^ (z >> 27)) &* 0x94D0_49BB_1331_11EB
        return z ^ (z >> 31)
    }
}

@MainActor
final class SyncWorld {
    private struct Due {
        var at: Double
        var order: Int
        var action: @MainActor () -> Void
    }

    private var due: [Due] = []
    private var count = 0
    private var random: SeededRandom
    private(set) var now = 1_000.0
    private(set) var devices: [SyncDevice] = []
    private(set) var room: SyncRoomModel!
    private var hubStep = 0.0
    var hubTime: Int64 { Int64(1_765_000_000_000 + now + hubStep) }

    init(seed: UInt64 = 7) {
        random = SeededRandom(state: seed)
        room = SyncRoomModel(world: self)
        every(1_000) { [unowned self] in self.room.sweep() }
    }

    func add(_ device: SyncDevice) { devices.append(device) }
    func stepHubClock(_ ms: Double) { hubStep += ms }
    func chance() -> Double { Double.random(in: 0..<1, using: &random) }
    func pick(_ range: Range<Int>) -> Int { Int.random(in: range, using: &random) }

    func after(_ ms: Double, _ action: @escaping @MainActor () -> Void) {
        count += 1
        let item = Due(at: now + max(0, ms), order: count, action: action)
        // Kept in order, the next one at the end.
        var low = 0, high = due.count
        while low < high {
            let middle = (low + high) / 2
            if (due[middle].at, due[middle].order) > (item.at, item.order) { low = middle + 1 } else { high = middle }
        }
        due.insert(item, at: low)
    }

    func every(_ ms: Double, _ action: @escaping @MainActor () -> Void) {
        after(ms) { [unowned self] in
            action()
            self.every(ms, action)
        }
    }

    func run(_ ms: Double) {
        let until = now + ms
        while let next = due.last, next.at <= until {
            due.removeLast()
            now = next.at
            next.action()
        }
        now = until
    }

    /// How far the ears of the devices that play are apart right now.
    func spread() -> Double {
        let heard = devices.compactMap(\.heard)
        return heard.count < 2 ? 0 : heard.max()! - heard.min()!
    }

    /// The most they are apart for a while, looked at 20 times a second.
    func worst(_ ms: Double) -> Double {
        var worst = 0.0
        for _ in 0..<Int(ms / 50) {
            run(50)
            worst = max(worst, spread())
        }
        return worst
    }
}

@MainActor
final class SyncRoomModel {
    struct Stale: Error {}

    private unowned let world: SyncWorld
    private var members: [HubSyncMember] = []
    private var known: [String: Int64] = [:]
    private var away: Set<String> = []
    private var queue: [HubTrack] = []
    private var queueRev: Int64 = 0
    private var rev: Int64 = 0
    private var seq: Int64 = 0
    private var phase = HubSyncPhase.paused
    private var index = 0
    private var position: Int64 = 0
    private var at: Int64?
    private var mode = "off"
    private var lead = ""
    private var firstReady: Int64?

    var isOpen: Bool { !members.isEmpty }

    init(world: SyncWorld) { self.world = world }

    func state(for device: String, withQueue: Bool = false) -> HubSyncState? {
        guard isOpen else { return nil }
        let member = members.contains { $0.deviceId == device }
        let sends = member && (withQueue || known[device] != queueRev)
        if member { known[device] = queueRev }
        seq += 1
        return HubSyncState(id: "room", seq: seq, rev: rev, phase: phase, index: index, positionMs: position, at: at, repeat: mode, queueRev: queueRev,
                            queue: sends ? queue : nil, track: queue.indices.contains(index) ? queue[index] : nil, lead: lead, members: members)
    }

    private func tell(except: String? = nil) {
        for device in world.devices where device.online && device.id != except { device.receive(state(for: device.id)) }
    }

    func start(_ device: String, _ data: HubSyncStart) -> HubSyncState {
        queue = data.queue
        queueRev += 1
        lead = device
        members = [HubSyncMember(deviceId: device, delayMs: data.delayMs, private: data.private)]
        cue(data.index, data.positionMs, data.isPlaying)
        tell(except: device)
        return state(for: device, withQueue: true)!
    }

    func join(_ device: String, delayMs: Int) -> HubSyncState {
        if let i = members.firstIndex(where: { $0.deviceId == device }) {
            members[i].delayMs = delayMs
        } else {
            members.append(HubSyncMember(deviceId: device, delayMs: delayMs))
        }
        tell(except: device)
        return state(for: device, withQueue: true)!
    }

    func leave(_ device: String) {
        members.removeAll { $0.deviceId == device }
        settle()
        tell()
    }

    func set(_ device: String, _ data: HubSyncSet) throws {
        if let expected = data.baseRev, expected != rev { throw Stale() }
        let next = data.index ?? index
        let place = data.positionMs ?? (next == index && data.queue == nil ? max(0, live) : 0)
        if let songs = data.queue {
            queue = songs
            queueRev += 1
            known[device] = queueRev
        }
        mode = data.repeat ?? mode
        cue(next, place, data.isPlaying ?? (phase != HubSyncPhase.paused))
        tell()
    }

    func setQueue(_ device: String, _ data: HubSyncQueue) throws {
        guard data.baseRev == queueRev, data.queue[data.index].id == queue[index].id else { throw Stale() }
        mode = data.repeat ?? mode
        queue = data.queue
        queueRev += 1
        index = data.index
        known[device] = queueRev
        tell()
    }

    func report(_ device: String, _ data: HubSyncReport) {
        guard let i = members.firstIndex(where: { $0.deviceId == device }) else { return }
        let before = members[i]
        members[i].delayMs = data.delayMs
        members[i].private = data.private
        var changed = false
        if data.rev == rev, !away.contains(device) {
            members[i].status = data.status
            members[i].reason = data.reason
            if data.status == HubSyncStatus.ready, firstReady == nil { firstReady = world.hubTime }
            changed = settle()
        }
        if changed || members.first(where: { $0.deviceId == device }) != before { tell() }
    }

    func wentAway(_ device: String) {
        guard let i = members.firstIndex(where: { $0.deviceId == device }) else { return }
        away.insert(device)
        members[i].status = HubSyncStatus.away
        members[i].reason = nil
        settle()
        tell()
    }

    func cameBack(_ device: String) {
        guard isOpen else { return }
        if members.allSatisfy({ away.contains($0.deviceId) }) { firstReady = nil }
        away.remove(device)
        if let i = members.firstIndex(where: { $0.deviceId == device }) {
            members[i].status = HubSyncStatus.loading
            settle()
            tell(except: device)
        }
        world.devices.first { $0.id == device }?.receive(state(for: device, withQueue: true))
    }

    func sweep() {
        var changed = settle()
        // The song is over, but no device said so.
        if phase == HubSyncPhase.playing, let length = queue[index].durationMs, live > length + 8_000, let next = nextIndex {
            cue(next, 0, true)
            changed = true
        }
        if changed { tell() }
    }

    private var nextIndex: Int? { mode == "one" ? index : index + 1 < queue.count ? index + 1 : mode == "all" ? 0 : nil }

    private var live: Int64 { phase == HubSyncPhase.playing ? position + world.hubTime - (at ?? 0) : position }

    private func cue(_ next: Int, _ place: Int64, _ plays: Bool) {
        rev += 1
        index = next
        position = place
        at = nil
        phase = plays ? HubSyncPhase.cueing : HubSyncPhase.paused
        firstReady = nil
        for i in members.indices where !away.contains(members[i].deviceId) {
            members[i].status = HubSyncStatus.loading
            members[i].reason = nil
        }
    }

    @discardableResult
    private func settle() -> Bool {
        guard isOpen else { return false }
        var changed = false
        let here = members.filter { !away.contains($0.deviceId) }
        if !here.contains(where: { $0.deviceId == lead }), let next = here.first {
            lead = next.deviceId
            changed = true
        }
        if phase == HubSyncPhase.paused { return changed }
        // All of them lost the hub: they play on by the timeline they know, so it runs on here too.
        if here.isEmpty { return changed }
        if here.allSatisfy({ $0.status == HubSyncStatus.cannot }) {
            position = max(0, live)
            phase = HubSyncPhase.paused
            at = nil
            return true
        }
        guard phase == HubSyncPhase.cueing, let firstReady else { return changed }
        if here.contains(where: { $0.status == HubSyncStatus.loading }), world.hubTime - firstReady < 6_000 { return changed }
        guard here.contains(where: { $0.status == HubSyncStatus.ready }) else { return changed }
        at = world.hubTime + 400 + Int64(max(0, here.map(\.delayMs).max() ?? 0))
        phase = HubSyncPhase.playing
        return true
    }
}

/// A device with a player whose song loads, starts late and is cued, as the follower expects of one.
@MainActor
final class SyncDevice: SyncPlaying, SyncLinking {
    private unowned let world: SyncWorld
    private let clockStart: Double
    private var token = 0
    private var place = 0.0
    private var since = 0.0
    private var runs = false
    private var rate = 1.0
    private var toHub = 0.0
    private var fromHub = 0.0
    private let length = 60_000.0

    let id: String
    private(set) var follower: SyncFollower!
    private(set) var online = true
    /// Its clock and its sound run this much too fast.
    let drift: Double
    let latency: Double
    let jitter: Double
    let loadsIn: Double
    /// From "play" to the sound, beyond what it counts on.
    let startsLate: Double
    /// Its speaker's delay: what it plays is heard that much later.
    let speaker: Double
    var cannotPlay: Set<String> = []
    /// Its sleep timer stops at the end of the song (PlayerController: `trackFinished`, `sleepsBefore`).
    var sleeps = false
    private(set) var log: [String] = []
    private(set) var queue: [HubTrack] = []
    private(set) var index = 0
    private(set) var leftPaused: Bool?
    var mode = "off"
    var song: String { queue.indices.contains(index) ? queue[index].id : "" }

    init(_ world: SyncWorld, _ id: String, drift: Double = 0, latency: Double = 8, jitter: Double = 6, loadsIn: Double = 500, startsLate: Double = 0,
         speaker: Double = 0) {
        self.world = world
        self.id = id
        self.drift = drift
        self.latency = latency
        self.jitter = jitter
        self.loadsIn = loadsIn
        self.startsLate = startsLate
        self.speaker = speaker
        clockStart = world.chance() * 1e7
        follower = SyncFollower(deviceId: id, player: self, link: self) { [unowned self] in self.localNow }
        world.add(self)
        for i in 0..<8 { world.after(Double(i) * 100) { [unowned self] in self.ping() } }
        world.every(5_000) { [unowned self] in self.ping() }
        world.every(200) { [unowned self] in
            self.follower.tick()
            if self.runs, self.position >= self.length { self.finished() }
        }
    }

    private var localNow: Double { clockStart + world.now * (1 + drift) }
    private func travel() -> Double { latency + world.chance() * jitter + (world.chance() < 0.1 ? 120 : 0) }

    private func ping() {
        // Some never come back.
        guard online, world.chance() >= 0.1 else { return }
        let sent = localNow
        world.after(travel()) { [unowned self] in
            let time = Double(self.world.hubTime)
            self.world.after(self.travel()) { self.follower.clock.add(sent: sent, serverTime: time, received: self.localNow) }
        }
    }

    // One after the other, each way, as over a connection.
    private func up(_ action: @escaping @MainActor () -> Void) {
        guard online else { return }
        toHub = max(toHub, world.now + travel())
        world.after(toHub - world.now) { [unowned self] in if self.online { action() } }
    }

    func receive(_ state: HubSyncState?) {
        guard online else { return }
        fromHub = max(fromHub, world.now + travel())
        world.after(fromHub - world.now) { [unowned self] in if self.online { self.follower.apply(state) } }
    }

    private func asks(_ ask: @escaping @MainActor () -> HubSyncState, _ then: @escaping @MainActor (HubSyncState) -> Void) {
        up { [unowned self] in
            let answer = ask()
            self.world.after(self.travel()) { then(answer) }
        }
    }

    func start(_ songs: [HubTrack], delay: Int = 0) {
        queue = songs
        place = 0
        since = world.now
        runs = true
        asks({ [unowned self] in
            self.world.room.start(self.id, HubSyncStart(queue: songs, positionMs: Int64(self.position), isPlaying: true, delayMs: delay))
        }, { [unowned self] in self.follower.begin($0, delayMs: delay, own: songs) })
    }

    func join(delay: Int = 0) {
        asks({ [unowned self] in self.world.room.join(self.id, delayMs: delay) }, { [unowned self] in self.follower.begin($0, delayMs: delay) })
    }

    func dropOff() {
        online = false
        world.room.wentAway(id)
    }

    func comeBack() {
        online = true
        world.room.cameBack(id)
    }

    // The player

    private var position: Double { runs ? place + (world.now - since) * rate * (1 + drift) : place }
    /// What an ear next to it hears.
    var heard: Double? { runs ? position - speaker : nil }
    var positionMs: Double? { runs ? position + (world.chance() - 0.5) * 16 : nil }

    private func keep() {
        place = position
        since = world.now
    }

    func load(_ queue: [HubTrack], index: Int, positionMs: Double, plays: Bool, repeat: String) {
        log.append("load \(queue[index].id)")
        mode = `repeat`
        let stops = sleepsBefore(positionMs)
        take(queue, index, positionMs)
        if stops, plays { follower.localPaused() }
    }

    private func sleepsBefore(_ place: Double) -> Bool {
        guard sleeps, runs, place < 3_500, position >= length - 3_500 else { return false }
        sleeps = false
        return true
    }

    private func take(_ songs: [HubTrack], _ at: Int, _ position: Double) {
        queue = songs
        index = at
        runs = false
        place = position
        token += 1
        let mine = token
        world.after(loadsIn * (0.5 + world.chance())) { [unowned self] in
            guard mine == self.token else { return }
            if self.cannotPlay.contains(self.song) { self.follower.failed(HubSyncReason.failed) } else { self.follower.loaded() }
        }
    }

    func setQueue(_ queue: [HubTrack], index: Int, repeat: String) {
        self.queue = queue
        self.index = index
        mode = `repeat`
    }

    func cue(positionMs: Double, plays: Bool) {
        let stops = sleepsBefore(positionMs)
        defer { if stops, plays { follower.localPaused() } }
        runs = false
        place = positionMs
        token += 1
        let mine = token
        world.after(50 + world.chance() * 100) { [unowned self] in if mine == self.token { self.follower.loaded() } }
    }

    func start(positionMs: Double, inMs: Double) {
        // From where it stands, as the real players do: one that wasn't cued there is heard somewhere else.
        token += 1
        let mine = token
        world.after(inMs / (1 + drift) + startsLate) { [unowned self] in
            guard mine == self.token, !self.runs else { return }
            self.since = self.world.now
            self.runs = true
        }
    }

    func bend(_ rate: Double) {
        log.append("bend")
        keep()
        self.rate = rate
    }

    func nudge(_ ms: Double) {
        log.append("nudge")
        keep()
        place += ms
    }

    func left(pause: Bool) {
        leftPaused = pause
        guard pause else { return }
        keep()
        runs = false
    }

    private func finished() {
        runs = false
        if sleeps {
            sleeps = false
            if index + 1 < queue.count { pick(index + 1, atEnd: true, plays: false) } else { follower.localEnded(sleeps: true) }
        } else if mode == "one" {
            pick(index, atEnd: true)
        } else if index + 1 < queue.count {
            pick(index + 1, atEnd: true)
        } else if mode == "all" {
            pick(0, atEnd: true)
        } else {
            follower.localEnded()
        }
    }

    // The listener

    func pick(_ index: Int, atEnd: Bool = false, plays: Bool = true) {
        take(queue, index, 0)
        follower.localStarted(queue, index: index, positionMs: 0, plays: plays, repeat: mode, atEnd: atEnd)
    }

    /// To another place of the song: silent until everybody is there.
    func seek(_ positionMs: Double) {
        runs = false
        token += 1
        place = positionMs
        follower.localSeeked(positionMs)
    }

    func pause() {
        keep()
        runs = false
        follower.localPaused()
    }

    /// Stopped by a phone call: the group isn't meant.
    func interrupted() {
        keep()
        runs = false
    }

    // To the hub

    private func order(_ action: @escaping @MainActor (SyncRoomModel) throws -> Void) {
        up { [unowned self] in
            do {
                try action(self.world.room)
            } catch {
                self.log.append("stale")
                self.asks({ self.world.room.join(self.id, delayMs: self.follower.delayMs) }, { self.follower.refused($0) })
            }
        }
    }

    func set(_ data: HubSyncSet) { order { [id] in try $0.set(id, data) } }
    func setQueue(_ data: HubSyncQueue) { order { [id] in try $0.setQueue(id, data) } }
    func report(_ data: HubSyncReport) { order { [id] in $0.report(id, data) } }
    func leave() { order { [id] in $0.leave(id) } }
}
