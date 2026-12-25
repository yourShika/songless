import Foundation
import Testing
@testable import OpenMusicCore

/// The end of the queue: Autoplay turned off, the last song removed, a skip right at the end, and a long set coming next
/// (audit 2026-12-20, BUG-20 and BUG-31). The same cases as windows/tests/OpenMusic.Core.Tests/QueueEndTests.cs.
@MainActor
struct QueueEndTests {
    private func make(autoplay: Bool = false) -> (PlayerController, FakeProvider) {
        let player = PlayerController(scheduler: ManualScheduler())
        let provider = FakeProvider()
        player.register(provider)
        player.autoplay = autoplay
        return (player, provider)
    }

    @Test func autoplayOffWhileItsRadioLoadsBringsNothing() async {
        let (player, provider) = make(autoplay: true)
        provider.holdRadio = true
        provider.radioResult = makeTracks(5, prefix: "r")
        player.play(makeTracks(1))
        _ = await waitUntil { provider.radioCalls.count == 1 }
        player.autoplay = false
        provider.releaseRadio()
        await player.settle()
        #expect(player.queue.count == 1)
        provider.engine.finish()
        await player.settle()
        #expect(player.state == .ended)
    }

    @Test func autoplayOffStopsAfterTheListenersSongs() async {
        let (player, provider) = make(autoplay: true)
        provider.radioResult = makeTracks(5, prefix: "r")
        player.play(makeTracks(2))
        await player.settle()
        provider.engine.finish()
        await player.settle()
        _ = await waitUntil { player.queue.count == 7 }
        player.autoplay = false
        #expect(player.queue.map(\.track.providerID) == ["t0", "t1"])
        #expect(player.current?.providerID == "t1")
        provider.engine.finish()
        await player.settle()
        #expect(player.state == .ended)
    }

    @Test func anAutoplaySongTheListenerMovedStays() async {
        let (player, provider) = make(autoplay: true)
        provider.radioResult = makeTracks(5, prefix: "r")
        player.play(makeTracks(1))
        _ = await waitUntil { player.queue.count == 6 }
        // r3 to the front of Up Next.
        player.move(fromOffsets: IndexSet(integer: 4), toOffset: 1)
        player.autoplay = false
        #expect(player.queue.map(\.track.providerID) == ["t0", "r3"])
        provider.engine.finish()
        await player.settle()
        #expect(player.current?.providerID == "r3")
    }

    @Test func autoplayOffWhileTheEndWaitsForItEnds() async {
        let (player, provider) = make(autoplay: true)
        provider.holdRadio = true
        provider.radioResult = makeTracks(5, prefix: "r")
        player.play(makeTracks(1))
        // Not settled: that would wait for the held radio.
        _ = await waitUntil { provider.radioCalls.count == 1 && player.state == .playing }
        provider.engine.finish()
        _ = await waitUntil { player.isWaitingForAutoplay }
        #expect(player.isWaitingForAutoplay)
        player.autoplay = false
        #expect(player.state == .ended)
        provider.releaseRadio()
        await player.settle()
        #expect(player.queue.count == 1)
        #expect(player.state == .ended)
    }

    @Test func removingTheLastPlayingSongShowsTheLengthOfTheOneShown() async {
        let (player, _) = make()
        var tracks = makeTracks(2)
        tracks[0].duration = 100
        tracks[1].duration = 300
        player.play(tracks, goingTo: 1)
        await player.settle()
        player.remove(player.queue[1].uid)
        await player.settle()
        #expect(player.current?.providerID == "t0")
        #expect(player.duration == 100)
    }

    @Test func skippingAtTheVeryEndSkipsOnlyOne() async {
        let (player, provider) = make()
        player.play(makeTracks(4))
        await player.settle()
        player.next()
        // The old song ends before the new one is loaded.
        provider.engine.finish()
        await player.settle()
        #expect(player.current?.providerID == "t1")
    }

    @Test func aLongSetLeftInTheMiddleIsNotPreparedAndLoadsOnceAtItsSpot() async {
        let (player, provider) = make()
        let set = makeTracks(1, prefix: "set", duration: 3600)[0]
        let song = makeTracks(1, prefix: "song")[0]
        player.play([set, song])
        await player.settle()
        provider.engine.tick(1500)
        player.next()
        await player.settle()
        player.play([song, set])
        await player.settle()
        #expect(provider.engine.lastPrepared == .some(nil))
        let loads = provider.engine.loads.count
        provider.engine.finish()
        await player.settle()
        #expect(player.current?.id == set.id)
        #expect(Array(provider.engine.loads.dropFirst(loads)) == [FakeEngine.Load(trackID: set.id, startAt: 1500, autoplay: true)])
    }

    @Test func aPlaceChosenForATransitionGoesBeforeTheSpot() async {
        let (player, provider) = make()
        let set = makeTracks(1, prefix: "set", duration: 3600)[0]
        let song = makeTracks(1, prefix: "song")[0]
        player.play([set, song])
        await player.settle()
        provider.engine.tick(1500)
        player.play([song, set])
        await player.settle()
        // Left in the middle: it isn't gone into.
        #expect(provider.engine.lastPrepared == .some(nil))
        // Unless there is a place for it, also when that is chosen while the song before plays.
        var chosen = true
        player.entersAtPlace = { a, b in chosen && a.id == song.id && b.id == set.id }
        player.transitionsChanged()
        #expect(provider.engine.lastPrepared == .some(set.id))
        let asked = provider.engine.prepared.count
        player.transitionsChanged()
        #expect(provider.engine.prepared.count == asked)
        // The transition went into it: it plays on from there, not from the spot, and is shown there at once.
        let loads = provider.engine.loads.count
        provider.engine.duration = set.duration
        provider.engine.handOff(at: 1800)
        #expect(player.current?.id == set.id && player.currentTime == 1800)
        await player.settle()
        #expect(provider.engine.adoptedIDs == [set.id] && provider.engine.loads.count == loads)
        // It didn't come to it (the place taken back): the spot again.
        provider.engine.tick(1800)
        player.play([song, set])
        await player.settle()
        chosen = false
        player.transitionsChanged()
        #expect(provider.engine.lastPrepared == .some(nil))
        provider.engine.finish()
        await player.settle()
        #expect(provider.engine.lastLoad == FakeEngine.Load(trackID: set.id, startAt: 1800, autoplay: true))
    }

    @Test func aLongSetWithoutASpotIsStillPrepared() async {
        let (player, provider) = make()
        let set = makeTracks(1, prefix: "set", duration: 3600)[0]
        let song = makeTracks(1, prefix: "song")[0]
        player.play([song, set])
        await player.settle()
        #expect(provider.engine.lastPrepared == .some(set.id))
    }
}
