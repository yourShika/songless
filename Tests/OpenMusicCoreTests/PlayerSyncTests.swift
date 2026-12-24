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
            // From where it stands: a start doesn't move it.
            preciseTime = currentTime
            emit(.state(.playing))
        }

        func bend(_ rate: Double) { bends.append(rate) }
    }

    private final class Gate: SyncGate {
        var extends = true
        var isPrivate = false
        var plays = true
        var log: [String] = []
        func starts(_ index: Int, position: TimeInterval, plays: Bool, atEnd: Bool) { log.append("starts \(index) \(Int(position))\(plays ? "" : " paused")\(atEnd ? " at end" : "")") }
        func loaded() { log.append("loaded") }
        func failed(_ error: (any Error)?) { log.append("failed \(error is NotTimedError ? "not timed" : "other")") }
        func resumes() { log.append("resumes") }
        func paused() { log.append("paused") }
        func seeks(to position: TimeInterval) { log.append("seeks \(Int(position))") }
        func queueEnded(sleeps: Bool) { log.append(sleeps ? "ended, sleeps" : "ended") }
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

    /// The device that fills the queue up keeps a repeated playlist to its songs, also one it only knows from the others.
    @Test(arguments: [true, false])
    func aRepeatedPlaylistStaysOneForEverybody(leads: Bool) async {
        let (player, engine, gate, _) = await playing()
        gate.extends = leads
        let songs = makeTracks(4, prefix: "p") + makeTracks(2, prefix: "x")
        let origins: [String?] = Array(repeating: "playlist", count: 4) + ["pick", "pick"]
        player.syncLoad(songs, at: 3, position: 0, plays: true, repeatMode: .off, origins: origins)
        await settle()
        #expect(player.queue.count == 6)
        player.syncQueue(songs, at: 3, repeatMode: .all, origins: origins)
        #expect(player.queue.count == (leads ? 4 : 6))
        #expect(player.currentIndex == 3)
        #expect(engine.lastPrepared == (leads ? "youtubeMusic:p0" : "youtubeMusic:x0"))
        // Started by this device, the group is told the place in the queue that is left.
        player.repeatMode = .off
        player.syncLoad(songs, at: 4, position: 0, plays: true, repeatMode: .all, origins: origins)
        await settle()
        player.next()
        #expect(gate.log.last == (leads ? "starts 0 0" : "starts 5 0"))
    }

    @Test func theTransitionEditorPausesTheGroupOnlyForItsPreview() async {
        let (player, engine, gate, _) = await playing()
        let editor = UUID()
        player.editorOpened(editor)
        #expect(player.state == .playing && gate.log.isEmpty && engine.pauses == 0)
        player.previewAsked()
        player.previewStarts()
        #expect(gate.log == ["paused"])
        player.previewEnded()
        #expect(gate.log == ["paused", "resumes"])
        player.editorClosed(editor)
        #expect(gate.log == ["paused", "resumes"])
    }

    @Test func theGroupPlaysOnWhenOnlyThisDeviceLosesItsSound() async {
        // During the transition editor's preview, for which the whole group is paused.
        for (call, silencedFirst) in [(false, false), (false, true), (true, false)] {
            let (player, engine, gate, _) = await playing()
            player.endsPreview = { [unowned player] in player.previewEnded() }
            player.editorOpened(UUID())
            player.previewAsked()
            player.previewStarts()
            let starts = engine.starts.count
            if call {
                player.playsAfterInterruption = { true }
                player.previewEnded()
            } else {
                if silencedFirst { player.previewEnded() }
                player.outputLost()
            }
            #expect(gate.log == ["paused", "resumes"])
            // The group starts again, without this device.
            player.syncStart(at: 10, in: 1)
            #expect(engine.starts.count == starts && !player.isPlaying)
            player.resumeHere()
            player.syncStart(at: 10, in: 1)
            #expect(engine.starts.count == starts + 1 && player.isPlaying)
        }
    }

    @Test func aGroupThatBeginsWhileTheTransitionEditorIsOpenDecides() async {
        let player = PlayerController(scheduler: ManualScheduler()), engine = TimedEngine(), editor = UUID()
        player.register(FakeProvider(engine: engine))
        player.play(makeTracks(2))
        await settle()
        player.editorOpened(editor)
        #expect(player.state == .paused)
        let gate = Gate()
        player.startSync(gate)
        player.editorClosed(editor)
        #expect(gate.log.isEmpty)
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

    @Test func musicMovedHerePausedIsAPauseAlsoDuringACall() async {
        let (player, engine, _, tracks) = await playing()
        player.endSync(pause: false)
        player.pauseHere()
        let pauses = engine.pauses
        // The engine is told, or the call's end would start it.
        player.load(tracks.map { QueueEntry(track: $0) }, at: 1, position: 30, shuffle: false, repeatMode: .off, autoplay: false)
        #expect(engine.pauses == pauses + 1)
        await settle()
        #expect(player.state == .paused && engine.lastLoad == .init(trackID: tracks[1].id, startAt: 30, autoplay: false))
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

    /// The engine fades out before the group's seek and tells the old place meanwhile: the lyrics went there, back and
    /// there again.
    @Test func aSeekInAGroupNeverTellsTheOldPlaceAgain() async {
        let (player, engine, _, _) = await playing()
        engine.emit(.time(current: 12, duration: 200))
        #expect(player.currentTime == 12)
        player.seek(to: 60)
        engine.emit(.time(current: 12.3, duration: 200))
        #expect(player.currentTime == 60)
        player.syncCue(at: 60, plays: true)
        await settle()
        player.syncStart(at: 60, in: 0.4)
        engine.emit(.time(current: 60.5, duration: 200))
        #expect(player.currentTime == 60.5)
    }

    /// A call is over: this device comes back in, and starts nothing the others paused meanwhile.
    @Test func afterACallOnlyThisDeviceComesBack() async {
        let (player, engine, gate, _) = await playing()
        player.pauseHere()
        gate.plays = false
        #expect(player.isGroupPaused)
        player.syncCue(at: 40, plays: false)
        await settle()
        player.resumeHere()
        #expect(gate.log == ["loaded"] && player.state == .paused)
        // The others play again: this device with them.
        gate.plays = true
        player.syncCue(at: 40, plays: true)
        await settle()
        player.syncStart(at: 40, in: 0.4)
        #expect(player.state == .playing && engine.starts == [40])
        // While the others play on.
        player.pauseHere()
        player.resumeHere()
        #expect(gate.log.last == "resumes")
        player.endSync(pause: false)
        player.pause()
        player.resumeHere()
        #expect(player.state == .playing && !player.isGroupPaused)
    }

    @Test func aPrivateSessionOfAnotherDeviceCountsHere() async {
        let (player, _, gate, tracks) = await playing()
        #expect(!player.isPrivate)
        player.syncQueue(tracks + makeTracks(1, prefix: "new"), at: 0, repeatMode: .off)
        #expect(!player.queueIsPrivate)
        gate.isPrivate = true
        #expect(player.isPrivate)
        player.syncQueue(tracks, at: 0, repeatMode: .off)
        #expect(!player.queueIsPrivate)
        player.syncQueue(tracks + makeTracks(1, prefix: "hidden"), at: 0, repeatMode: .off)
        #expect(player.queueIsPrivate)
        player.endSync(pause: false)
        #expect(!player.isPrivate)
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

    /// The sleep timer stops the group at the end of the song, whoever comes to it first.
    @Test func theSleepTimerStopsTheGroupAlsoWhenTheOthersWentOn() async {
        let (player, engine, gate, tracks) = await playing()
        player.setSleepTimerEndOfTrack()
        engine.tick(199)
        // Another device was a little faster.
        player.syncLoad(tracks, at: 1, position: 0, plays: true, repeatMode: .off)
        await settle()
        #expect(player.currentIndex == 1 && player.state == .paused && player.sleepTimer == .off)
        #expect(gate.log == ["paused", "loaded"] && engine.lastLoad?.autoplay == false)
        // This one first: the next song, paused for everybody.
        player.syncCue(at: 0, plays: true)
        await settle()
        player.syncStart(at: 0, in: 0.4)
        player.setSleepTimerEndOfTrack()
        gate.log = []
        engine.finish()
        await settle()
        #expect(player.currentIndex == 2 && gate.log == ["starts 2 0 paused at end", "loaded"] && player.sleepTimer == .off)
        // At the end of the queue.
        player.syncCue(at: 0, plays: true)
        await settle()
        player.syncStart(at: 0, in: 0.4)
        player.setSleepTimerEndOfTrack()
        engine.finish()
        #expect(gate.log.last == "ended, sleeps")
    }

    /// Somebody picks another song in the middle of this one: the timer waits for the end of that one.
    @Test func theSleepTimerWaitsWhenTheOthersPickASong() async {
        let (player, engine, gate, tracks) = await playing()
        player.setSleepTimerEndOfTrack()
        engine.tick(100)
        player.syncLoad(tracks, at: 2, position: 0, plays: true, repeatMode: .off)
        await settle()
        #expect(player.sleepTimer == .endOfTrack && gate.log == ["loaded"] && player.isPlaying)
        // The song again from its start (Repeat Song), as it ended for another device.
        player.syncStart(at: 0, in: 0.4)
        engine.tick(199)
        engine.preciseTime = 199
        player.syncCue(at: 0, plays: true)
        await settle()
        #expect(player.sleepTimer == .off && gate.log == ["loaded", "paused", "loaded"] && player.state == .paused)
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

    /// The end set meanwhile doesn't take the start with it, nor the other way round.
    @Test func aStartAndAnEndStayWhenTheOtherIsSetInSync() async {
        let (player, engine, _, tracks) = await playing()
        player.setTrim(SongTrim(start: 10, end: 150), for: tracks[0])
        engine.tick(100)
        #expect(player.endHere() == 100)
        #expect(player.trim(of: tracks[0]) == SongTrim(start: 10, end: 100))
        engine.tick(30)
        #expect(player.startHere() == 30)
        #expect(player.trim(of: tracks[0]) == SongTrim(start: 30, end: 100))
        #expect(player.currentTrim == .none && player.storedTrim == SongTrim(start: 30, end: 100))
    }

    /// Playing together, the group decides what is skipped: nothing is looked for or passed over ahead, and what was found out
    /// before doesn't count.
    @Test func nothingIsPassedOverAheadInSync() async {
        let (player, engine, _, tracks) = await playing()
        var skipped = 0, asked = 0
        player.onSkipped = { _ in skipped += 1 }
        player.substitute = { _, _ in
            asked += 1
            return nil
        }
        engine.onPrepareFailed?(tracks[1].id, ProviderError.notFound)
        await settle()
        #expect(skipped == 0 && asked == 0 && player.nextEntry?.track.id == tracks[1].id)
        player.endSync(pause: false)
        engine.onPrepareFailed?(tracks[1].id, ProviderError.notFound)
        await settle()
        #expect(skipped == 1 && player.nextEntry?.track.id == tracks[2].id)
        player.startSync(Gate())
        #expect(player.passedOver(player.queue[1].uid) == nil && player.nextEntry?.track.id == tracks[1].id)
    }
}
