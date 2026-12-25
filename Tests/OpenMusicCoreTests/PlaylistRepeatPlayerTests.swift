import Foundation
import Testing
@testable import OpenMusicCore

/// Repeat All while a playlist plays: only its songs and what the listener queued play (twin of PlaylistRepeatTests.cs; the
/// rule itself is tested in SonglessLogicTests/PlaylistRepeatTests.swift).
@MainActor
@Suite struct PlaylistRepeatPlayerTests {
    nonisolated private static let list = PlaybackContext(kind: .playlist, id: "PL1", title: "Late Night", provider: .youtubeMusic)
    nonisolated private static let own = PlaybackContext(kind: .playlist, id: "mix:0A1B", title: "Mine")
    nonisolated private static let liked = PlaybackContext(kind: .likedSongs, title: "Liked Songs")
    nonisolated private static let album = PlaybackContext(kind: .album, id: "AL1", title: "Album", provider: .youtubeMusic)

    private static func strangers(_ name: String = "new", _ count: Int = 14) -> [Track] {
        (0..<count).map {
            Track(providerID: "\(name)\($0)", provider: .youtubeMusic, title: "\(name) \($0)", artists: [ArtistRef(id: nil, name: "\(name) artist \($0)")], duration: 200)
        }
    }

    private func make(autoplay: Bool = true) -> (PlayerController, FakeProvider) {
        let player = PlayerController()
        player.autoplay = autoplay
        let provider = FakeProvider()
        provider.radioResult = Self.strangers()
        player.register(provider)
        return (player, provider)
    }

    private func playing(_ startAt: Int, shuffled: Bool = false, from context: PlaybackContext? = list, autoplay: Bool = true) async -> (PlayerController, FakeProvider) {
        let (player, provider) = make(autoplay: autoplay)
        if shuffled { player.play(makeTracks(10), startAt: startAt, shuffled: true, from: context) } else { player.play(makeTracks(10), goingTo: startAt, from: context) }
        await player.settle()
        return (player, provider)
    }

    private static func isStranger(_ entry: QueueEntry) -> Bool { entry.isAutoplay || entry.isDiscovery }
    private static func ids(_ entries: some Sequence<QueueEntry>) -> [String] { entries.map(\.track.providerID) }
    private static func listIDs(_ count: Int = 10, _ prefix: String = "t") -> [String] { (0..<count).map { "\(prefix)\($0)" } }

    /// What plays in one round from the next song on.
    private func round(_ player: PlayerController, _ songs: Int = 10) async -> [String] {
        var heard: [String] = []
        for _ in 0..<songs {
            player.next()
            await player.settle()
            heard.append(player.current?.providerID ?? "")
        }
        return heard
    }

    /// The user's case: in order, one of the last songs plays, Autoplay fills up, then Repeat.
    @Test(arguments: [9, 8])
    func repeatOnTakesAutoplaysSongsOut(_ startAt: Int) async {
        let (player, provider) = await playing(startAt)
        #expect(player.upNext.filter(\.isAutoplay).count == 14)
        var changes = 0
        player.addChangeHandler { if $0 == .queue { changes += 1 } }
        player.repeatMode = .all
        #expect(Self.ids(player.queue) == Self.listIDs())
        #expect(player.currentIndex == startAt)
        #expect(changes > 0)
        // The engine doesn't keep Autoplay's song prepared.
        #expect(provider.engine.lastPrepared == "youtubeMusic:t\((startAt + 1) % 10)")
        #expect(await round(player) == (startAt + 1...startAt + 10).map { "t\($0 % 10)" })
        #expect(player.queue.count == 10)
    }

    /// One of the last songs tapped: the round goes on with the list's front, which nothing has to bring back.
    @Test(arguments: [9, 8])
    func aSongTappedNearTheEndGoesRoundTheList(_ startAt: Int) async {
        let (player, provider) = make()
        player.play(makeTracks(10), startAt: startAt, from: Self.list)
        await player.settle()
        // The whole list is still to come: Autoplay isn't asked yet.
        #expect(provider.radioCalls.isEmpty)
        player.repeatMode = .all
        let order = (startAt..<startAt + 10).map { "t\($0 % 10)" }
        #expect(Self.ids(player.queue) == order)
        #expect(await round(player) == Array(order.dropFirst()) + [order[0]])
        #expect(await round(player) == Array(order.dropFirst()) + [order[0]])
        #expect(player.queue.count == 10)
    }

