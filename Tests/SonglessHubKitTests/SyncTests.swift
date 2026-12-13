import Foundation
import Testing
@testable import SonglessHubKit

/// Devices that play in sync, with clocks, delays and losses of their own. As hub/tests/Songless.Hub.Tests/SyncTests.cs.
@MainActor
@Suite struct SyncTests {
    private func song(_ id: String) -> HubTrack { HubTrack(id: id, provider: "youtubeMusic", title: id, durationMs: 60_000) }
    private func songs(_ count: Int) -> [HubTrack] { (0..<count).map { song("s\($0)") } }

    private func two(startsLate: Double = 0) -> (SyncWorld, SyncDevice, SyncDevice) {
        let world = SyncWorld()
        let pc = SyncDevice(world, "pc", drift: 80e-6, startsLate: startsLate)
        let phone = SyncDevice(world, "phone", drift: -120e-6, latency: 25, jitter: 20, loadsIn: 1_500)
        world.run(2_000)
        pc.start(songs(4))
        world.run(200)
        phone.join()
        return (world, pc, phone)
    }

    private struct Cases: Decodable {
        struct Clock: Decodable {
            var pings: [[Double]]
            var offset: Double
        }
        struct Correct: Decodable {
            var drift: Double
            var rate: Double?
            var tolerance: Double?
            var jumpAbove: Double?
            var bends: Bool?
            var does: String
            var to: Double?
        }
        var clock: [Clock]
        var correct: [Correct]
    }

