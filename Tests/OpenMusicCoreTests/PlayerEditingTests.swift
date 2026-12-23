import Foundation
import Testing
@testable import OpenMusicCore

/// The player while the transition editor is open. The decisions are in SonglessLogicTests/EditorPauseTests.swift.
@MainActor
@Suite struct PlayerEditingTests {
    private let editor = UUID()

    private func settle() async { for _ in 0..<40 { await Task.yield() } }

    private func playing(_ count: Int = 3) async -> (PlayerController, FakeEngine, [Track]) {
        let engine = FakeEngine()
        let player = PlayerController(scheduler: ManualScheduler())
        player.autoplay = false
        player.register(FakeProvider(engine: engine))
        let tracks = makeTracks(count)
        player.play(tracks)
        await settle()
        engine.play(until: 50)
        #expect(player.state == .playing)
        return (player, engine, tracks)
    }

    @Test func itPausesAndPlaysOnWhereItWas() async {
        let (player, engine, tracks) = await playing()
        player.editorOpened(editor)
        #expect(player.state == .paused && engine.pauses == 1)
        player.previewAsked()
        player.previewStarts()
        player.previewEnded()
        #expect(player.state == .paused && engine.plays == 0)
        player.editorClosed(editor)
        #expect(player.state == .playing && player.currentTime == 50 && player.current?.id == tracks[0].id)
        #expect(engine.loads.count == 1)
    }

    @Test func pausedMusicStaysPaused() async {
        let (player, engine, _) = await playing()
        player.pause()
        player.editorOpened(editor)
        player.editorClosed(editor)
        #expect(player.state == .paused && engine.plays == 0)
    }

    @Test func playAndPauseMeanwhileWin() async {
        let (player, _, _) = await playing()
        var ended = 0
        player.endsPreview = { [unowned player] in ended += 1; player.previewEnded() }
        player.editorOpened(editor)
        player.previewAsked()
        player.previewStarts()
        player.togglePlayPause()
        #expect(player.state == .playing && ended == 1)
        player.pause()
        player.editorClosed(editor)
        #expect(player.state == .paused && ended == 1)

        player.resume()
        player.editorOpened(editor)
        // Paused already, and Pause pressed all the same.
        player.pause()
        player.editorClosed(editor)
        #expect(player.state == .paused)
    }

    @Test func anotherSongChosenPlays() async {
        let (player, engine, tracks) = await playing()
        var ended = 0
        player.endsPreview = { ended += 1 }
        player.editorOpened(editor)
        player.previewAsked()
        player.next()
        await settle()
        #expect(player.state == .playing && player.current?.id == tracks[1].id && ended == 1)
        player.editorClosed(editor)
        #expect(engine.plays == 0 && player.state == .playing)
    }

    @Test func aSongThatWasLoadingWaits() async {
        let (player, engine, tracks) = await playing()
        engine.holdLoads = true
        player.next()
        await settle()
        player.editorOpened(editor)
        #expect(!player.isPlaying)
        engine.releaseAll()
        await settle()
        // (The fake engine says "playing" for what it was asked before: the real one keeps to the pause.)
        engine.emit(.state(.paused))
        #expect(player.current?.id == tracks[1].id && !player.isPlaying)
        player.editorClosed(editor)
        #expect(player.isPlaying)
    }

    @Test func aSongNotYetAskedForLoadsPaused() async {
        let (player, engine, tracks) = await playing()
        player.next()
        player.editorOpened(editor)
        await settle()
        #expect(engine.lastLoad == .init(trackID: tracks[1].id, startAt: 0, autoplay: false))
        #expect(player.state == .paused)
        player.editorClosed(editor)
        #expect(player.state == .playing)
    }

    @Test func whatWasChosenBeforeIsMadeReadyAndPlaysAfterwards() async {
        let (player, engine, tracks) = await playing()
        player.editorOpened(editor)
        player.picksWaitForEditor()
        player.play([tracks[2]])
        await settle()
        #expect(player.current?.id == tracks[2].id && engine.lastLoad?.autoplay == false && player.state == .paused)
        player.editorClosed(editor)
        #expect(player.state == .playing)

        // Only for that turn: what is chosen while it is open plays.
        player.editorOpened(editor)
        player.picksWaitForEditor()
        await settle()
        player.play([tracks[1]])
        await settle()
        #expect(player.state == .playing)
    }

