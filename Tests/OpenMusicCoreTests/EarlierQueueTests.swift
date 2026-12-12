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
        player.play(makeTracks(5, prefix: "a"), startAt: 2, from: album("a"))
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