    @Test(arguments: [9, 8])
    func shuffledInBetweenThePlaylistGoesOnShuffled(_ startAt: Int) async {
        let (player, provider) = await playing(startAt)
        player.shuffleMode = .on
        #expect(player.upNext.filter(\.isAutoplay).count == 14)
        player.repeatMode = .all
        #expect(!player.queue.contains(where: Self.isStranger))
        if startAt == 9 { #expect(provider.engine.lastPrepared == player.queue[0].track.id) }
        let heard = await round(player)
        #expect(heard.sorted() == Self.listIDs().sorted())
        #expect(heard != (startAt + 1...startAt + 10).map { "t\($0 % 10)" }) // 1 in 40,320 that chance keeps the order
        // The second round is the same one, and the list's own order comes back with shuffle off.
        #expect(await round(player) == heard)
        player.shuffleMode = .off
        #expect(Self.ids(player.queue) == Self.listIDs())
    }

    @Test func shuffleTurnedOnWhileItRepeatsMixesTheNextRoundToo() async {
        let (player, _) = await playing(9)
        player.repeatMode = .all
        player.shuffleMode = .on
        let heard = await round(player)
        #expect(heard.sorted() == Self.listIDs().sorted())
        #expect(heard != Self.listIDs())
    }

    /// Also with a few songs still to come: the next round doesn't begin with the ones before, in the list's order.
    @Test(arguments: 3..<8)
    func shuffledInTheMiddleTheNextRoundIsMixedFromItsStart(_ startAt: Int) async {
        let (player, _) = await playing(startAt)
        player.shuffleMode = .on
        player.repeatMode = .all
        _ = await round(player, 10 - startAt)
        #expect(player.currentIndex == 0)
        #expect(Self.ids(player.queue).sorted() == Self.listIDs().sorted())
        #expect(Self.ids(player.queue.prefix(startAt + 1)) != Self.listIDs(startAt + 1))
    }

    /// The button goes through Repeat All to get to One and off.
    @Test(arguments: [RepeatMode.one, .off])
    func pastRepeatAllAutoplaysSongsComeBackAtOnce(_ mode: RepeatMode) async {
        let (player, _) = await playing(9)
        player.repeatMode = .all
        #expect(player.upNext.isEmpty)
        player.repeatMode = mode
        await player.settle()
        #expect(player.upNext.filter(\.isAutoplay).count == 14)
        // Not when the listener turned Autoplay off.
        let (other, _) = await playing(9, autoplay: false)
        other.repeatMode = .all
        other.repeatMode = mode
        await other.settle()
        #expect(other.upNext.isEmpty)
    }

    @Test func removingTheCurrentPickStartsThePlaylistOver() async throws {
        let (player, _) = await playing(9)
        player.next()
        await player.settle()
        player.repeatMode = .all
        let pick = try #require(player.currentEntry)
        #expect(pick.isAutoplay)
        player.remove(pick.uid)
        await player.settle()
        #expect(player.current?.providerID == "t0" && player.state == .playing)
        #expect(Self.ids(player.queue) == Self.listIDs())
    }

    @Test func theSleepTimerEndsAfterThePlaylistsLastSong() async {
        let (player, provider) = await playing(8)
        player.setSleepTimerEndOfList()
        player.repeatMode = .all
        provider.engine.finish()
        await player.settle()
        #expect(player.current?.providerID == "t9" && player.state == .playing)
        provider.engine.finish()
        await player.settle()
        #expect(player.state != .playing)
        #expect(Self.ids(player.queue) == Self.listIDs())
    }

    /// A long playlist arrives in pieces, the last known song already plays.
    @Test(arguments: [false, true])
    func piecesOfALongPlaylistAreAddedWhileItRepeats(shuffled: Bool) async {
        let (player, _) = make()
        player.play(makeTracks(3), goingTo: 2, from: Self.list)
        await player.settle()
        if shuffled { player.shuffleMode = .discover }
        player.repeatMode = .all
        player.appendToContext(Array(makeTracks(10).dropFirst(3)), from: Self.list)
        await player.settle()
        #expect(Self.ids(player.queue).sorted() == Self.listIDs().sorted())
        if !shuffled { #expect(Self.ids(player.queue) == Self.listIDs()) }
        // The rest, each once. The songs before are mixed with the last one of these, so a round counts from its start.
        #expect(await round(player, 7).sorted() == Self.listIDs().dropFirst(3).sorted())
        #expect(await round(player).sorted() == Self.listIDs().sorted())
        #expect(await round(player).sorted() == Self.listIDs().sorted())
    }

    @Test func undoBringsNoPicksBackWhileItRepeats() async throws {
        let (player, _) = await playing(8)
        player.addToQueue(makeTracks(1, prefix: "q"))
        let cleared = try #require(player.clearUpNext(includingAutoplay: true))
        #expect(player.upNext.isEmpty)
        player.repeatMode = .all
        player.restoreUpNext(cleared)
        await player.settle()
        #expect(Self.ids(player.queue).sorted() == (Self.listIDs() + ["q0"]).sorted())
    }

    @Test(arguments: [false, true])
    func picksThatPlayedAlreadyDontComeBack(discover: Bool) async throws {
        let (player, _) = await playing(discover ? 0 : 9, shuffled: discover, autoplay: !discover)
        if discover { player.shuffleMode = .discover }
        await player.settle()
        for _ in 0..<5 {
            player.next()
            await player.settle()
        }
        #expect(player.previousEntries.contains(where: Self.isStranger))
        for _ in 0..<5 where player.currentEntry.map(Self.isStranger) == discover {
            player.next()
            await player.settle()
        }
        let current = try #require(player.currentEntry)
        player.repeatMode = .all
        // The song that plays stays, whatever it is.
        #expect(player.currentEntry?.uid == current.uid)
        #expect(player.queue.filter(Self.isStranger).allSatisfy { $0.uid == current.uid })
        #expect(Self.ids(player.queue.filter { !Self.isStranger($0) }).sorted() == Self.listIDs().sorted())
    }

    @Test func theCurrentPickGoesWhenTheNextSongStarts() async {
        let (player, provider) = await playing(9)
        player.next()
        await player.settle()
        #expect(player.currentEntry?.isAutoplay == true)
        player.repeatMode = .all
        #expect(player.queue.count == 11)
        #expect(provider.engine.lastPrepared == "youtubeMusic:t0")
        provider.engine.finish()
        await player.settle()
        #expect(player.current?.providerID == "t0" && player.currentIndex == 0)
        #expect(Self.ids(player.queue) == Self.listIDs())

        // The other way round: back from the song after it.
        let (other, _) = await playing(9)
        other.next()
        await other.settle()
        other.repeatMode = .all
        other.previous()
        await other.settle()
        #expect(other.current?.providerID == "t9" && other.currentIndex == 9)
        #expect(other.queue.count == 10)
    }

    @Test(arguments: [list, own, liked])
    func everyKindOfPlaylistCounts(_ context: PlaybackContext) async {
        let (player, _) = await playing(9, from: context)
        player.repeatMode = .all
        #expect(player.queue.count == 10)
    }

    @Test func discoverAddsNothingWhileThePlaylistRepeats() async {
        let (player, provider) = make()
        player.repeatMode = .all
        player.play(makeTracks(10), shuffled: true, from: Self.list)
        player.shuffleMode = .discover
        await player.settle()
        #expect(player.shuffleMode == .discover)
        #expect(player.discoverRests)
        // Another playlist, with Discover still chosen.
        player.play(makeTracks(12, prefix: "u"), from: Self.own)
        await player.settle()
        #expect(await round(player, 12).sorted() == Self.listIDs(12, "u").sorted())
        #expect(player.queue.count == 12)
        // YouTube isn't asked for songs that wouldn't be used.
        #expect(provider.radioCalls.isEmpty)
    }

    @Test func repeatOffBringsDiscoverAndAutoplayBack() async {
        let (player, _) = await playing(0, shuffled: true)
        player.repeatMode = .all
        player.shuffleMode = .discover
        await player.settle()
        #expect(!player.queue.contains(where: Self.isStranger))
        player.repeatMode = .off
        #expect(!player.discoverRests)
        await player.settle()
        #expect(player.upNext.contains(where: { $0.isDiscovery }))

        let (other, _) = await playing(8)
        other.repeatMode = .all
        other.repeatMode = .off
        other.next()
        await other.settle()
        #expect(other.upNext.contains(where: { $0.isAutoplay }))
    }

    @Test func whatTheListenerQueuedOrMovedStays() async throws {
        let (player, _) = await playing(9)
        player.addToQueue(makeTracks(1, prefix: "q"))
        let moved = try #require(player.upNext.dropFirst(5).first)
        #expect(moved.isAutoplay)
        player.moveUpNext(fromOffsets: IndexSet(integer: 5), toOffset: 0)
        player.repeatMode = .all
        #expect(Self.ids(player.queue) == Self.listIDs() + [moved.track.providerID, "q0"])
        // Also after a restart.
        let saved = try JSONDecoder().decode(PlayerSnapshot.self, from: JSONEncoder().encode(player.snapshot()))
        let (again, _) = make()
        again.restore(saved)
        #expect(Self.ids(again.queue) == Self.ids(player.queue))
    }

    @Test func aMovedDiscoveryStays() async throws {
        let (player, _) = await playing(0, shuffled: true, autoplay: false)
        player.shuffleMode = .discover
        await player.settle()
        let next = Array(player.upNext)
        let at = try #require(next.firstIndex(where: { $0.isDiscovery }))
        player.moveUpNext(fromOffsets: IndexSet(integer: at), toOffset: at == 0 ? 3 : 0)
        player.repeatMode = .all
        #expect(player.queue.filter(Self.isStranger).map(\.uid) == [next[at].uid])
    }

    @Test func itsStillThePlaylistWhileAQueuedSongPlays() async {
        let (player, _) = await playing(9)
        player.playNext(makeTracks(1, prefix: "q"), from: Self.album)
        player.next()
        await player.settle()
        #expect(player.current?.providerID == "q0")
        player.repeatMode = .all
        #expect(Self.ids(player.queue) == Self.listIDs() + ["q0"])
        #expect(player.currentIndex == 10)
    }

    @Test func aRestoredQueueIsKeptToThePlaylist() async {
        let (player, _) = await playing(9)
        _ = await round(player, 2)
        player.playNext(makeTracks(1, prefix: "q"))
        player.next()
        await player.settle()
        // As the version before saved it.
        var saved = player.snapshot()
        saved.repeatMode = .all
        #expect(saved.queue.contains(where: Self.isStranger))
        let (again, provider) = make()
        again.repeatMode = .all
        again.restore(saved)
        #expect(Self.ids(again.queue) == Self.listIDs() + ["q0"])
        #expect(again.current?.providerID == "q0")
        again.next()
        #expect(again.current?.providerID == "t0")
        again.resume()
        await again.settle()
        #expect(again.queue.count == 11)
        #expect(provider.radioCalls.isEmpty)
    }

    @Test func anEarlierQueueIsKeptToThePlaylist() async throws {
        let (player, _) = await playing(9)
        player.play(makeTracks(4, prefix: "other"), from: Self.album)
        await player.settle()
        player.repeatMode = .all
        let kept = try #require(player.earlierQueues.first)
        #expect(player.restoreEarlierQueue(kept.id))
        await player.settle()
        #expect(Self.ids(player.queue) == Self.listIDs())
    }

    @Test(arguments: [false, true])
    func songsAskedForBeforeRepeatDontComeAnyMore(discover: Bool) async {
        let (player, provider) = make(autoplay: !discover)
        provider.holdRadio = true
        if discover { player.play(makeTracks(10), startAt: 0, shuffled: true, from: Self.list) } else { player.play(makeTracks(10), goingTo: 9, from: Self.list) }
        if discover { player.shuffleMode = .discover }
        for _ in 0..<200 where provider.radioCalls.isEmpty { await Task.yield() }
        #expect(provider.radioCalls.count == 1)
        player.repeatMode = .all
        provider.holdRadio = false
        provider.releaseRadio()
        await player.settle()
        #expect(player.queue.count == 10)
        player.next()
        await player.settle()
        #expect(player.currentEntry.map(Self.isStranger) == false)
        #expect(provider.radioCalls.count == 1)
    }

    @Test func aQueueThatWaitsForAutoplayStartsOver() async {
        let (player, provider) = make()
        provider.holdRadio = true
        player.play(makeTracks(10), goingTo: 9, from: Self.list)
        for _ in 0..<200 where provider.radioCalls.isEmpty { await Task.yield() }
        provider.engine.finish()
        #expect(player.current?.providerID == "t9")
        player.repeatMode = .all
        provider.holdRadio = false
        provider.releaseRadio()
        await player.settle()
        #expect(player.current?.providerID == "t0")
        #expect(player.state == .playing)
        #expect(player.queue.count == 10)
    }

    @Test func aQueueFromAnotherDeviceIsKeptToItsPlaylist() async {
        // What the PC sends of it: songs without a context, with what they are there.
        let (there, _) = await playing(9)
        let sent = there.queue.map { QueueEntry(track: $0.track, origin: $0.part.origin) }
        let (player, provider) = make()
        player.play(makeTracks(3, prefix: "old"), from: Self.album)
        player.shuffleMode = .discover
        await player.settle()
        let asked = provider.radioCalls.count
        player.load(sent, at: 9, position: 20, shuffle: true, repeatMode: .all, autoplay: true)
        await player.settle()
        #expect(Self.ids(player.queue) == Self.listIDs())
        #expect(player.discoverRests)
        #expect(provider.radioCalls.count == asked)
        // Without it (an older app or hub) all is as it was.
        player.load(sent.map { QueueEntry(track: $0.track) }, at: 9, position: 20, shuffle: false, repeatMode: .all, autoplay: true)
        await player.settle()
        #expect(player.queue.count == 24)
    }

    // MARK: Everything else stays as it was

    @Test(arguments: [album, .radio(title: "Song", seedID: "t0", provider: .youtubeMusic), PlaybackContext(kind: .search, title: "words"),
                      PlaybackContext(kind: .library, id: "downloads", title: "Downloads"), nil])
    func otherListsKeepAutoplaysSongs(_ context: PlaybackContext?) async {
        let (player, provider) = await playing(9, from: context)
        let before = Self.ids(player.queue)
        #expect(before.count == 24)
        player.repeatMode = .all
        #expect(Self.ids(player.queue) == before)
        provider.radioResult = Self.strangers("find")
        player.shuffleMode = .discover
        #expect(!player.discoverRests)
        await player.settle()
        #expect(player.upNext.contains(where: { $0.isDiscovery }))
    }

    @Test(arguments: [RepeatMode.off, .one])
    func withoutRepeatAllAPlaylistKeepsThem(_ mode: RepeatMode) async {
        let (player, provider) = await playing(9)
        player.repeatMode = mode
        provider.radioResult = Self.strangers("find")
        player.shuffleMode = .discover
        await player.settle()
        #expect(player.queue.filter(\.isAutoplay).count == 14)
        #expect(player.upNext.contains(where: { $0.isDiscovery }))
        #expect(!player.discoverRests)
        // The songs before the current one stay in the list's order.
        #expect(Self.ids(player.queue.prefix(10)) == Self.listIDs())
    }

    @Test func aShuffledPlaylistIsNotMixedAgain() async {
        // From a song in the middle: a shuffle that begins with the list's first ones may be mixed once more.
        let (player, _) = await playing(5, shuffled: true)
        player.repeatMode = .all
        let order = Self.ids(player.queue)
        _ = await round(player, 9)
        #expect(Self.ids(player.queue) == order)
        #expect(await round(player) == order)
    }

    /// Shuffle turned on near the end, then the last song: Previous goes to the one just heard.
    @Test func previousGoesToTheSongJustHeardWhenThePlayedPartIsMixed() async {
        let (player, provider) = await playing(7, autoplay: false)
        player.repeatMode = .all
        provider.engine.finish()
        await player.settle()
        player.shuffleMode = .on
        provider.engine.finish()
        await player.settle()
        #expect(player.current?.providerID == "t9" || player.currentIndex == 9)
        let heard = player.queue[8].track.providerID
        #expect(heard == "t8")
        player.previous()
        await player.settle()
        #expect(player.current?.providerID == "t8")
    }

    /// Without a connection only Autoplay's song is on the device: the playlist that repeats doesn't go back to it.
    @Test func autoplaysSongDoesntStartAgainWithoutAConnection() async {
        let (player, provider) = await playing(9)
        player.next()
        await player.settle()
        #expect(player.currentEntry?.part == .pick)
        player.repeatMode = .all
        player.beforeLoad = { $0.providerID.hasPrefix("new") ? .play($0) : .unavailable("offline") }
        player.connectionChanged(online: false)
        provider.engine.finish()
        await player.settle()
        #expect(player.currentEntry?.part == .playlist)
        #expect(Self.ids(player.queue).sorted() == Self.listIDs().sorted())
        #expect(player.isWaitingForConnection)
    }

    @Test func theSavedQueueStaysAsOlderVersionsKnowIt() throws {
        let track = makeTracks(1)[0]
        func json(_ entry: QueueEntry) throws -> String { String(decoding: try JSONEncoder().encode(entry), as: UTF8.self) }
        let plain = try json(QueueEntry(track: track, context: Self.list))
        #expect(!plain.contains("origin"))
        let marked = try json(QueueEntry(track: track, origin: "pick"))
        #expect(marked.contains("\"origin\":\"pick\""))
    }
}