    @Test func aRadioAskedForBeforeWaitsToo() async {
        let provider = FakeProvider(), player = PlayerController(scheduler: ManualScheduler()), tracks = makeTracks(3)
        player.register(provider)
        provider.holdRadio = true
        let asks = Task { await player.playRadio(seed: tracks[0]) }
        await settle()
        player.editorOpened(editor)
        provider.releaseRadio()
        await asks.value
        await settle()
        #expect(player.current?.id == tracks[0].id && player.state == .paused)
        player.editorClosed(editor)
        #expect(player.state == .playing)
    }

    @Test func aSongThatEndsInTheFadeLeavesTheNextOnePaused() async {
        let (player, engine, tracks) = await playing()
        player.editorOpened(editor)
        engine.finish()
        await settle()
        #expect(player.current?.id == tracks[1].id && engine.lastLoad?.autoplay == false && player.state == .paused)
        player.editorClosed(editor)
        #expect(player.state == .playing)

        player.repeatMode = .one
        player.editorOpened(editor)
        engine.finish()
        await settle()
        #expect(player.current?.id == tracks[1].id && player.state == .paused)
        player.editorClosed(editor)
        #expect(player.state == .playing)
    }

    @Test func theEndOfACallWaitsForTheEditor() async {
        let (player, _, _) = await playing()
        player.pauseHere()
        player.editorOpened(editor)
        player.resumeHere()
        #expect(player.state == .paused)
        player.editorClosed(editor)
        #expect(player.state == .playing)
    }

    @Test func aCallStillGoingTakesOver() async {
        let (player, _, _) = await playing()
        player.playsAfterInterruption = { true }
        player.editorOpened(editor)
        player.editorClosed(editor)
        #expect(player.state == .paused)
        player.resumeHere()
        #expect(player.state == .playing)
    }

    @Test func theSleepTimerWins() async {
        let engine = FakeEngine(), scheduler = ManualScheduler()
        let player = PlayerController(scheduler: scheduler)
        player.register(FakeProvider(engine: engine))
        player.play(makeTracks(2))
        await settle()
        player.setSleepTimer(minutes: 1)
        player.editorOpened(editor)
        scheduler.advance(by: 70)
        player.editorClosed(editor)
        #expect(player.state == .paused)
    }

    @Test func whatWasHeardElsewhereDoesNotTakeItsPlace() async {
        let (player, _, tracks) = await playing()
        player.editorOpened(editor)
        let cued = player.cue(nil, at: 2, position: 5, repeatMode: .off)
        #expect(!cued)
        player.editorClosed(editor)
        #expect(player.state == .playing && player.current?.id == tracks[0].id)
    }

    @Test func nextInTheLastSongWaitsWithTheRadio() async {
        // Paused, Next pressed, and Autoplay's songs come only once the editor is open.
        let provider = FakeProvider(), player = PlayerController(scheduler: ManualScheduler())
        player.register(provider)
        provider.holdRadio = true
        provider.radioResult = makeTracks(3, prefix: "radio-")
        player.play(makeTracks(1))
        await settle()
        player.pause()
        player.next()
        player.editorOpened(editor)
        provider.releaseRadio()
        await settle()
        #expect(player.current?.id == provider.radioResult[0].id && player.state == .paused)
        player.editorClosed(editor)
        #expect(player.state == .playing)
    }

    @Test func aGuestsWishWaits() async {
        let player = PlayerController(scheduler: ManualScheduler())
        player.autoplay = false
        player.register(FakeProvider())
        let party = PartyWishes(player: player), song = makeTracks(1)[0]
        player.editorOpened(editor)
        party.apply([PartyWishItem(id: "1", guest: "Anna", track: song, votes: 1, isQueued: true, isOut: false)])
        await settle()
        #expect(player.current?.id == song.id && player.state == .paused)
        player.editorClosed(editor)
        #expect(player.state == .playing)
    }

    @Test func musicStartedOnAnotherDeviceIsLeftAlone() async {
        let (player, engine, _) = await playing()
        var there = false
        player.anotherDevicePlays = { there }
        player.editorOpened(editor)
        there = true
        player.editorClosed(editor)
        #expect(player.state == .paused && engine.plays == 0)
    }

    @Test func withoutHeadphonesNothingComesBack() async {
        let (player, engine, _) = await playing()
        var ended = 0
        player.endsPreview = { ended += 1 }
        player.editorOpened(editor)
        player.previewAsked()
        player.previewStarts()
        player.outputLost()
        #expect(ended == 1)
        player.editorClosed(editor)
        #expect(player.state == .paused && engine.plays == 0)
    }

    @Test func aClearedQueueStartsNothing() async {
        let (player, engine, _) = await playing()
        player.editorOpened(editor)
        player.clearQueue()
        player.editorClosed(editor)
        #expect(player.state == .idle && engine.plays == 0)
    }
}
