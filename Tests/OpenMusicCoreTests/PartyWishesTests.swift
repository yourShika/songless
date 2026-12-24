import Testing
@testable import OpenMusicCore

/// The wishes of a party's guests in this player's queue; the Windows app has the same cases (PartyQueueTests.cs).
@MainActor
struct PartyWishesTests {
    private func wish(_ id: String, votes: Int = 1, queued: Bool = true, out: Bool = false) -> PartyWishItem {
        PartyWishItem(id: id, guest: "Anna", track: makeTracks(1, prefix: "wish-\(id)-")[0], votes: votes, isQueued: queued, isOut: out)
    }

    private func make() -> (PlayerController, PartyWishes) {
        let player = PlayerController(scheduler: ManualScheduler())
        player.autoplay = false
        player.register(FakeProvider())
        return (player, PartyWishes(player: player))
    }

    @Test func wishesPlayNextInTheOrderOfTheirVotes() async {
        let (player, party) = make()
        player.play(makeTracks(3))
        #expect(party.apply([wish("1"), wish("2", queued: false), wish("3")]))
        #expect(player.upNext.prefix(2).map { party.wish(of: $0.uid)?.id } == ["1", "3"])
        #expect(!party.apply([wish("1"), wish("2", queued: false), wish("3")]))
        #expect(party.apply([wish("1"), wish("2", queued: false), wish("3", votes: 2)]))
        #expect(player.upNext.prefix(2).map { party.wish(of: $0.uid)?.id } == ["3", "1"])
        party.apply([wish("1", out: true), wish("3", votes: 2)])
        #expect(player.upNext.compactMap { party.wish(of: $0.uid)?.id } == ["3"])
    }

    @Test func anAppStartedAnewFindsItsWishesInTheQueue() async {
        let (player, party) = make()
        player.play(makeTracks(2) + [wish("1").track])
        party.adopt([wish("1"), wish("2")], playing: nil)
        party.apply([wish("1"), wish("2")])
        #expect(player.queue.count == 4)
        #expect(player.upNext.filter { party.wish(of: $0.uid) != nil }.count == 2)
        party.clear()
        #expect(player.upNext.allSatisfy { party.wish(of: $0.uid) == nil })
    }

    /// Autoplay's first song plays, after a playlist.
    private func playingAPick() async -> (PlayerController, PartyWishes) {
        let player = PlayerController(scheduler: ManualScheduler())
        let provider = FakeProvider()
        provider.radioResult = makeTracks(3, prefix: "radio")
        player.register(provider)
        let party = PartyWishes(player: player)
        player.addChangeHandler { if $0 == .queue || $0 == .track { party.playerChanged() } }
        player.play(makeTracks(3), startAt: 2, from: PlaybackContext(kind: .likedSongs, title: "Liked Songs"))
        await player.settle()
        player.next()
        await player.settle()
        #expect(player.currentEntry?.isAutoplay == true)
        return (player, party)
    }

    /// It leaves a playlist that repeats once the next one starts: no other list started.
    @Test func aWishTakenOutStaysOutWhenAPickLeavesARepeatedPlaylist() async throws {
        let (player, party) = await playingAPick()
        party.apply([wish("1"), wish("2")])
        player.remove(try #require(player.upNext.first).uid)
        player.repeatMode = .all
        player.next()
        await player.settle()
        #expect(player.current?.id == wish("2").track.id)
        #expect(!player.queue.contains { $0.isAutoplay || $0.track.id == wish("1").track.id })
    }

    @Test func anotherListStartedWhileAPickPlaysKeepsTheWishes() async {
        let (player, party) = await playingAPick()
        party.apply([wish("1")])
        player.play(makeTracks(2, prefix: "new"))
        await player.settle()
        #expect(player.upNext.first?.track.id == wish("1").track.id)
    }
}
