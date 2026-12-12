import Foundation
import Testing
@testable import OpenMusicCore

/// Playing in sync: what the player tells the group and does for it. The follower and the hub's side are tested in
/// SonglessHubKitTests/SyncTests.swift; the Windows app runs both together (SyncPlayerTests.cs).
@MainActor
@Suite struct PlayerSyncTests {
    private final class TimedEngine: FakeEngine, TimedPlaybackEngine {
        var inTime = false
        private(set) var cues: [TimeInterval] = []
        private(set) var starts: [TimeInterval] = []
        private(set) var bends: [Double] = []
        var lost = false
        var preciseTime: TimeInterval?

        func cue(at seconds: TimeInterval) async -> Bool? {
            cues.append(seconds)
            preciseTime = nil
            if lost {
                lost = false
                return false
            }
            await Task.yield()
            currentTime = seconds
            emit(.state(.paused))
            return true
        }

        func play(at seconds: TimeInterval, in delay: TimeInterval) {
            starts.append(seconds)
            preciseTime = seconds
            emit(.state(.playing))
        }

        func bend(_ rate: Double) { bends.append(rate) }
    }

    private final class Gate: SyncGate {
        var extends = true
        var log: [String] = []
        func starts(_ index: Int, position: TimeInterval, plays: Bool, atEnd: Bool) { log.append("starts \(index) \(Int(position))\(plays ? "" : " paused")\(atEnd ? " at end" : "")") }
        func loaded() { log.append("loaded") }
        func failed(_ error: (any Error)?) { log.append("failed \(error is NotTimedError ? "not timed" : "other")") }
        func resumes() { log.append("resumes") }
        func paused() { log.append("paused") }
        func seeks(to position: TimeInterval) { log.append("seeks \(Int(position))") }
        func queueEnded() { log.append("ended") }
        func stopped() { log.append("stopped") }
    }

    private func settle() async { for _ in 0..<40 { await Task.yield() } }

    private func playing(_ count: Int = 3) async -> (PlayerController, TimedEngine, Gate, [Track]) {
        let engine = TimedEngine()
        let player = PlayerController(scheduler: ManualScheduler())
        player.autoplay = false
        player.register(FakeProvider(engine: engine))
        let tracks = makeTracks(count)
        player.play(tracks)
        await settle()
        let gate = Gate()
        player.startSync(gate)
        return (player, engine, gate, tracks)
    }

    @Test func aSongIsMadeReadyAndStartsWhenToldTo() async {
        let (player, engine, gate, _) = await playing()
        #expect(engine.inTime && player.isInSync)
        player.next()
        await settle()
        #expect(gate.log == ["starts 1 0", "loaded"])
        #expect(engine.lastLoad?.autoplay == false)
        // It shows as playing, and nothing is heard yet.
        #expect(player.isPlaying && player.state == .loading && player.syncPosition == nil)
        player.syncStart(at: 0, in: 0.4)
        #expect(player.state == .playing && player.syncPosition == 0)
        player.syncBend(1.01)
        #expect(engine.bends == [1.01])
    }

    @Test func pauseSeekAndPlayGoToTheGroup() async {
        let (player, engine, gate, _) = await playing()
        player.seek(to: 60)
        #expect(player.currentTime == 60 && player.state == .loading)
        player.syncCue(at: 60, plays: true)
        await settle()
        #expect(engine.cues == [60] && gate.log == ["seeks 60", "loaded"])
        player.syncStart(at: 60, in: 0.4)
        player.pause()
        #expect(player.state == .paused)
        player.resume()
        // The group says when.
        #expect(player.state == .paused && engine.starts == [60])
        #expect(gate.log.suffix(2) == ["paused", "resumes"])
        // Stopped by a call: the group isn't told.
        player.syncStart(at: 60, in: 0.4)
        player.pauseHere()
        #expect(player.state == .paused && gate.log.last == "resumes")
        // Nor does the group's next song start here meanwhile, until Play.
        player.syncCue(at: 90, plays: true)
        await settle()
        player.syncStart(at: 90, in: 0.4)
        #expect(player.state == .paused && engine.starts == [60, 60] && gate.log.last == "loaded")
        player.resume()
        player.syncStart(at: 90, in: 0.4)
        #expect(player.state == .playing && engine.starts.last == 90)
    }

    @Test func theGroupsSongsAreTakenWithoutTellingIt() async {
        let (player, engine, gate, tracks) = await playing()
        let first = player.queue[0].uid
        player.syncQueue(tracks + makeTracks(1, prefix: "new"), at: 0, repeatMode: .all)
        #expect(player.queue.count == 4 && player.queue[0].uid == first && player.repeatMode == .all)
        #expect(engine.loads.count == 1)
        player.syncLoad(makeTracks(2, prefix: "other"), at: 1, position: 30, plays: true, repeatMode: .off)
        await settle()
        #expect(player.currentIndex == 1 && engine.lastLoad?.startAt == 30)
        #expect(gate.log == ["loaded"])
    }

    @Test func aSongThatCannotPlayIsWaitedOut() async {
        let (player, engine, gate, tracks) = await playing()
        var failures = 0
        player.onLoadFailure = { _, _ in failures += 1 }
        engine.failingIDs = [tracks[1].id]
        player.next()
        await settle()
        #expect(player.currentIndex == 1 && player.state == .failed && failures == 1)
        #expect(gate.log == ["starts 1 0", "failed other"])
        // An engine that can't start at a moment isn't asked at all.
        let spotify = FakeEngine()
        player.register(FakeProvider(id: .spotify, engine: spotify))
        player.syncLoad(makeTracks(1, prefix: "s", provider: .spotify), at: 0, position: 0, plays: true, repeatMode: .off)
        await settle()
        #expect(spotify.loads.isEmpty && gate.log.last == "failed not timed")
    }

    @Test func theEndOfASongAndOfTheQueue() async {
        let (player, engine, gate, _) = await playing(2)
        engine.finish()
        await settle()
        #expect(player.currentIndex == 1 && gate.log == ["starts 1 0 at end", "loaded"])
        player.syncStart(at: 0, in: 0.4)
        engine.finish()
        await settle()
        #expect(gate.log.last == "ended" && player.state == .ended)
    }

    @Test func afterwardsThePlayerIsItsOwnAgain() async {
        let (player, engine, gate, _) = await playing()
        player.next()
        await settle()
        // It was still waiting for its moment: it plays.
        player.endSync(pause: false)
        #expect(!engine.inTime && !player.isInSync && player.state == .playing)
        player.startSync(gate)
        player.endSync(pause: true)
        #expect(player.state == .paused)
        player.startSync(gate)
        player.clearQueue()
        #expect(gate.log.last == "stopped")
    }

    @Test func theListenersOwnSettingsRestMeanwhile() async {
        let (player, _, _, tracks) = await playing()
        player.setTrim(SongTrim(start: 10, end: 20), for: tracks[0])
        #expect(player.currentTrim == .none && !player.canSetTempo)
        player.endSync(pause: false)
        #expect(player.currentTrim != .none)
    }
}
