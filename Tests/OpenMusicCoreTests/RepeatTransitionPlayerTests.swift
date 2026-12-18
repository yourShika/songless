import Foundation
import Testing
@testable import OpenMusicCore

/// Goes into the song's own start by itself when it was handed the playing song as the next one, as `AVPlaybackEngine`
/// does with a crossfade or Flow (Repeat One), and `restart` then keeps that copy playing.
@MainActor
final class SelfPreparingEngine: FakeEngine, RestartingEngine {
    var preparesItself: Bool { true }
    private(set) var restarts = 0
    private(set) var adopted = 0
    /// `dropRepeat` stopped a copy it had gone into.
    private(set) var dropped = 0
    private var handedItself = false
    /// The last `prepareNext` said the track is the playing song again (Repeat One), not a next queue entry.
    private(set) var lastRepeating = false

    override func prepareNext(_ track: Track?) {
        lastRepeating = false
        super.prepareNext(track)
    }

    func prepareNext(_ track: Track?, repeating: Bool) {
        lastRepeating = repeating
        super.prepareNext(track)
    }

    /// The prepared copy of the song came in by itself at `at` (a crossfade, Flow) and the engine says the song is over.
    func goIntoItself(at: TimeInterval = 0.5) {
        handedItself = true
        currentTime = at
        emit(.finished)
    }

    func dropRepeat() {
        guard handedItself else { return }
        handedItself = false
        dropped += 1
    }

    func restart() -> TimeInterval {
        restarts += 1
        if handedItself {
            handedItself = false
            adopted += 1
            return currentTime
        }
        seek(to: 0)
        play()
        return 0
    }
}

/// Repeat One with a transition: the song goes into its own start (the same cases as the Windows tests).
@MainActor
struct RepeatTransitionPlayerTests {
    let scheduler = ManualScheduler()

    func make(_ count: Int = 3, duration: TimeInterval = 200) -> (PlayerController, SelfPreparingEngine, [Track]) {
        let engine = SelfPreparingEngine()
        let player = PlayerController(scheduler: scheduler)
        player.register(EngineProvider(engine: engine))
        player.autoplay = false
        let tracks = makeTracks(count, duration: duration)
        player.play(tracks)
        return (player, engine, tracks)
    }

    @Test func repeatOneHandsTheEngineTheSongItself() async {
        let (player, engine, tracks) = make()
        await player.settle()
        #expect(engine.lastPrepared == tracks[1].id)
        player.repeatMode = .one
        #expect(engine.lastPrepared == tracks[0].id)
        #expect(engine.lastRepeating)
        // Turned off again: the transition goes into the next song.
        player.repeatMode = .off
        #expect(engine.lastPrepared == tracks[1].id)
        #expect(!engine.lastRepeating)
        player.repeatMode = .all
        #expect(engine.lastPrepared == tracks[1].id)
    }

    @Test func theCopyThatPlaysIsKeptAsANewPlay() async {
        let (player, engine, tracks) = make(duration: 60)
        var reports = 0
        player.onTrackPlayed = { _ in reports += 1 }
        await player.settle()
        player.repeatMode = .one
        let uid = player.queue[0].uid
        let queue = player.queue.map(\.uid)
        engine.play(until: 59)
        #expect(reports == 1)
        engine.goIntoItself(at: 0.5)
        await player.settle()
        // The same entry, nothing loaded or sought: the copy plays on from where it came in.
        #expect(player.currentIndex == 0)
        #expect(player.queue[0].uid == uid)
        #expect(player.queue.map(\.uid) == queue)
        #expect(player.current?.id == tracks[0].id)
        #expect(engine.loads.count == 1)
        #expect(engine.seeks.isEmpty)
        #expect(engine.adopted == 1)
        #expect(player.currentTime == 0.5)
        #expect(player.state == .playing)
        // Prepared again for the next time round.
        #expect(engine.lastPrepared == tracks[0].id)
        // Counted again as a play of its own.
        engine.play(until: 40)
        #expect(reports == 2)
        #expect(player.recentlyPlayed.count == 1)
    }

    @Test func aSongThatEndsAtOnceAfterRepeatingMovesOn() async {
        let (player, engine, tracks) = make()
        await player.settle()
        player.repeatMode = .one
        engine.goIntoItself()
        #expect(player.currentIndex == 0)
        // Over again a moment later: the next song plays instead.
        scheduler.advance(by: 1)
        engine.finish()
        await player.settle()
        #expect(player.current?.id == tracks[1].id)
        #expect(engine.lastLoad?.trackID == tracks[1].id)
        #expect(engine.dropped == 0)
    }

    @Test func aCopyThatEndsAtOnceStopsBeforeTheNextSong() async {
        let (player, engine, tracks) = make()
        await player.settle()
        player.repeatMode = .one
        engine.goIntoItself()
        #expect(engine.adopted == 1)
        // The copy ended at once too, and the engine went into a copy of it once more: that one is stopped, not adopted,
        // and the next song loads.
        scheduler.advance(by: 1)
        engine.goIntoItself()
        await player.settle()
        #expect(engine.dropped == 1)
        #expect(engine.adopted == 1)
        #expect(player.current?.id == tracks[1].id)
        #expect(engine.lastLoad?.trackID == tracks[1].id)
        #expect(engine.loads.count == 2)
    }

    @Test func withoutACopyTheSongStartsOverAsBefore() async {
        let (player, engine, tracks) = make()
        await player.settle()
        player.repeatMode = .one
        engine.play(until: 50)
        // No transition went into it (none set, or its copy couldn't be prepared): the end is a plain one.
        engine.finish()
        await player.settle()
        #expect(engine.restarts == 1)
        #expect(engine.adopted == 0)
        #expect(engine.seeks == [0])
        #expect(player.current?.id == tracks[0].id)
        #expect(player.currentTime == 0)
        #expect(engine.loads.count == 1)
    }

    @Test func theSameSongQueuedTwiceIsNoRepeat() async {
        let engine = SelfPreparingEngine()
        let player = PlayerController(scheduler: scheduler)
        player.register(EngineProvider(engine: engine))
        player.autoplay = false
        let song = makeTracks(1)[0]
        player.play([song, song])
        await player.settle()
        // The second entry is a next song like any other (gapless without a transition), not Repeat One's copy.
        #expect(engine.lastPrepared == song.id)
        #expect(!engine.lastRepeating)
        player.repeatMode = .one
        #expect(engine.lastRepeating)
        player.repeatMode = .all
        #expect(engine.lastPrepared == song.id)
        #expect(!engine.lastRepeating)
    }

    @Test func theSleepTimerAndOtherEnginesPrepareNothing() async {
        let (player, engine, _) = make()
        await player.settle()
        player.repeatMode = .one
        player.setSleepTimerEndOfTrack()
        #expect(engine.lastPrepared == .some(nil))

        // An engine without transitions into the song itself: nothing, as before.
        let plain = PlayerController(scheduler: scheduler)
        let provider = FakeProvider()
        plain.register(provider)
        plain.autoplay = false
        plain.play(makeTracks(2))
        await plain.settle()
        plain.repeatMode = .one
        #expect(provider.engine.lastPrepared == .some(nil))
    }
}
