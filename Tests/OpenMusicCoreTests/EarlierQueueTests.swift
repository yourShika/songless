import Foundation
import Testing
@testable import OpenMusicCore

/// The same cases as windows/tests/OpenMusic.Core.Tests/EarlierQueueTests.cs.
@MainActor
struct EarlierQueueTests {
    private func album(_ id: String) -> PlaybackContext { PlaybackContext(kind: .album, id: id, title: "Album \(id)", provider: .youtubeMusic) }

    private func make() -> (PlayerController, FakeProvider) {
        let player = PlayerController(scheduler: ManualScheduler())
        player.autoplay = false
        let provider = FakeProvider()
        player.register(provider)
        return (player, provider)
    }

    @Test func aReplacedQueueComesBackWithItsPlaceAndPosition() async throws {
        let (player, provider) = make()
        var told: EarlierQueue?
        player.onQueueReplaced = { told = $0 }
        player.play(makeTracks(5, prefix: "a"), goingTo: 2, from: album("a"))
        await player.settle()
        provider.engine.tick(42)
        player.addToQueue(makeTracks(1, prefix: "mine"))
        let before = player.queue.map(\.uid)

        player.play(makeTracks(1, prefix: "b"))
        await player.settle()
        let kept = try #require(player.earlierQueues.first)
        #expect(player.earlierQueues.count == 1)
        #expect(told == kept)
        #expect(kept.source?.title == "Album a")
        #expect(kept.position == 42)

        #expect(player.restoreEarlierQueue(kept.id))
        await player.settle()
        #expect(player.queue.map(\.uid) == before)
        #expect(player.currentIndex == 2)
        #expect(provider.engine.lastLoad == FakeEngine.Load(trackID: "youtubeMusic:a2", startAt: 42, autoplay: true))
        // One song alone isn't kept, and the one put back is no earlier queue any more.
        #expect(player.earlierQueues.isEmpty)
        #expect(!player.restoreEarlierQueue(kept.id))
    }

    @Test func aLongMixAloneIsKeptInTheMiddle() async throws {
        let (player, provider) = make()
        var told = 0
        player.onQueueReplaced = { _ in told += 1 }
        player.play(makeTracks(1, prefix: "set", duration: 3600))
        await player.settle()
        provider.engine.tick(1800)
        player.play(makeTracks(3, prefix: "a"))
        await player.settle()
        let kept = try #require(player.earlierQueues.first)
        #expect(kept.position == 1800)
        #expect(told == 0)
        #expect(player.restoreEarlierQueue(kept.id))
        await player.settle()
        #expect(provider.engine.lastLoad?.startAt == 1800)
        // Just begun, or over: nothing to come back to.
        provider.engine.tick(3590)
        player.play(makeTracks(1, prefix: "other", duration: 3600))
        await player.settle()
        provider.engine.tick(20)
        player.play(makeTracks(2, prefix: "b"))
        #expect(!player.earlierQueues.contains { $0.queue.count == 1 })
    }

    @Test func puttingOneBackKeepsTheQueueItReplacesWithoutANotice() async {
        let (player, _) = make()
        var told = 0
        player.onQueueReplaced = { _ in told += 1 }
        player.play(makeTracks(3, prefix: "a"))
        player.play(makeTracks(3, prefix: "b"), startAt: 1)
        await player.settle()
        player.restoreEarlierQueue(player.earlierQueues[0].id)
        await player.settle()
        #expect(player.current?.id == "youtubeMusic:a0")
        #expect(player.earlierQueues.map { $0.current?.track.id } == ["youtubeMusic:b1"])
        #expect(told == 0)
    }

    @Test func shuffleComesBackAndCanStillBeTurnedOff() async {
        let (player, _) = make()
        player.play(makeTracks(12, prefix: "a"), startAt: 0, shuffled: true)
        player.repeatMode = .all
        let shuffled = player.queue.map(\.uid)
        player.play(makeTracks(2, prefix: "b"), shuffled: false)
        player.repeatMode = .off
        player.restoreEarlierQueue(player.earlierQueues[0].id)
        await player.settle()
        #expect(player.shuffle)
        #expect(player.repeatMode == .off)
        #expect(player.queue.map(\.uid) == shuffled)
        player.shuffle = false
        #expect(player.queue.map(\.track.id) == (0..<12).map { "youtubeMusic:a\($0)" })
    }

    @Test func aPrivateSessionLeavesNoQueueBehind() async {
        let (player, _) = make()
        player.isPrivate = true
        player.play(makeTracks(3, prefix: "a"))
        player.play(makeTracks(3, prefix: "b"))
        #expect(player.earlierQueues.isEmpty)
        await player.settle()
    }

