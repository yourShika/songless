import Foundation
import Testing
@testable import OpenMusicCore

/// What the player leaves out of its own suggestions, and the songs heard to the end. The same cases as the player's part
/// of windows/tests/OpenMusic.Core.Tests/SuggestionTests.cs.
@MainActor
@Suite struct PlayerSuggestionTests {
    private func song(_ id: String) -> Track {
        Track(providerID: id, provider: .youtubeMusic, title: id, artists: [ArtistRef(name: "Artist \(id)")], duration: 200)
    }

    private func make(radio: [String] = []) -> (PlayerController, FakeProvider) {
        let player = PlayerController(scheduler: ManualScheduler())
        player.autoplay = false
        let provider = FakeProvider()
        provider.radioResult = radio.map(song)
        player.register(provider)
        return (player, provider)
    }

    @Test func radioAndAutoplayLeaveOutWhatIsBlocked() async throws {
        let (player, _) = make(radio: ["a", "bad", "c", "d"])
        player.autoplay = true
        var blocked: Set<String> = ["bad"]
        player.isBlocked = { blocked.contains($0.providerID) }
        // The song the listener chose plays, blocked or not.
        await player.playRadio(seed: song("bad"))
        await player.settle()
        #expect(player.queue.map(\.track.providerID) == ["bad", "a", "c", "d"])
        player.play([song("bad"), song("own")])
        player.next()
        await player.settle()
        #expect(player.queue.map(\.track.providerID) == ["bad", "own", "a", "c", "d"])

        // Blocked later: the waiting suggestion goes and can come back, what the listener queued stays.
        player.playNext([song("c")])
        blocked.insert("c")
        let taken = try #require(player.removeBlockedSuggestions())
        #expect(player.queue.map(\.track.providerID) == ["bad", "own", "c", "a", "d"])
        player.restoreUpNext(taken)
        #expect(player.queue.map(\.track.providerID) == ["bad", "own", "c", "a", "c", "d"])
        blocked = []
        #expect(player.removeBlockedSuggestions() == nil)

        // An artist's radio with nothing else in it still plays.
        blocked = ["a", "bad", "c", "d"]
        await player.playRadio(seedID: "seed", provider: .youtubeMusic, title: "Artist")
        await player.settle()
        #expect(player.queue.count == 4)
    }

    @Test func aSongHeardToTheEndIsToldOnce() async {
        let (player, provider) = make()
        var heard: [String] = []
        player.onHeardMost = { heard.append($0.track.title) }
        player.play([song("One"), song("Two"), song("Three")])
        await player.settle()
        provider.engine.play(until: 139)
        #expect(heard.isEmpty)
        provider.engine.play(until: 200)
        #expect(heard == ["One"])
        player.isPrivate = true
        provider.engine.finish()
        await player.settle()
        provider.engine.play(until: 200)
        #expect(heard == ["One"])
    }
}