    @Test func theSharedCases() throws {
        let file = URL(fileURLWithPath: #filePath).deletingLastPathComponent().deletingLastPathComponent()
            .appendingPathComponent("SonglessLogicTests/Fixtures/sync.json")
        let cases = try JSONDecoder().decode(Cases.self, from: Data(contentsOf: file))
        #expect(!cases.clock.isEmpty && !cases.correct.isEmpty)
        for c in cases.clock {
            var clock = SyncClock()
            for p in c.pings { clock.add(sent: p[0], serverTime: p[1], received: p[2]) }
            #expect(abs(clock.offsetMs - c.offset) < 0.001)
        }
        for c in cases.correct {
            let limits = SyncLimits(toleranceMs: c.tolerance ?? 40, jumpAboveMs: c.jumpAbove ?? 800, bends: c.bends ?? true)
            var does = "", to: Double?
            switch SyncCorrector.decide(driftMs: c.drift, rate: c.rate ?? 1, limits: limits) {
            case .none: does = "none"
            case .endBend: does = "endBend"
            case .nudge: does = "nudge"
            case .jump: does = "jump"
            case .bend(let rate):
                does = "bend"
                to = rate
            }
            #expect(does == c.does, "drift \(c.drift)")
            if let to { #expect(abs(to - (c.to ?? 0)) < 0.000_001, "drift \(c.drift)") }
        }
    }

    @Test func twoDevicesPlayTogetherThroughTheirQueue() {
        let (world, pc, phone) = two()
        world.run(8_000)
        #expect(pc.song == "s0" && phone.song == "s0")
        #expect((phone.heard ?? 0) > 2_000)
        #expect(world.worst(40_000) <= 45)
        // Over the end of the song: the first one there takes the other along, and each song is loaded once.
        world.run(25_000)
        #expect(pc.song == "s1" && phone.song == "s1")
        #expect(world.worst(30_000) <= 45)
        // The queue's end: both stop, back at its start.
        world.run(220_000)
        #expect(pc.heard == nil && phone.heard == nil)
        #expect(pc.follower.room?.index == 0 && pc.follower.room?.phase == HubSyncPhase.paused)
        #expect(phone.follower.isActive)
    }

    @Test func aLateStartIsCaughtUpGently() {
        let (world, pc, _) = two(startsLate: 150)
        world.run(6_000)
        world.run(18_000)
        #expect(world.worst(10_000) <= 45)
        #expect(pc.log.contains("bend"))
    }

    @Test func theDelayOfASpeakerIsMadeUpFor() {
        let world = SyncWorld()
        let pc = SyncDevice(world, "pc"), phone = SyncDevice(world, "phone", speaker: 250)
        world.run(1_000)
        pc.start(songs(2))
        world.run(200)
        phone.join(delay: 250)
        world.run(8_000)
        #expect((phone.heard ?? 0) > 1_000)
        #expect(world.worst(10_000) <= 45)
        // Set by ear while it plays: now 100 ms are missing.
        phone.follower.setDelay(150)
        world.run(12_000)
        #expect((55...145).contains(world.spread()))
    }

    @Test func pausePlaySeekAndNextFromAnyDevice() {
        let (world, pc, phone) = two()
        world.run(10_000)
        phone.pause()
        world.run(500)
        #expect(pc.heard == nil)
        #expect(pc.follower.room?.phase == HubSyncPhase.paused)
        world.run(60_000)
        pc.follower.localResumed()
        world.run(3_000)
        #expect(phone.heard != nil)
        #expect(world.worst(5_000) <= 45)
        pc.seek(40_000)
        world.run(3_000)
        #expect((41_000...43_000).contains(phone.heard ?? 0))
        phone.pick(3)
        world.run(5_000)
        #expect(pc.song == "s3" && phone.song == "s3")
        // Both pick at the same time: they end up with the same one.
        pc.pick(1)
        phone.pick(2)
        world.run(8_000)
        #expect(pc.song == phone.song)
        #expect(pc.heard != nil && phone.heard != nil)
        #expect(world.worst(5_000) <= 45)
    }

    /// A song that began at its start is asked for at its start again: the others have to go back there too.
    @Test func backToTheStartFromAnyDevice() {
        let (world, pc, phone) = two()
        world.run(20_000)
        for device in [pc, phone] {
            device.seek(0)
            #expect(world.worst(2_500) <= 45)
            #expect((500...2_500).contains(pc.heard ?? 0) && (500...2_500).contains(phone.heard ?? 0))
            #expect(world.worst(15_000) <= 45)
        }
        // The same place twice in a row.
        pc.seek(30_000)
        world.run(5_000)
        phone.seek(30_000)
        #expect(world.worst(2_500) <= 45)
        #expect((30_500...32_500).contains(pc.heard ?? 0))
    }

    @Test(arguments: ["one", "all", "off"]) func aQueueOfOneSongAgain(mode: String) {
        let world = SyncWorld()
        let pc = SyncDevice(world, "pc"), phone = SyncDevice(world, "phone", latency: 25, jitter: 20)
        world.run(1_000)
        pc.start(songs(1))
        phone.join()
        world.run(5_000)
        pc.mode = mode
        pc.follower.localQueue(pc.queue, index: 0, repeat: mode)
        world.run(60_000)
        if mode == "off" {
            #expect(pc.heard == nil && phone.heard == nil)
            #expect(phone.follower.room?.phase == HubSyncPhase.paused)
            phone.follower.localResumed()
            world.run(6_000)
        }
        #expect((2_000...8_000).contains(pc.heard ?? 0) && (2_000...8_000).contains(phone.heard ?? 0))
        #expect(world.worst(10_000) <= 45)
        #expect(phone.log.filter { $0.hasPrefix("load") } == ["load s0"])
    }

    /// One device's sleep timer stops the group at the end of the song, also when another device's "next, playing" is at
    /// the hub first. No second song is skipped or heard.
    @Test(arguments: ["off", "one", "all"]) func theSleepTimerWinsAtTheEndOfASong(mode: String) {
        for seed in UInt64(1)...12 {
            for slow in [8.0, 150, 700] {
                let world = SyncWorld(seed: seed)
                let pc = SyncDevice(world, "pc"), phone = SyncDevice(world, "phone", latency: slow, jitter: 20)
                world.run(1_000)
                pc.start(songs(4))
                world.run(300)
                phone.join()
                world.run(5_000)
                pc.follower.localQueue(pc.queue, index: 0, repeat: mode)
                pc.mode = mode
                world.run(20_000)
                // The slow one sleeps, then the fast one.
                (seed % 2 == 0 ? pc : phone).sleeps = true
                world.run(60_000)
                #expect(pc.heard == nil && phone.heard == nil && !pc.sleeps && !phone.sleeps, "seed \(seed), \(slow) ms")
                #expect(pc.follower.room?.phase == HubSyncPhase.paused)
                #expect(pc.song == phone.song && (mode == "one" ? ["s0", "s1"] : ["s1"]).contains(pc.song), "\(pc.song), seed \(seed), \(slow) ms")
                pc.follower.localResumed()
                world.run(6_000)
                #expect((1_000...8_000).contains(pc.heard ?? 0) && (1_000...8_000).contains(phone.heard ?? 0))
            }
        }
    }

    @Test func theSleepTimerWinsAtTheEndOfTheQueue() {
        let (world, pc, phone) = two()
        world.run(10_000)
        pc.pick(3)
        world.run(5_000)
        phone.sleeps = true
        world.run(70_000)
        #expect(pc.heard == nil && phone.heard == nil && !phone.sleeps)
        #expect(pc.follower.room?.phase == HubSyncPhase.paused && pc.follower.room?.index == 0)
    }

    /// The router starts anew, or the hub's: all devices are gone for the hub, and play on.
    @Test func whenEverybodyLosesTheHubTheMusicGoesOn() {
        let (world, pc, phone) = two()
        world.run(10_000)
        pc.dropOff()
        phone.dropOff()
        #expect(world.worst(30_000) <= 45)
        let before = pc.heard ?? 0
        pc.comeBack()
        world.run(2_000)
        phone.comeBack()
        #expect(world.worst(5_000) <= 45)
        #expect(pc.follower.room?.phase == HubSyncPhase.playing)
        #expect((6_900...7_100).contains((pc.heard ?? 0) - before))
        // While a song is being made ready: it is waited for anew, not taken for one that can't play.
        pc.pick(1)
        world.run(60)
        pc.dropOff()
        phone.dropOff()
        world.run(60_000)
        pc.comeBack()
        phone.comeBack()
        world.run(8_000)
        #expect(pc.song == "s1" && phone.song == "s1")
        #expect(world.worst(5_000) <= 45)
        // Over the end of the song: it goes on with the next one.
        pc.dropOff()
        phone.dropOff()
        world.run(60_000)
        pc.comeBack()
        phone.comeBack()
        world.run(8_000)
        #expect(pc.song == "s2" && phone.song == "s2")
        #expect(pc.heard != nil)
        #expect(world.worst(5_000) <= 45)
    }

    @Test func aPrivateSessionOfOneHoldsForAll() {
        let (world, pc, phone) = two()
        world.run(5_000)
        #expect(!pc.follower.isPrivate)
        phone.follower.setPrivate(true)
        #expect(phone.follower.isPrivate)
        world.run(500)
        #expect(pc.follower.isPrivate && !pc.follower.isPrivateHere)
        phone.follower.setPrivate(false)
        world.run(500)
        #expect(!pc.follower.isPrivate)
        phone.follower.setPrivate(true)
        world.run(500)
        phone.follower.leave()
        world.run(500)
        #expect(!pc.follower.isPrivate && !phone.follower.isPrivate)
    }

    @Test func aDeviceThatCannotPlayASongWaitsForTheNext() {
        let (world, pc, phone) = two()
        phone.cannotPlay = ["s1"]
        world.run(10_000)
        pc.pick(1)
        world.run(6_000)
        #expect(pc.heard != nil && phone.heard == nil)
        #expect(pc.follower.room?.members.first { $0.deviceId == "phone" }?.status == HubSyncStatus.cannot)
        pc.pick(2)
        world.run(6_000)
        #expect(phone.heard != nil)
        #expect(world.worst(5_000) <= 45)
    }

    @Test func lateComersAndDroppedDevicesComeIn() {
        let (world, pc, phone) = two()
        world.run(15_000)
        let tablet = SyncDevice(world, "tablet", loadsIn: 4_000)
        world.run(1_000)
        tablet.join()
        world.run(15_000)
        #expect((tablet.heard ?? 0) > 1_000)
        #expect(world.worst(3_000) <= 45)
        phone.dropOff()
        // It knows the timeline and plays on.
        #expect(world.worst(4_000) <= 45)
        pc.pick(2)
        world.run(4_000)
        #expect(phone.song == "s0")
        phone.comeBack()
        world.run(8_000)
        #expect(phone.song == "s2")
        #expect(world.worst(5_000) <= 45)
        // Stopped by a call, there alone: the others don't notice, and Play comes back in.
        phone.interrupted()
        world.run(3_000)
        #expect(pc.heard != nil && phone.heard == nil)
        phone.follower.localResumed()
        world.run(4_000)
        #expect(phone.heard != nil)
        #expect(world.worst(3_000) <= 45)
    }

    @Test func theHubsClockMayBeSetAnew() {
        let (world, pc, phone) = two()
        world.run(10_000)
        world.stepHubClock(2_000)
        world.run(25_000)
        #expect(pc.heard != nil && phone.heard != nil)
        #expect(world.worst(5_000) <= 45)
    }

    @Test func leavingPausesOnlyTheOneWhoLeaves() {
        let (world, pc, phone) = two()
        world.run(10_000)
        pc.follower.leave()
        world.run(1_000)
        #expect(pc.leftPaused == true && pc.heard == nil)
        #expect(phone.heard != nil && phone.follower.isLead)
        // The last one plays on alone.
        phone.follower.leave()
        world.run(1_000)
        #expect(phone.leftPaused == false && phone.heard != nil)
        #expect(!world.room.isOpen)
    }

    @Test func theQueueStaysTheSame() {
        let (world, pc, phone) = two()
        world.run(10_000)
        phone.follower.localQueue(phone.queue + [song("new")], index: 0, repeat: "off")
        world.run(1_000)
        #expect(pc.queue.last?.id == "new")
        #expect(world.spread() <= 45)
        // Two at once: the hub's first one holds for both.
        pc.follower.localQueue(pc.queue + [song("pc")], index: 0, repeat: "off")
        phone.follower.localQueue(pc.queue + [song("phone")], index: 0, repeat: "off")
        world.run(2_000)
        #expect(pc.queue.map(\.id) == phone.queue.map(\.id))
        #expect(pc.queue.count == 6)
    }

    /// Three devices, and somebody does something every few seconds. Left alone for a while, they play the same song at
    /// the same place again, whatever happened.
    @Test func whateverHappensTheyFindBackTogether() {
        for seed in 1...40 {
            let world = SyncWorld(seed: UInt64(seed))
            let devices = [
                SyncDevice(world, "pc", drift: 100e-6, startsLate: 70),
                SyncDevice(world, "phone", drift: -100e-6, latency: 60, jitter: 40, loadsIn: 2_500),
                SyncDevice(world, "tablet", latency: 3, loadsIn: 5_000, startsLate: 20),
            ]
            world.run(1_500)
            devices[0].start(songs(12))
            world.run(300)
            devices[1].join()
            devices[2].join()
            for i in 0..<25 {
                world.run(Double(world.pick(50..<9_000)))
                let device = devices[world.pick(0..<3)]
                switch world.pick(0..<8) {
                case 0: device.pause()
                case 1: device.follower.localResumed()
                case 2: device.seek(world.pick(0..<3) == 0 ? 0 : Double(world.pick(0..<55_000)))
                case 3: if !device.queue.isEmpty { device.pick(world.pick(0..<device.queue.count)) }
                case 4, 5: if device.online { device.dropOff() } else { device.comeBack() }
                case 6: device.interrupted()
                default: device.follower.localQueue(device.queue + [song("more\(i)")], index: device.index, repeat: "off")
                }
            }
            for device in devices where !device.online { device.comeBack() }
            world.run(5_000)
            devices[0].pick(0)
            world.run(25_000)
            for device in devices {
                #expect((device.heard ?? 0) > 10_000, "seed \(seed): \(device.id) is silent at \(device.song)")
                #expect(device.song == devices[0].song && device.queue.count == devices[0].queue.count, "seed \(seed)")
            }
            let worst = world.worst(5_000)
            #expect(worst < 60, "seed \(seed): \(worst) ms apart")
        }
    }

    /// Takes down what it is asked for.
    private final class Asked: SyncPlaying, SyncLinking {
        var log: [String] = []
        var positionMs: Double? { nil }
        func load(_ queue: [HubTrack], index: Int, positionMs: Double, plays: Bool, repeat: String) { log.append("load") }
        func setQueue(_ queue: [HubTrack], index: Int, repeat: String) {}
        func cue(positionMs: Double, plays: Bool) { log.append(plays ? "cue" : "cue paused") }
        func start(positionMs: Double, inMs: Double) { log.append("start \(Int(positionMs))") }
        func bend(_ rate: Double) {}
        func nudge(_ ms: Double) {}
        func left(pause: Bool) {}
        func set(_ data: HubSyncSet) {}
        func setQueue(_ data: HubSyncQueue) {}
        func report(_ data: HubSyncReport) {}
        func leave() {}
    }

    /// Paused here just before the agreed moment, and the hub didn't take it: the song isn't in place any more.
    @Test func aRefusedPauseDoesNotStartTheSongAtNoPlace() {
        let asked = Asked()
        let follower = SyncFollower(deviceId: "pc", player: asked, link: asked) { 0 }
        var room = HubSyncState(id: "g", seq: 1, rev: 1, phase: HubSyncPhase.cueing, queueRev: 1, queue: songs(1), lead: "pc", members: [HubSyncMember(deviceId: "pc")])
        follower.begin(room, delayMs: 0)
        follower.loaded()
        follower.localPaused()
        room.seq = 2
        room.phase = HubSyncPhase.playing
        room.at = 400
        follower.refused(room)
        #expect(asked.log == ["load", "cue"])
        follower.loaded()
        #expect(asked.log.last == "start 300")
    }

    /// The group pauses right where this device is cued to play: its player no longer waits for the others.
    @Test func aPauseWhereItIsCuedIsCuedAgain() {
        let asked = Asked()
        let follower = SyncFollower(deviceId: "pc", player: asked, link: asked) { 0 }
        var room = HubSyncState(id: "g", seq: 1, rev: 1, phase: HubSyncPhase.cueing, queueRev: 1, queue: songs(1), lead: "pc", members: [HubSyncMember(deviceId: "pc")])
        follower.begin(room, delayMs: 0)
        follower.loaded()
        room.seq = 2
        room.rev = 2
        room.phase = HubSyncPhase.paused
        follower.apply(room)
        #expect(asked.log == ["load", "cue paused"])
        follower.loaded()
        // It stands there, paused: the same place again needs nothing.
        room.seq = 3
        room.rev = 3
        follower.apply(room)
        #expect(asked.log == ["load", "cue paused"])
    }

    @Test func aLongQueueGoesInPieces() {
        #expect(SyncWindow.of(count: 120, index: 119) == 0..<120)
        #expect(SyncWindow.of(count: 1000, index: 99) == 0..<300)
        #expect(SyncWindow.of(count: 1000, index: 100) == 50..<350)
        #expect(SyncWindow.of(count: 1000, index: 999) == 850..<1000)
    }
}

/// The messages of section 7c.
@MainActor
@Suite(.serialized) struct HubSyncMessageTests {
    private let state = #"{"id":"g","seq":3,"rev":2,"phase":"playing","index":0,"positionMs":1500,"at":1765400000000,"repeat":"off","queueRev":1,"track":{"id":"t1","provider":"youtubeMusic","title":"One"},"lead":"me","members":[{"deviceId":"me","status":"ready","delayMs":0},{"deviceId":"pc","status":"cannot","reason":"service","delayMs":120}]}"#

    private func connected(features: String) async throws -> (HubClient, FakeHubTransport.Socket) {
        let transport = FakeHubTransport()
        let client = HubClient(credentials: HubCredentials(hubURL: URL(string: "http://192.168.1.5:7843")!, deviceId: "me", token: "slh1_secret",
                                                           fingerprint: nil, hubId: "h1", hubName: "Test Hub"),
                               device: HubDeviceInfo(kind: "iphone", model: "iPhone17,1", appVersion: "1.1.0"), transport: transport)
        client.start()
        #expect(await eventually { transport.sockets.count == 1 })
        let socket = transport.sockets[0]
        socket.open()
        socket.hubSends(welcomeText().replacingOccurrences(of: #""protocol":1,"deviceId""#, with: #""protocol":1,"features":\#(features),"deviceId""#))
        #expect(await eventually { client.connectionState == .connected })
        return (client, socket)
    }

    @Test func anOlderHubHasNone() async throws {
        let (client, _) = try await connected(features: #"["library"]"#)
        #expect(!client.hasSync && client.sync == nil)
        client.stop()
    }

    @Test func startsHearsAndLeaves() async throws {
        let (client, socket) = try await connected(features: #"["library","sync"]"#)
        #expect(client.hasSync)
        let start = HubSyncStart(queue: [HubTrack(id: "t1", provider: "youtubeMusic", title: "One")], positionMs: 1_500, isPlaying: true, repeat: "off", delayMs: 40)
        let starting = Task { try await client.syncStart(start) }
        #expect(await eventually { !socket.sent(HubMessageType.syncStart).isEmpty })
        #expect(socket.sent.contains { $0.contains(#""delayMs":40"#) && $0.contains(#""isPlaying":true"#) })
        socket.hubSends(#"{"type":"ok","re":"\#(socket.sent(HubMessageType.syncStart)[0].id!)","data":{"sync":\#(state)}}"#)
        let answer = try await starting.value
        #expect(answer.positionMs == 1_500 && answer.at == 1_765_400_000_000 && answer.members[1].reason == HubSyncReason.service)

        var heard: [String?] = []
        client.onSync = { heard.append($0?.id) }
        socket.hubSends(#"{"type":"sync.changed","data":{"sync":\#(state)}}"#)
        socket.hubSends(#"{"type":"sync.changed","data":{}}"#)
        #expect(await eventually { heard.count == 2 })
        #expect(heard == ["g", nil])
        #expect(client.sync == nil)

        let joining = Task { try await client.syncJoin(delayMs: 40, isPrivate: true) }
        #expect(await eventually { !socket.sent(HubMessageType.syncJoin).isEmpty })
        #expect(socket.sent.last?.contains(#""private":true"#) == true)
        let hidden = state.replacingOccurrences(of: #""reason":"service","#, with: #""reason":"service","private":true,"#)
        socket.hubSends(#"{"type":"ok","re":"\#(socket.sent(HubMessageType.syncJoin)[0].id!)","data":{"sync":\#(hidden)}}"#)
        #expect(try await joining.value.members.map(\.private) == [nil, true])

        let setting = Task { try await client.syncSet(HubSyncSet(baseRev: 2, index: 1)) }
        #expect(await eventually { !socket.sent(HubMessageType.syncSet).isEmpty })
        #expect(socket.sent.last?.contains("isPlaying") == false)
        socket.hubSends(#"{"type":"error","re":"\#(socket.sent(HubMessageType.syncSet)[0].id!)","data":{"code":"syncStale"}}"#)
        await #expect(throws: HubError(HubErrorCode.syncStale)) { try await setting.value }
        client.stop()
    }
}