    @Test func aPrivateQueueStaysPrivateAfterTheSession() async {
        let (player, _) = make()
        player.isPrivate = true
        player.play(makeTracks(3, prefix: "a"))
        player.isPrivate = false
        await player.settle()
        // Also after a relaunch.
        let saved = player.snapshot()
        #expect(saved.isPrivate == true)
        player.play(makeTracks(3, prefix: "b"))
        #expect(player.earlierQueues.isEmpty)
        #expect(player.snapshot().isPrivate == nil)
        let (later, _) = make()
        later.restore(saved)
        later.play(makeTracks(3, prefix: "b"))
        #expect(later.earlierQueues.isEmpty)

        // Songs added in a session make the queue a private one.
        player.isPrivate = true
        player.addToQueue(makeTracks(1, prefix: "secret"))
        player.isPrivate = false
        player.play(makeTracks(3, prefix: "c"))
        #expect(player.earlierQueues.isEmpty)
        await player.settle()
        await later.settle()
    }

    @Test func aQueueFromBeforeAPrivateSessionIsKept() async {
        let (player, _) = make()
        var told = 0
        player.onQueueReplaced = { _ in told += 1 }
        player.play(makeTracks(3, prefix: "a"))
        player.addToQueue(makeTracks(1, prefix: "mine"))
        player.isPrivate = true
        player.play(makeTracks(3, prefix: "b"))
        #expect(player.earlierQueues.map { $0.current?.track.providerID } == ["a0"])
        #expect(told == 1)
        await player.settle()
    }

    @Test func anEarlierQueuePutBackInAPrivateSessionStaysInTheList() async {
        let (player, _) = make()
        player.play(makeTracks(3, prefix: "a"), startAt: 1)
        player.play(makeTracks(3, prefix: "b"))
        player.isPrivate = true
        let kept = player.earlierQueues[0]
        #expect(player.restoreEarlierQueue(kept.id))
        await player.settle()
        #expect(player.current?.id == "youtubeMusic:a1")
        #expect(player.earlierQueues.map { $0.current?.track.providerID } == ["b0", "a1"])
        player.next()
        // The same album started anew in the session doesn't take it out either.
        player.play(makeTracks(3, prefix: "b"))
        player.play(makeTracks(3, prefix: "c"))
        player.isPrivate = false
        player.play(makeTracks(3, prefix: "d"))
        #expect(player.earlierQueues.map { $0.current?.track.providerID } == ["b0", "a1"])
        #expect(player.earlierQueues[1] == kept)
        // Outside of one it leaves the list, as ever.
        #expect(player.restoreEarlierQueue(kept.id))
        #expect(!player.earlierQueues.contains(kept))
        await player.settle()
    }

    @Test func aQueueReplacedBeforeTheSavedOnesWereReadStays() async {
        let (before, _) = make()
        for name in ["a", "b", "c", "d", "e", "f"] { before.play(makeTracks(2, prefix: name)) }
        let saved = before.earlierQueues
        let (player, _) = make()
        #expect(!player.setEarlierQueues(saved))
        #expect(player.earlierQueues == saved)

        let (early, _) = make()
        early.play(makeTracks(2, prefix: "d"), startAt: 1)
        early.play(makeTracks(2, prefix: "x"))
        #expect(early.setEarlierQueues(saved))
        #expect(early.earlierQueues.map { $0.current?.track.providerID } == ["d1", "e0", "c0", "b0", "a0"])
        for player in [before, player, early] { await player.settle() }
    }

    @Test func theyAreStillThereAfterARelaunch() async {
        let url = FileManager.default.temporaryDirectory.appendingPathComponent("earlier-\(UUID().uuidString).json")
        defer {
            try? FileManager.default.removeItem(at: url)
            try? FileManager.default.removeItem(at: SafeJSONFile.backupURL(for: url))
        }
        let (player, _) = make()
        let store = EarlierQueueStore(url: url)
        player.onEarlierQueuesChanged = { store.save($0) }
        player.play(makeTracks(3, prefix: "a"), startAt: 1, from: album("a"))
        player.play(makeTracks(3, prefix: "b"))
        player.play(makeTracks(3, prefix: "c"))
        await player.settle()

        let read = await store.load()
        #expect(read.problem == nil)
        let (later, _) = make()
        later.setEarlierQueues(read.queues)
        #expect(later.earlierQueues == player.earlierQueues)
        #expect(later.restoreEarlierQueue(later.earlierQueues[1].id))
        await later.settle()
        #expect(later.current?.id == "youtubeMusic:a1")
    }
}
