import Foundation
import Testing
@testable import OpenMusicCore

/// Queue behavior against the shared `MockProvider` (the same one the UI uses).
@MainActor
struct PlayerControllerMockProviderTests {
    func make() -> (PlayerController, MockProvider) {
        let player = PlayerController()
        let provider = MockProvider(id: .youtubeMusic)
        player.register(provider)
        player.autoplay = false
        return (player, provider)
    }

    @Test func aDeletedPlaylistIsGone() async throws {
        let (_, provider) = make()
        let playlist = try await provider.createPlaylist(title: "Half Done", description: nil)
        try await provider.deletePlaylist(id: playlist.providerID)
        await #expect(throws: ProviderError.self) { try await provider.deletePlaylist(id: playlist.providerID) }
    }

    @Test func playStartsAtIndex() async throws {
        let (player, provider) = make()
        let tracks = provider.sampleTracks(5)
        player.play(tracks, startAt: 2)
        #expect(player.current?.id == tracks[2].id)
        // The rest of the list comes next, then its front; nothing unheard lies before.
        #expect(player.upNext.map(\.track.id) == [3, 4, 0, 1].map { tracks[$0].id })
        #expect(player.previousEntries.isEmpty)
        await player.settle()
        #expect(player.state == .playing)
    }

    @Test func aListStartsOnTheDeviceThatPlays() async throws {
        let (player, provider) = make()
        let tracks = provider.sampleTracks(6)
        var taken: [(songs: [String], index: Int, shuffled: Bool)] = [], more: [String] = []
        player.startsElsewhere = { [unowned player] songs, index, shuffled in
            taken.append((songs.map(\.track.id), index, shuffled))
            player.listTakenElsewhere()
            return true
        }
        player.shufflesElsewhere = { false }
        player.moreElsewhere = { more += $0.map(\.id) }
        player.shuffle = true
        let picks = player.pickCount
        player.play(Array(tracks[0..<3]), startAt: 1)
        #expect(player.queue.isEmpty)
        // In the order it plays in: from the picked song on, then the front.
        #expect(taken.first?.songs == [1, 2, 0].map { tracks[$0].id })
        #expect(taken.first?.index == 0)
        // Shuffle as it is there, not here; and what still loads to be played is out of date.
        #expect(taken.first?.shuffled == false)
        #expect(player.pickCount == picks + 1)
        // Its later pages go there too, until something else takes its place.
        let list = player.startedList
        #expect(player.append(Array(tracks[3...]), to: list))
        #expect(more == tracks[3...].map(\.id))
        player.play([tracks[5]])
        #expect(!player.append([tracks[0]], to: list))
        #expect(more.count == 3)
        // Shuffled, the songs come in the order to play them in, the first one first.
        player.play(tracks, startAt: 2, shuffled: true)
        #expect(taken.last?.index == 0)
        #expect(taken.last?.songs.first == tracks[2].id)
        #expect(taken.last.map { Set($0.songs) } == Set(tracks.map(\.id)))
    }

    @Test func whatTheAppStartsItselfStaysHere() async throws {
        let (player, provider) = make()
        let song = provider.sampleTracks(1)
        let ways: [(PlayerController) -> Void] = [{ $0.addToQueue(song) }, { $0.playNext(song) }, { $0.insert(song, at: 0) }, { $0.playNow(song[0]) },
                                                  { $0.playHere(song) }]
        for way in ways {
            let (player, _) = make()
            player.startsElsewhere = { _, _, _ in Issue.record("asked"); return true }
            way(player)
            #expect(player.current?.id == song[0].id)
        }
        // Not taken: it plays here, and its pages follow here.
        player.startsElsewhere = { _, _, _ in false }
        player.play(song)
        #expect(player.current?.id == song[0].id)
        let list = player.startedList
        #expect(player.append(Array(provider.sampleTracks(3).dropFirst()), to: list))
        #expect(player.queue.count == 3)
        player.play(song)
        #expect(!player.append(Array(provider.sampleTracks(3).dropFirst()), to: list))
        #expect(player.queue.count == 1)
    }

    @Test func playNextInsertsAfterCurrent() async throws {
        let (player, provider) = make()
        let tracks = provider.sampleTracks(3)
        player.play(tracks)
        let extra = provider.sampleTracks(1, seed: "x")
        player.playNext(extra)
        #expect(player.upNext.first?.track.id == extra[0].id)
    }

    @Test func nextAndPreviousMove() async throws {
        let (player, provider) = make()
        let tracks = provider.sampleTracks(3)
        player.play(tracks)
        player.next()
        #expect(player.current?.id == tracks[1].id)
        player.previous()
        #expect(player.current?.id == tracks[0].id)
    }

    @Test func shuffleKeepsCurrentAndRestoresOrder() async throws {
        let (player, provider) = make()
        let tracks = provider.sampleTracks(10)
        player.play(tracks)
        player.shuffle = true
        #expect(player.current?.id == tracks[0].id)
        #expect(player.queue.count == 10)
        player.shuffle = false
        #expect(player.queue.map(\.track.id) == tracks.map(\.id))
    }

    @Test func autoplayExtendsFromMockRadioWithoutDuplicates() async throws {
        let (player, provider) = make()
        player.autoplay = true
        let seeds = provider.sampleTracks(2)
        player.play(seeds)
        await player.settle()
        // Up Next had fewer than 2 entries, so radio was fetched right away.
        let radio = try await provider.radio(seed: seeds[1])
        let expected = Set(radio.map(\.id)).subtracting(seeds.map(\.id)).count
        #expect(expected > 0)
        #expect(player.queue.count == 2 + min(expected, 25))
        #expect(Set(player.queue.map(\.track.id)).count == player.queue.count)
        #expect(player.queue.dropFirst(2).allSatisfy { $0.isAutoplay })
        #expect(player.queue.last?.context == .autoplay)
    }
}

/// Queue behavior with a scriptable engine, for failure, race and engine-call assertions.
@MainActor
struct PlayerControllerTests {
    let scheduler = ManualScheduler()

    func make(autoplay: Bool = false) -> (PlayerController, FakeProvider) {
        let player = PlayerController(scheduler: scheduler)
        let provider = FakeProvider()
        player.register(provider)
        player.autoplay = autoplay
        return (player, provider)
    }

    // MARK: play

    @Test func playSkipsUnplayableStartTrack() async {
        let (player, _) = make()
        var tracks = makeTracks(5)
        tracks[2].isPlayable = false
        player.play(tracks, startAt: 2)
        #expect(player.current?.id == tracks[3].id)
        #expect(player.queue.count == 4)
    }

    @Test func playWithDuplicateTracksStartsAtExactIndex() async {
        let (player, _) = make()
        let t = makeTracks(1)[0]
        var second = t
        second.title = "The second one"
        player.play([t, second, t], startAt: 1)
        #expect(player.currentIndex == 0)
        #expect(player.current?.title == second.title)
        #expect(player.previousEntries.isEmpty)
        #expect(Set(player.queue.map(\.uid)).count == 3)
    }

    @Test func playIgnoresAllUnplayable() async {
        let (player, _) = make()
        var tracks = makeTracks(2)
        tracks[0].isPlayable = false
        tracks[1].isPlayable = false
        player.play(tracks)
        #expect(player.queue.isEmpty)
        #expect(player.state == .idle)
    }

    @Test func playLoadsTrackAndPreparesNext() async {
        let (player, provider) = make()
        let tracks = makeTracks(3)
        player.play(tracks)
        await player.settle()
        #expect(provider.engine.lastLoad == .init(trackID: tracks[0].id, startAt: 0, autoplay: true))
        #expect(provider.engine.lastPrepared == tracks[1].id)
        #expect(player.state == .playing)
    }

    // MARK: context

    @Test func contextLabelFollowsTheCurrentEntry() async {
        let (player, _) = make()
        let album = Album(providerID: "al1", provider: .youtubeMusic, title: "Discovery")
        player.play(makeTracks(2), from: .album(album))
        #expect(player.sourceLabel == "Playing from Discovery")
        player.playNext(makeTracks(1, prefix: "q"))
        player.next()
        #expect(player.current?.id == "youtubeMusic:q0")
        #expect(player.sourceLabel == nil)
        player.next()
        #expect(player.sourceLabel == "Playing from Discovery")
        #expect(PlaybackContext.radio(title: "Daft Punk").label == "Playing from Daft Punk Radio")
        #expect(PlaybackContext.autoplay.label == "Autoplay")
    }

    @Test func playRadioStartsWithSeedAndRadioContext() async {
        let (player, provider) = make()
        let seed = makeTracks(1, prefix: "seed")[0]
        provider.radioResult = [seed] + makeTracks(5, prefix: "r")
        await player.playRadio(seed: seed)
        #expect(player.queue.map(\.track.id) == [seed.id] + makeTracks(5, prefix: "r").map(\.id))
        #expect(player.sourceLabel == "Playing from SEED 0 Radio")
    }

    // MARK: insert / add / move / remove

    @Test func playNextStacksMostRecentFirst() async {
        let (player, _) = make()
        player.play(makeTracks(3))
        let a = makeTracks(1, prefix: "a")
        let b = makeTracks(1, prefix: "b")
        player.playNext(a)
        player.playNext(b)
        #expect(player.upNext.prefix(2).map(\.track.id) == [b[0].id, a[0].id])
        #expect(player.upNext.prefix(2).allSatisfy { $0.isUserQueued })
    }

    @Test func addToQueueGoesBeforeAutoplayEntries() async {
        let (player, provider) = make(autoplay: true)
        provider.radioResult = makeTracks(3, prefix: "r")
        player.play(makeTracks(1))
        await player.settle()
        #expect(player.queue.count == 4)
        let added = makeTracks(1, prefix: "u")
        player.addToQueue(added)
        #expect(player.queue[1].track.id == added[0].id)
        #expect(player.queue[2...].allSatisfy { $0.isAutoplay })
    }

    @Test func insertAtIndexClampsIntoUpNext() async {
        let (player, _) = make()
        let tracks = makeTracks(5)
        player.play(tracks, goingTo: 2)
        let x = makeTracks(1, prefix: "x")
        player.insert(x, at: 0)
        #expect(player.currentIndex == 2)
        #expect(player.queue[3].track.id == x[0].id)
        let y = makeTracks(1, prefix: "y")
        player.insert(y, at: 99)
        #expect(player.queue.last?.track.id == y[0].id)
        let z = makeTracks(1, prefix: "z")
        player.insert(z, atUpNextOffset: 1)
        #expect(player.upNext.map(\.track.id)[1] == z[0].id)
        #expect(player.current?.id == tracks[2].id)
    }

    @Test func insertWithEmptyQueuePlays() async {
        let (player, _) = make()
        let x = makeTracks(2, prefix: "x")
        player.insert(x, at: 5)
        #expect(player.current?.id == x[0].id)
    }

    @Test func moveKeepsCurrentEntry() async {
        let (player, _) = make()
        let tracks = makeTracks(5)
        player.play(tracks, goingTo: 1)
        // Move the current entry to the end.
        player.move(fromOffsets: IndexSet(integer: 1), toOffset: 5)
        #expect(player.current?.id == tracks[1].id)
        #expect(player.currentIndex == 4)
        // Move two entries to the front.
        player.move(fromOffsets: IndexSet([2, 3]), toOffset: 0)
        #expect(player.queue.map(\.track.id) == [tracks[3], tracks[4], tracks[0], tracks[2], tracks[1]].map(\.id))
        #expect(player.current?.id == tracks[1].id)
        // Out of range offsets are ignored.
        player.move(fromOffsets: IndexSet(integer: 42), toOffset: 0)
        #expect(player.queue.count == 5)
    }

    @Test func moveUpNextUsesUpNextOffsets() async {
        let (player, _) = make()
        let tracks = makeTracks(5)
        player.play(tracks, goingTo: 1)
        // Up Next is t2 t3 t4; move t4 to the front.
        player.moveUpNext(fromOffsets: IndexSet(integer: 2), toOffset: 0)
        #expect(player.upNext.map(\.track.id) == [tracks[4], tracks[2], tracks[3]].map(\.id))
        #expect(player.current?.id == tracks[1].id)
    }

    @Test func moveUpNextByIdentityFollowsTheEntry() async {
        let (player, _) = make()
        let tracks = makeTracks(6)
        player.play(tracks, startAt: 0)
        // Up Next is t1 t2 t3 t4 t5. A drag starts on t3 (offset 2) and means "two places later".
        let dragged = player.upNext.first { $0.track.id == tracks[3].id }!.uid
        // Playback advances before the drop: Up Next is now t2 t3 t4 t5, t3 at offset 1.
        player.next()
        #expect(player.moveUpNext(uid: dragged, by: 2))
        #expect(player.upNext.map(\.track.id) == [tracks[2], tracks[4], tracks[5], tracks[3]].map(\.id))
        // Clamped at the ends, and earlier moves work too.
        #expect(player.moveUpNext(uid: dragged, by: -10))
        #expect(player.upNext.map(\.track.id) == [tracks[3], tracks[2], tracks[4], tracks[5]].map(\.id))
        // An entry that left Up Next (it is playing now) changes nothing.
        player.next()
        let before = player.queue.map(\.uid)
        #expect(!player.moveUpNext(uid: dragged, by: 1))
        #expect(player.queue.map(\.uid) == before)
    }

    @Test func removeUpNextByIdentityAfterAdvancing() async {
        let (player, _) = make()
        let tracks = makeTracks(5)
        player.play(tracks, startAt: 0)
        let doomed = player.upNext.first { $0.track.id == tracks[3].id }!.uid
        player.next()
        player.removeUpNext([doomed], undoManager: nil)
        #expect(player.upNext.map(\.track.id) == [tracks[2], tracks[4]].map(\.id))
    }

    @Test func removeBeforeCurrentShiftsIndex() async {
        let (player, _) = make()
        let tracks = makeTracks(4)
        player.play(tracks, goingTo: 2)
        player.remove(player.queue[0].uid)
        #expect(player.currentIndex == 1)
        #expect(player.current?.id == tracks[2].id)
        player.removeUpNext(atOffsets: IndexSet(integer: 0))
        #expect(player.upNext.isEmpty)
    }

    @Test func removeCurrentAdvances() async {
        let (player, provider) = make()
        let tracks = makeTracks(3)
        player.play(tracks)
        await player.settle()
        player.remove(player.queue[0].uid)
        await player.settle()
        #expect(player.current?.id == tracks[1].id)
        #expect(provider.engine.lastLoad?.trackID == tracks[1].id)
        #expect(player.state == .playing)
    }

    @Test func removeLastCurrentEnds() async {
        let (player, provider) = make()
        let tracks = makeTracks(2)
        player.play(tracks, goingTo: 1)
        await player.settle()
        player.remove(player.queue[1].uid)
        #expect(player.state == .ended)
        #expect(provider.engine.stops >= 1)
        player.remove(player.queue[0].uid)
        #expect(player.queue.isEmpty)
        #expect(player.current == nil)
        #expect(player.state == .idle)
    }

    @Test func clearUpNextKeepsHistoryAndCurrent() async {
        let (player, _) = make()
        player.play(makeTracks(5), goingTo: 2)
        player.clearUpNext()
        #expect(player.queue.count == 3)
        #expect(player.currentIndex == 2)
    }

    /// A queue of: the current song, one song queued with Play Next, the rest of the album, then autoplay's songs.
    private func queueWithAutoplay() async -> (PlayerController, FakeProvider) {
        let (player, provider) = make(autoplay: true)
        provider.radioResult = makeTracks(3, prefix: "r")
        player.play(makeTracks(2))
        await player.settle()
        player.playNext(makeTracks(1, prefix: "x"))
        return (player, provider)
    }

    @Test func clearUpNextLeavesAutoplay() async {
        let (player, provider) = await queueWithAutoplay()
        #expect(player.queue.map(\.track.providerID) == ["t0", "x0", "t1", "r0", "r1", "r2"])
        let loads = provider.engine.loads.count
        let cleared = player.clearUpNext()
        #expect(cleared?.entries.map(\.track.providerID) == ["x0", "t1"])
        #expect(player.queue.map(\.track.providerID) == ["t0", "r0", "r1", "r2"])
        #expect(player.queue.dropFirst().allSatisfy { $0.isAutoplay })
        #expect(player.current?.providerID == "t0")
        #expect(provider.engine.loads.count == loads)
        // Nothing left to clear: autoplay's songs aren't Up Next.
        #expect(player.clearUpNext() == nil)
    }

    @Test func undoClearUpNextRestoresEntriesWithoutRestarting() async {
        let (player, provider) = await queueWithAutoplay()
        let before = player.queue
        let loads = provider.engine.loads.count
        let seeks = provider.engine.seeks.count
        let undo = UndoManager()
        undo.groupsByEvent = false

        undo.beginUndoGrouping()
        player.clearUpNext(undoManager: undo)
        undo.endUndoGrouping()
        #expect(player.queue.map(\.track.providerID) == ["t0", "r0", "r1", "r2"])
        #expect(undo.canUndo)
        #expect(undo.undoActionName == "Clear Up Next")

        undo.undo()
        // Same entries (uids, so the same rows), in the same order, with their flags and contexts.
        #expect(player.queue == before)
        #expect(player.queue[1].isUserQueued)
        #expect(!player.queue[2].isUserQueued && !player.queue[2].isAutoplay)
        #expect(player.current?.providerID == "t0")
        #expect(player.currentIndex == 0)
        #expect(provider.engine.loads.count == loads)
        #expect(provider.engine.seeks.count == seeks)
        #expect(player.state == .playing)

        // Redo removes those songs again; undoing that brings them back once more.
        #expect(undo.canRedo)
        #expect(undo.redoActionName == "Clear Up Next")
        undo.redo()
        #expect(player.queue.map(\.track.providerID) == ["t0", "r0", "r1", "r2"])
        undo.undo()
        #expect(player.queue == before)
    }

    @Test func clearUpNextIncludingAutoplayEmptiesEverythingAfterCurrent() async {
        let (player, _) = await queueWithAutoplay()
        player.clearUpNext(includingAutoplay: true)
        #expect(player.queue.map(\.track.providerID) == ["t0"])
    }

    @Test func undoClearUpNextIgnoresAReplacedQueue() async {
        let (player, _) = await queueWithAutoplay()
        let cleared = player.clearUpNext()
        player.play(makeTracks(2, prefix: "n"))
        let replaced = player.queue.map(\.uid)
        if let cleared { player.restoreUpNext(cleared) }
        #expect(player.queue.map(\.uid) == replaced)
    }

    @Test func undoClearUpNextKeepsSongsQueuedSince() async {
        let (player, _) = await queueWithAutoplay()
        let undo = UndoManager()
        undo.groupsByEvent = false
        undo.beginUndoGrouping()
        player.clearUpNext(undoManager: undo)
        undo.endUndoGrouping()
        player.addToQueue(makeTracks(1, prefix: "y"))
        undo.undo()
        #expect(player.queue.map(\.track.providerID) == ["t0", "x0", "t1", "y0", "r0", "r1", "r2"])
        #expect(Set(player.queue.map(\.uid)).count == player.queue.count)
    }

    @Test func undoRemoveFromQueueRestoresTheEntryInPlaceWithoutRestarting() async {
        let (player, provider) = await queueWithAutoplay()
        let before = player.queue
        let loads = provider.engine.loads.count
        let seeks = provider.engine.seeks.count
        let undo = UndoManager()
        undo.groupsByEvent = false

        // Remove a song from the middle of Up Next (t1, after the queued x0) and one of autoplay's (r1).
        let t1 = before[2], r1 = before[4]
        undo.beginUndoGrouping()
        player.removeUpNext([t1.uid], undoManager: undo)
        undo.endUndoGrouping()
        #expect(player.queue.map(\.track.providerID) == ["t0", "x0", "r0", "r1", "r2"])
        #expect(undo.undoActionName == "Remove “\(t1.track.title)”")
        undo.beginUndoGrouping()
        player.removeUpNext([r1.uid], undoManager: undo)
        undo.endUndoGrouping()
        #expect(player.queue.map(\.track.providerID) == ["t0", "x0", "r0", "r2"])

        undo.undo()
        #expect(player.queue.map(\.track.providerID) == ["t0", "x0", "r0", "r1", "r2"])
        #expect(player.queue[3] == r1)
        #expect(player.queue[3].isAutoplay)
        undo.undo()
        // Same entries (uids, flags, contexts) in the same order; the current song wasn't touched.
        #expect(player.queue == before)
        #expect(player.queue[2].uid == t1.uid)
        #expect(!player.queue[2].isUserQueued && !player.queue[2].isAutoplay)
        #expect(player.queue[1].isUserQueued)
        #expect(player.currentIndex == 0)
        #expect(provider.engine.loads.count == loads)
        #expect(provider.engine.seeks.count == seeks)
        #expect(player.state == .playing)

        // Redo removes it again, and Undo brings it back once more.
        #expect(undo.redoActionName == "Remove “\(t1.track.title)”")
        undo.redo()
        #expect(player.queue.map(\.track.providerID) == ["t0", "x0", "r0", "r1", "r2"])
        undo.undo()
        #expect(player.queue == before)
    }

    @Test func removingTheCurrentSongStillAdvancesWithoutUndo() async {
        let (player, _) = await queueWithAutoplay()
        let undo = UndoManager()
        undo.groupsByEvent = false
        let current = player.queue[0]
        undo.beginUndoGrouping()
        player.removeUpNext([current.uid], undoManager: undo)
        undo.endUndoGrouping()
        #expect(player.current?.providerID == "x0")
        #expect(!player.queue.contains { $0.uid == current.uid })
    }

    // MARK: transport

    @Test func previousRestartsAfterThreeSeconds() async {
        let (player, provider) = make()
        let tracks = makeTracks(3)
        player.play(tracks, goingTo: 1)
        await player.settle()
        provider.engine.play(until: 10)
        player.previous()
        #expect(player.current?.id == tracks[1].id)
        #expect(provider.engine.seeks.last == 0)
        player.previous()
        #expect(player.current?.id == tracks[0].id)
        player.previous()
        #expect(player.current?.id == tracks[0].id)
    }

    @Test func skipWhilePausedPlays() async {
        let (player, provider) = make()
        let tracks = makeTracks(3)
        player.play(tracks)
        await player.settle()
        player.pause()
        #expect(player.state == .paused)
        player.next()
        await player.settle()
        #expect(provider.engine.lastLoad == .init(trackID: tracks[1].id, startAt: 0, autoplay: true))
        #expect(player.state == .playing)
        player.pause()
        player.previous()
        await player.settle()
        #expect(provider.engine.lastLoad == .init(trackID: tracks[0].id, startAt: 0, autoplay: true))
        #expect(player.state == .playing)
    }

    @Test func finishAdvancesAndPlays() async {
        let (player, provider) = make()
        let tracks = makeTracks(2)
        player.play(tracks)
        await player.settle()
        provider.engine.finish()
        await player.settle()
        #expect(player.current?.id == tracks[1].id)
        #expect(provider.engine.lastLoad?.autoplay == true)
    }

    @Test func endOfQueueStopsAndResumeRestarts() async {
        let (player, provider) = make()
        let tracks = makeTracks(2)
        player.play(tracks, goingTo: 1)
        await player.settle()
        provider.engine.finish()
        #expect(player.state == .ended)
        #expect(provider.engine.stops == 1)
        #expect(player.isPlaying == false)
        player.togglePlayPause()
        await player.settle()
        #expect(player.current?.id == tracks[0].id)
        #expect(player.state == .playing)
    }

    @Test func repeatAllWraps() async {
        let (player, provider) = make()
        let tracks = makeTracks(2)
        player.repeatMode = .all
        player.play(tracks, goingTo: 1)
        await player.settle()
        #expect(provider.engine.lastPrepared == tracks[0].id)
        provider.engine.finish()
        await player.settle()
        #expect(player.currentIndex == 0)
        player.next()
        player.next()
        #expect(player.currentIndex == 0)
    }

    @Test func repeatOneReplaysOnFinishButNextAdvances() async {
        let (player, provider) = make()
        let tracks = makeTracks(3)
        player.play(tracks)
        await player.settle()
        player.repeatMode = .one
        #expect(provider.engine.lastPrepared == .some(nil))
        provider.engine.play(until: 50)
        provider.engine.finish()
        await player.settle()
        #expect(player.current?.id == tracks[0].id)
        #expect(provider.engine.loads.count == 1)
        #expect(provider.engine.seeks.last == 0)
        #expect(player.currentTime == 0)
        player.next()
        await player.settle()
        #expect(player.current?.id == tracks[1].id)
        // The listener moved on: Repeat One was about the last song.
        #expect(player.repeatMode == .off)
    }

    @Test func choosingAnotherSongEndsRepeatOne() async {
        let (player, _) = make()
        let tracks = makeTracks(4)
        player.play(tracks)
        await player.settle()
        player.repeatMode = .one
        player.jump(to: player.queue[3].uid)
        await player.settle()
        #expect(player.repeatMode == .off)
        player.repeatMode = .one
        player.previous()
        await player.settle()
        #expect(player.repeatMode == .off)
        player.repeatMode = .one
        player.play(tracks, startAt: 2)
        await player.settle()
        #expect(player.repeatMode == .off)
        // Repeat All is about the queue and stays.
        player.repeatMode = .all
        player.next()
        await player.settle()
        #expect(player.repeatMode == .all)
    }

    @Test func seekClampsToDuration() async {
        let (player, provider) = make()
        player.play(makeTracks(1, duration: 100))
        await player.settle()
        player.seek(to: 500)
        #expect(player.currentTime == 100)
        player.skip(by: -250)
        #expect(player.currentTime == 0)
        #expect(provider.engine.seeks == [100, 0])
    }

    // MARK: shuffle

    @Test func shuffleKeepsHistoryAndCurrent() async {
        let (player, _) = make()
        let tracks = makeTracks(12)
        player.play(tracks, goingTo: 4)
        let history = player.previousEntries.map(\.uid)
        player.shuffle = true
        #expect(player.previousEntries.map(\.uid) == history)
        #expect(player.current?.id == tracks[4].id)
        #expect(Set(player.upNext.map(\.track.id)) == Set(tracks[5...].map(\.id)))
        player.shuffle = false
        #expect(player.queue.map(\.track.id) == tracks.map(\.id))
    }

    @Test func shuffleOffGoesOnAfterTheCurrentSongInTheListsOrder() async {
        let (player, provider) = make()
        let tracks = makeTracks(10)
        player.play(tracks, shuffled: true)
        player.next()
        player.next()
        await player.settle()
        let now = player.current!
        let at = tracks.firstIndex(of: now)!
        let heard = Set(player.previousEntries.map(\.track.id))
        let loads = provider.engine.loads.count
        player.shuffle = false
        // The whole list is back in its order; the song that plays goes on, and the one after it in the list is next. Songs
        // before it that weren't heard yet follow after the list's end.
        let before = tracks[..<at].filter { heard.contains($0.id) }, waiting = tracks[..<at].filter { !heard.contains($0.id) }
        let expected = before + tracks[at...] + waiting
        #expect(player.queue.map(\.track.id) == expected.map(\.id))
        #expect(player.current?.id == now.id)
        #expect(player.currentIndex == before.count)
        await player.settle()
        #expect(provider.engine.loads.count == loads)
        let following = player.currentIndex! + 1
        #expect(provider.engine.lastPrepared == .some(following < expected.count ? expected[following].id : nil))
    }

    @Test func shuffleOffKeepsWhatWasQueuedNextAndWhatWasHeardBehind() async {
        let (player, _) = make()
        let tracks = makeTracks(6)
        player.play(tracks, startAt: 2, shuffled: true)
        let heard = makeTracks(1, prefix: "h")
        player.playNext(heard)
        player.next()
        player.next()
        let waiting = makeTracks(1, prefix: "q")
        player.playNext(waiting)
        let now = player.current!
        player.shuffle = false
        let at = tracks.firstIndex(of: now)!
        // The first one was heard: it lies behind where the list has it before the current one, else it plays again.
        let first = at > 2 ? [tracks[2]] : []
        let expected: [Track] = first + heard + [now] + waiting + Array(tracks[(at + 1)...]) + tracks[..<at].filter { !first.contains($0) }
        #expect(player.queue.map(\.track.id) == expected.map(\.id))
        #expect(player.current?.id == now.id)
    }

    @Test func shufflePinsPlayNextAndKeepsAutoplayLast() async {
        let (player, provider) = make(autoplay: true)
        provider.radioResult = makeTracks(3, prefix: "r")
        let album = makeTracks(10, prefix: "c")
        // Reach the end so autoplay appends radio, then go back to the start of the album.
        player.play(album, goingTo: 9)
        await player.settle()
        #expect(player.queue.count == 13)
        player.jump(to: player.queue[0].uid)
        await player.settle()
        let pinned = makeTracks(2, prefix: "p")
        player.playNext(pinned)

        player.shuffle = true
        #expect(player.upNext.prefix(2).map(\.track.id) == pinned.map(\.id))
        #expect(Set(player.upNext.dropFirst(2).prefix(9).map(\.track.id)) == Set(album.dropFirst().map(\.id)))
        #expect(player.queue.suffix(3).allSatisfy { $0.isAutoplay })

        // Play Next while shuffled lands next and stays next after unshuffle.
        let x = makeTracks(1, prefix: "x")
        player.playNext(x)
        player.shuffle = false
        #expect(player.upNext.map(\.track.id) == x.map(\.id) + pinned.map(\.id) + album.dropFirst().map(\.id) + makeTracks(3, prefix: "r").map(\.id))
    }

    @Test func playShuffledPutsChosenTrackFirst() async {
        let (player, _) = make()
        let tracks = makeTracks(20)
        player.play(tracks, startAt: 7, shuffled: true)
        #expect(player.currentIndex == 0)
        #expect(player.current?.id == tracks[7].id)
        #expect(player.shuffle)
        #expect(Set(player.queue.map(\.track.id)) == Set(tracks.map(\.id)))
        // A new play keeps shuffle on unless told otherwise.
        player.play(makeTracks(5, prefix: "n"), startAt: 0)
        #expect(player.shuffle)
        player.play(makeTracks(5, prefix: "m"), shuffled: false)
        #expect(!player.shuffle)
        #expect(player.current?.id == "youtubeMusic:m0")
    }

    @Test func shuffleWithoutAChosenSongStartsAnywhere() async {
        let (player, _) = make()
        let tracks = makeTracks(20)
        var first: Set<String> = []
        for _ in 0..<40 {
            player.play(tracks, shuffled: true)
            first.insert(player.current!.id)
        }
        #expect(first.count > 1)
    }

    // MARK: later pages

    @Test func laterPagesBelongToTheList() async {
        let (player, _) = make()
        let all = makeTracks(30)
        let list = PlaybackContext(kind: .playlist, title: "List")
        player.play(Array(all[..<10]), from: list)
        let queued = makeTracks(1, prefix: "q")
        player.addToQueue(queued)
        player.appendToContext(Array(all[10..<20]), from: list)
        player.appendToContext(Array(all[20...]), from: list)
        #expect(player.queue.map(\.track.id) == (all + queued).map(\.id))
        #expect(player.queue.dropLast().allSatisfy { !$0.isUserQueued && !$0.isAutoplay && $0.context == list })
        // So shuffle mixes all of them, and off again they are back in order.
        player.shuffle = true
        #expect(player.upNext.prefix(9).map(\.track.id) != all[1..<10].map(\.id))
        player.shuffle = false
        #expect(player.queue.filter { !$0.isUserQueued }.map(\.track.id) == all.map(\.id))
    }

    @Test func laterPagesAreShuffledInAndSortedBack() async {
        let (player, _) = make()
        let all = makeTracks(60)
        player.play(Array(all[..<20]), startAt: 3, shuffled: true)
        let next = player.upNext.first!.track
        player.appendToContext(Array(all[20..<40]))
        player.appendToContext(Array(all[40...]))
        #expect(player.current?.id == all[3].id)
        #expect(player.upNext.first?.track == next)
        #expect(Set(player.queue.map(\.track.id)) == Set(all.map(\.id)))
        #expect(player.queue.suffix(40).map(\.track.id) != all[20...].map(\.id))
        player.shuffle = false
        // From the current song on, then the front, which wasn't heard.
        #expect(player.queue.map(\.track.id) == (all[3...] + all[..<3]).map(\.id))
        #expect(player.currentIndex == 0)
    }

    // MARK: Stations of songs another service plays (the Main Service)

    /// Only This Service is YouTube Music, the copies as the app looks for them.
    private func makeFromYouTube(_ copy: @escaping @MainActor (Track) async throws -> Track?) -> (PlayerController, youtube: FakeProvider, spotify: FakeProvider) {
        let player = PlayerController(), youtube = FakeProvider(), spotify = FakeProvider(id: .spotify)
        player.register(youtube)
        player.register(spotify)
        player.autoplay = false
        player.playsElsewhere = { $0.provider == .spotify }
        player.playsItself = { _ in true }
        player.substitute = { track, _ in (try? await copy(track)) ?? nil }
        player.standInAhead = { next, _ in try await copy(next) }
        return (player, youtube, spotify)
    }

    private func standIn(_ song: Track) -> Track {
        var copy = Track(providerID: "yt-" + song.providerID, provider: .youtubeMusic, title: song.title, artists: song.artists, duration: song.duration)
        copy.extra = ["substituteFor": song.id, "substituteFrom": song.provider.rawValue]
        return copy
    }

    @Test func autoplayAsksTheServiceTheLastSongPlaysFrom() async {
        let (player, youtube, spotify) = makeFromYouTube {
            // A search takes a while: the last song isn't its copy yet when Autoplay asks.
            try await Task.sleep(for: .milliseconds(30))
            return self.standIn($0)
        }
        player.autoplay = true
        let last = makeTracks(1, prefix: "s", provider: .spotify)[0]
        // The copy leads its own radio, called and timed as YouTube has it: not once more after the song it plays for.
        youtube.radioResult = [Track(providerID: "yt-s0", provider: .youtubeMusic, title: "Official Upload", artists: last.artists, duration: 240)] + makeTracks(3, prefix: "r")
        spotify.radioResult = makeTracks(3, prefix: "x", provider: .spotify)
        player.play(makeTracks(1) + [last])
        #expect(await waitUntil { player.queue.contains(where: \.isAutoplay) })
        #expect(youtube.radioCalls == ["youtubeMusic:yt-s0"])
        #expect(spotify.radioCalls.isEmpty)
        #expect(player.queue.filter(\.isAutoplay).map(\.track.id) == ["youtubeMusic:r0", "youtubeMusic:r1", "youtubeMusic:r2"])
    }

    @Test func aSongWithoutACopyHasItsOwnServicesRadio() async {
        let (player, youtube, spotify) = makeFromYouTube { _ in nil }
        let seed = makeTracks(1, prefix: "s", provider: .spotify)[0]
        spotify.radioResult = makeTracks(2, prefix: "x", provider: .spotify)
        await player.playRadio(seed: seed)
        #expect(spotify.radioCalls.first == seed.id)
        #expect(youtube.radioCalls.isEmpty)
        #expect(player.queue.count == 3)
    }

    @Test func aStationKeepsTheSongAndTakesItsCopys() async throws {
        let (player, youtube, spotify) = makeFromYouTube { self.standIn($0) }
        let seed = makeTracks(1, prefix: "s", provider: .spotify)[0]
        youtube.radioResult = [standIn(seed)] + makeTracks(3, prefix: "r")
        #expect(try await player.station(for: seed).map(\.providerID) == ["r0", "r1", "r2"])
        await player.playRadio(seed: seed)
        #expect(player.queue.map(\.track.chosen.providerID) == ["s0", "r0", "r1", "r2"])
        #expect(spotify.radioCalls.isEmpty)
        // No connection is no answer: its own service isn't asked in its place.
        player.standInAhead = { _, _ in throw URLError(.notConnectedToInternet) }
        await #expect(throws: URLError.self) { try await player.station(for: seed) }
        #expect(spotify.radioCalls.isEmpty)
    }

    @Test func discoverAsksTheSongsThatPlayFromTheirOwnServiceFirst() async {
        let (player, youtube, spotify) = makeFromYouTube { self.standIn($0) }
        let own = makeTracks(1, prefix: "y")[0]
        // Nothing is looked for ahead yet.
        let elsewhere = player.playsElsewhere
        player.playsElsewhere = nil
        player.play(makeTracks(20, prefix: "s", provider: .spotify) + [own], startAt: 0, shuffled: true)
        await player.settle()
        player.playsElsewhere = elsewhere
        player.shuffleMode = .discover
        #expect(await waitUntil { youtube.radioCalls.count > 1 })
        #expect(youtube.radioCalls.first == own.id)
        #expect(youtube.radioCalls.dropFirst().first?.hasPrefix("youtubeMusic:yt-s") == true)
        #expect(spotify.radioCalls.isEmpty)
    }

    @Test func aSongThatPlaysFromItsOwnServiceAfterAllHasItsStation() async {
        // Only the other service doesn't answer: the song plays, so the music has to go on after it.
        let (player, youtube, spotify) = makeFromYouTube { _ in throw URLError(.timedOut) }
        player.autoplay = true
        spotify.radioResult = makeTracks(3, prefix: "x", provider: .spotify)
        player.play(makeTracks(1, prefix: "s", provider: .spotify))
        await player.settle()
        #expect(player.current?.id == "spotify:s0")
        player.next()
        #expect(await waitUntil { player.current?.id == "spotify:x0" })
        #expect(youtube.radioCalls.isEmpty)
    }

    @Test func discoverAsksForASongsStationOnce() async {
        let (player, youtube, _) = makeFromYouTube {
            // The first station is asked for while the song playing isn't its copy yet; the copy is the same song later.
            try await Task.sleep(for: .milliseconds(30))
            return self.standIn($0)
        }
        player.play(makeTracks(20, prefix: "s", provider: .spotify), startAt: 0, shuffled: true)
        player.shuffleMode = .discover
        #expect(await waitUntil { youtube.radioCalls.count > 2 })
        #expect(Set(youtube.radioCalls).count == youtube.radioCalls.count)
    }

    @Test func picksAndMovesAreCounted() async {
        let (player, _) = make()
        player.play(makeTracks(4))
        let picks = player.pickCount, moves = player.moveCount
        player.next()
        #expect(player.pickCount == picks)
        #expect(player.moveCount == moves + 1)
        player.jump(to: player.queue[0].uid)
        #expect(player.pickCount == picks + 1)
        player.playNow(makeTracks(1, prefix: "n")[0])
        #expect(player.pickCount == picks + 2)
        let before = player.moveCount
        player.addToQueue(makeTracks(2, prefix: "q"))
        player.pause()
        #expect(player.moveCount == before)
    }

    // MARK: nothing unheard before the current song

    /// As the listener sees it: a tap far down in a playlist, and the rest of its songs after it.
    @Test func aListStartedFurtherDownGoesOnWithItsRestAndThenItsFront() async {
        let (player, provider) = make(autoplay: true)
        provider.radioResult = makeTracks(2, prefix: "r")
        let tracks = makeTracks(6)
        player.play(tracks, startAt: 3)
        await player.settle()
        #expect(player.previousEntries.isEmpty && player.entryBefore == nil)
        #expect(player.upNext.map(\.track.id) == [4, 5, 0, 1, 2].map { tracks[$0].id })
        // Previous starts the song again; nothing lies before it.
        provider.engine.play(until: 2)
        player.previous()
        #expect(player.current?.id == tracks[3].id && player.currentTime == 0)
        // Every song plays once, and only what was heard lies behind. Autoplay comes after the whole list.
        for song in [4, 5, 0, 1, 2] {
            let heard = player.queue[...player.currentIndex!].map(\.uid)
            if song != 2 { #expect(!player.queue.contains { $0.isAutoplay }) }
            player.next()
            await player.settle()
            #expect(player.current?.id == tracks[song].id)
            #expect(player.previousEntries.map(\.uid) == heard)
        }
        player.next()
        await player.settle()
        #expect(player.current?.id == "youtubeMusic:r0")
    }

    @Test func theSleepTimerAtTheEndOfTheListWaitsForItsFrontToo() async {
        let (player, provider) = make()
        let tracks = makeTracks(3)
        player.play(tracks, startAt: 2)
        await player.settle()
        player.setSleepTimerEndOfList()
        for song in 0..<2 {
            provider.engine.finish()
            await player.settle()
            #expect(player.current?.id == tracks[song].id && player.state == .playing)
        }
        provider.engine.finish()
        await player.settle()
        #expect(player.state == .ended)
    }

    @Test func aJumpTakesNothingBehind() async {
        let (player, provider) = make(autoplay: true)
        provider.radioResult = makeTracks(3, prefix: "r")
        let tracks = makeTracks(6)
        player.play(tracks)
        player.next()
        let mine = makeTracks(1, prefix: "mine")
        player.playNext(mine)
        await player.settle()
        var told = 0
        player.addChangeHandler { if $0 == .queue { told += 1 } }
        let target = player.queue[5].uid, asked = player.jumped(to: target)
        #expect(asked?.index == 2)
        #expect(told == 0 && player.currentIndex == 1)
        player.jump(to: target)
        await player.settle()
        // Next what was put next by hand, then the rest of the list, then what the jump skipped.
        #expect(player.queue.map(\.track.id) == [tracks[0], tracks[1], tracks[4], mine[0], tracks[5], tracks[2], tracks[3]].map(\.id))
        #expect(player.queue == asked?.queue)
        #expect(player.currentIndex == 2 && player.current?.id == tracks[4].id)
        #expect(provider.engine.lastPrepared == mine[0].id)
        #expect(told > 0)
        // Previous goes to the song heard before. Going back moves nothing.
        player.previous()
        #expect(player.current?.id == tracks[1].id)
        let order = player.queue.map(\.uid)
        player.jump(to: order[0])
        await player.settle()
        #expect(player.queue.map(\.uid) == order && player.currentIndex == 0)
        #expect(player.jumped(to: UUID()) == nil)
    }

    /// Another device gets the same order; the queue here stays.
    @Test func aJumpIntoAutoplaysSongsKeepsTheListBeforeThem() async {
        let (player, provider) = make(autoplay: true)
        provider.radioResult = makeTracks(3, prefix: "r")
        player.play(makeTracks(2))
        await player.settle()
        #expect(player.queue.map(\.track.providerID) == ["t0", "t1", "r0", "r1", "r2"])
        let there = player.jumped(to: player.queue[3].uid)
        #expect(there?.queue.map(\.track.providerID) == ["t0", "r1", "t1", "r2", "r0"])
        #expect(player.queue.map(\.track.providerID) == ["t0", "t1", "r0", "r1", "r2"])
        player.jump(to: player.queue[3].uid)
        await player.settle()
        #expect(player.queue.prefix(5).map(\.track.providerID) == ["t0", "r1", "t1", "r2", "r0"])
    }

    @Test func laterPagesGoBeforeTheFrontOfTheList() async {
        let (player, _) = make()
        let all = makeTracks(9)
        player.play(Array(all[..<4]), startAt: 2)
        player.addToQueue(makeTracks(1, prefix: "q"))
        player.appendToContext(Array(all[4..<6]))
        #expect(player.queue.map(\.track.providerID) == ["t2", "t3", "t4", "t5", "t0", "t1", "q0"])
        // Songs a jump skipped wait there too.
        player.jump(to: player.queue[3].uid)
        #expect(player.queue.map(\.track.providerID) == ["t2", "t5", "t0", "t1", "q0", "t3", "t4"])
        player.appendToContext([all[6]])
        #expect(player.queue.map(\.track.providerID) == ["t2", "t5", "t6", "t0", "t1", "q0", "t3", "t4"])
        // One the listener moves by hand is where they want it: pages keep to the ones after it.
        player.moveUpNext(uid: player.queue[3].uid, by: -1)
        player.appendToContext([all[7]])
        #expect(player.queue.map(\.track.providerID) == ["t2", "t5", "t0", "t6", "t7", "t1", "q0", "t3", "t4"])
        // The front is reached: the list goes on after its last song that waits.
        for _ in 0..<7 { player.next() }
        #expect(player.current?.providerID == "t4")
        player.addToQueue(makeTracks(1, prefix: "z"))
        player.appendToContext([all[8]])
        #expect(player.upNext.map(\.track.providerID) == ["z0", "t8"])
        // Another list knows nothing of it.
        player.play(Array(all[..<2]))
        player.appendToContext([all[2]])
        #expect(player.queue.map(\.track.providerID) == ["t0", "t1", "t2"])
        await player.settle()
    }

    /// Another device sends a long list's later songs on by `queueAdd`: they count as added by hand there, and the songs after
    /// the picked one follow it all the same.
    @Test(arguments: [
        (jumps: [50], order: [0...0, 50...299, 1...49], at: 1),
        ([130], [0...0, 130...299, 1...129], 1),
        // From inside that part: the rest of it, its skipped songs, then the front.
        ([130, 200], [0...0, 130...130, 200...299, 131...199, 1...129], 2),
        ([50, 130], [0...0, 50...50, 130...299, 1...49, 51...129], 2),
    ] as [(jumps: [Int], order: [ClosedRange<Int>], at: Int)])
    func aJumpInALongListThatAnotherDeviceSentOn(jumps: [Int], order: [ClosedRange<Int>], at: Int) async {
        let (player, _) = make()
        let songs = makeTracks(300)
        player.load(songs[..<100].map { QueueEntry(track: $0, origin: "playlist") }, at: 0, position: 0, shuffle: false, repeatMode: .off, autoplay: true)
        player.addToQueue(Array(songs[100..<200]))
        player.addToQueue(Array(songs[200...]))
        for song in jumps {
            let uid = player.queue.first { $0.track.id == songs[song].id }!.uid
            let there = player.jumped(to: uid)
            player.jump(to: uid)
            #expect(player.queue == there?.queue && player.currentIndex == there?.index)
        }
        #expect(player.queue.map(\.track.id) == order.flatMap { $0 }.map { songs[$0].id })
        #expect(player.currentIndex == at)
        await player.settle()
    }

    /// The song is picked while the list's later songs still come from the other device: they go before the skipped ones. What
    /// the listener adds on this device goes to the end as ever.
    @Test func theRestOfAListSentOnAfterAJumpFollowsThePickedSong() async {
        let (player, _) = make()
        let songs = makeTracks(300), mine = makeTracks(1, prefix: "x"), other = makeTracks(2, prefix: "y")
        player.load(songs[..<100].map { QueueEntry(track: $0, origin: "playlist") }, at: 0, position: 0, shuffle: false, repeatMode: .off, autoplay: true)
        player.jump(to: player.queue[60].uid)
        player.addSent(Array(songs[100..<200]))
        player.addToQueue(mine)
        player.addSent(Array(songs[200...]))
        let expected: [Track] = [songs[0]] + Array(songs[60...]) + Array(songs[1..<60]) + mine
        #expect(player.queue.map(\.track.id) == expected.map(\.id))
        #expect(player.currentIndex == 1)
        // While shuffling the skipped ones stand anywhere: to the end.
        player.shuffle = true
        player.addSent([other[0]])
        #expect(player.queue.last?.track.id == other[0].id)
        // Nothing skipped: where Add to Queue puts them.
        player.play(Array(songs[..<2]), shuffled: false)
        player.addToQueue(mine)
        player.addSent([other[0]])
        #expect(player.queue.map(\.track.providerID) == ["t0", "t1", "x0", "y0"])
        player.clearQueue()
        player.addSent(other)
        #expect(player.queue.map(\.track.providerID) == ["y0", "y1"] && player.currentIndex == 0)
        await player.settle()
    }

    /// A song from the list's front picked while shuffling: in order again, the front's songs after it are the ones that follow,
    /// and a later page stands behind the list, before the rest of the front.
    @Test func aPageAfterShuffleWentOffInTheFront() async {
        let (player, _) = make()
        let songs = makeTracks(120)
        player.play(Array(songs[..<100]), startAt: 90, shuffled: false)
        player.shuffle = true
        player.jump(to: player.queue.first { $0.track.id == songs[40].id }!.uid)
        player.shuffle = false
        player.appendToContext(Array(songs[100...]))
        let expected: [Track] = [songs[90]] + Array(songs[40..<90]) + Array(songs[91...]) + Array(songs[..<40])
        #expect(player.queue.map(\.track.id) == expected.map(\.id))
        #expect(player.currentIndex == 1)
        // The front's first song: all of it follows, and the list ends behind it.
        player.play(Array(songs[..<4]), startAt: 2, shuffled: false)
        player.shuffle = true
        player.jump(to: player.queue.first { $0.track.id == songs[0].id }!.uid)
        player.shuffle = false
        player.appendToContext(makeTracks(1, prefix: "p"))
        #expect(player.queue.map(\.track.providerID) == ["t2", "t0", "t1", "t3", "p0"])
        await player.settle()
    }

    @Test func aJumpIntoAnAlbumAddedByHandGoesOnInTheAlbum() async {
        let (player, _) = make()
        let list = makeTracks(4), album = PlaybackContext(kind: .album, id: "A", title: "Album", provider: .youtubeMusic)
        player.play(Array(list[..<3]))
        player.addToQueue(makeTracks(6, prefix: "a"), from: album)
        player.jump(to: player.queue[6].uid)
        #expect(player.queue.map(\.track.providerID) == ["t0", "a3", "a4", "a5", "t1", "t2", "a0", "a1", "a2"])
        #expect(player.currentIndex == 1 && player.currentContext == album)
        // The list's next page waits behind the album.
        player.appendToContext([list[3]])
        #expect(player.queue.map(\.track.providerID) == ["t0", "a3", "a4", "a5", "t3", "t1", "t2", "a0", "a1", "a2"])
        // Put next, its skipped songs come before the list goes on.
        player.play(Array(list[..<3]))
        player.playNext(makeTracks(4, prefix: "a"), from: album)
        player.jump(to: player.queue[3].uid)
        #expect(player.queue.map(\.track.providerID) == ["t0", "a2", "a3", "a0", "a1", "t1", "t2"])
        await player.settle()
    }

    /// Picked from the list's front, its songs go on from there; a page that comes then isn't put in between.
    @Test func aPageAfterAJumpIntoTheFrontGoesBehindIt() async {
        let (player, _) = make()
        let songs = makeTracks(10), page = makeTracks(2, prefix: "p")
        player.play(songs, startAt: 7)
        player.jump(to: player.queue[5].uid)
        #expect(player.queue.map(\.track.providerID) == ["t7", "t2", "t3", "t4", "t5", "t6", "t8", "t9", "t0", "t1"])
        player.appendToContext(page)
        #expect(player.queue.map(\.track.providerID) == ["t7", "t2", "t3", "t4", "t5", "t6", "t8", "t9", "p0", "p1", "t0", "t1"])
        // The front's first song, right behind the list's last: nothing is skipped, and it counts as picked too.
        player.play(songs, startAt: 9)
        player.jump(to: player.queue[1].uid)
        player.appendToContext(page)
        #expect(player.queue.map(\.track.providerID) == ["t9"] + (0..<9).map { "t\($0)" } + ["p0", "p1"])
        // Reached by itself: the same.
        player.play(songs, startAt: 9)
        player.next()
        player.appendToContext(page)
        #expect(player.upNext.map(\.track.providerID) == (1..<9).map { "t\($0)" } + ["p0", "p1"])
        await player.settle()
    }

    /// However the front is reached, nothing that comes later goes right behind the song that plays.
    @Test(arguments: ["next", "end", "removed", "failed"])
    func theFrontGoesOnBeforeWhatComesLater(way: String) async {
        let (player, provider) = make()
        let songs = makeTracks(4)
        if way == "failed" { provider.engine.failingIDs = [songs[3].id] }
        player.play(songs, startAt: 3)
        await player.settle()
        switch way {
        case "next": player.next()
        case "end": provider.engine.finish()
        case "removed": player.remove(player.queue[0].uid)
        default: break
        }
        await player.settle()
        #expect(player.current?.providerID == "t0")
        player.appendToContext(makeTracks(1, prefix: "p"))
        player.addSent(makeTracks(2, prefix: "y"))
        #expect(player.upNext.map(\.track.providerID) == ["t1", "t2", "p0", "y0", "y1"])
        await player.settle()
    }

    /// A song of the front that was removed before the front was reached comes back as one of the list going on.
    @Test func aRemovedSongOfTheFrontComesBackIntoTheList() async throws {
        let (player, _) = make()
        player.play(makeTracks(4), startAt: 3)
        let removed = try #require(player.removeUpNext([player.queue[2].uid], undoManager: nil))
        player.next()
        player.restoreUpNext(removed)
        player.addSent(makeTracks(1, prefix: "y"))
        #expect(player.queue.map(\.track.providerID) == ["t3", "t0", "t1", "t2", "y0"])
        await player.settle()
    }

    /// A song picked from the middle of the front doesn't mark the list's end: also back before it, nothing goes in between.
    @Test func backBeforeASongPickedFromTheFront() async {
        let (player, _) = make()
        player.play(makeTracks(7), startAt: 5)
        player.jump(to: player.queue[4].uid)
        player.previous()
        #expect(player.current?.providerID == "t5")
        player.appendToContext(makeTracks(1, prefix: "p"))
        player.addSent(makeTracks(1, prefix: "y"))
        #expect(player.queue.map(\.track.providerID) == ["t5", "t2", "t3", "t4", "t6", "p0", "y0", "t0", "t1"])
        await player.settle()
    }

    /// Shuffle in between puts the songs another device sent on back like the list's own, whichever song plays, and never all
    /// of them next, in shuffled order.
    @Test(arguments: [10, 80, 200])
    func shuffleOffPutsWhatWasSentOnBackInOrder(picked: Int) async {
        let (here, _) = make(), (sent, _) = make()
        let songs = makeTracks(300)
        func jump(_ player: PlayerController, _ song: Int) { player.jump(to: player.queue.first { $0.track.id == songs[song].id }!.uid) }
        for player in [here, sent] {
            player.play(Array(songs[..<100]), startAt: 0, shuffled: false)
            jump(player, 60)
        }
        here.appendToContext(Array(songs[100...]))
        sent.addSent(Array(songs[100..<200]))
        // Some of them come while it shuffles.
        sent.shuffle = true
        sent.addSent(Array(songs[200...]))
        here.shuffle = true
        for player in [here, sent] {
            jump(player, picked)
            player.shuffle = false
        }
        var expected = [0, 60, picked]
        if picked < 60 {
            expected += Array((picked + 1)..<60) + Array(61..<300) + Array(1..<picked)
        } else {
            expected += Array((picked + 1)..<300) + Array(1..<60) + Array(61..<picked)
        }
        #expect(sent.queue.map(\.track.id) == expected.map { songs[$0].id })
        #expect(here.queue.map(\.track.id) == sent.queue.map(\.track.id))
        #expect(sent.currentIndex == 2)
        await here.settle()
        await sent.settle()
    }

    private func numbers(_ player: PlayerController) -> [Int] { player.queue.compactMap { Int($0.track.providerID.dropFirst()) } }

    private func listed(_ parts: [ClosedRange<Int>]) -> [Int] { parts.flatMap { Array($0) } }

    private func jump(_ player: PlayerController, _ song: Int) {
        player.jump(to: player.queue.first { $0.track.providerID == "t\(song)" }!.uid)
    }

    /// A picked song is followed by the rest of the playlist, whether its later songs came as pages or from another device, and
    /// wherever those stand: right behind the current song they aren't what the listener put next.
    @Test(arguments: [false, true])
    func songsSentOnAreNoneThatTheListenerPutNext(sent: Bool) async throws {
        let songs = makeTracks(300)
        func started() -> PlayerController {
            let (player, _) = make()
            player.play(Array(songs[..<100]), startAt: 0, shuffled: false)
            return player
        }
        func rest(_ player: PlayerController) {
            if sent { player.addSent(Array(songs[100...])) } else { player.appendToContext(Array(songs[100...])) }
        }
        // Into the later songs, then one from above.
        var player = started()
        rest(player)
        jump(player, 150)
        let there = try #require(player.jumped(to: player.queue.first { $0.track.providerID == "t10" }!.uid))
        jump(player, 10)
        #expect(numbers(player) == [0, 150] + Array(10...149) + Array(151...299) + Array(1...9))
        #expect(there.queue.map(\.uid) == player.queue.map(\.uid))
        // The skipped later songs stand before the list's end, those from its front behind it: what still comes goes between.
        player.addSent(makeTracks(1, prefix: "y"))
        #expect(numbers(player) == listed([0...0, 150...150, 10...149, 151...299, 0...0, 1...9]))
        await player.settle()

        // The last of the list's own songs plays, or one of the later ones: theirs come right behind it.
        for last in [99, 110] {
            player = started()
            jump(player, 60)
            rest(player)
            while player.current?.providerID != "t\(last)" { player.next() }
            jump(player, 10)
            var expected = [0] + Array(60...last)
            expected += Array(10...59) + Array((last + 1)...299) + Array(1...9)
            #expect(numbers(player) == expected)
            await player.settle()
        }
    }

    /// Shuffle mixes the songs another device sent on wherever they stand. Only what the listener put next stays.
    @Test(arguments: [10, 60])
    func shuffleMixesWhatWasSentOn(picked: Int) async {
        let (player, _) = make()
        let songs = makeTracks(300)
        player.play(Array(songs[..<100]), startAt: 0, shuffled: false)
        jump(player, picked)
        player.addSent(Array(songs[100..<200]))
        while player.current?.providerID != "t99" { player.next() }
        player.playNext(makeTracks(1, prefix: "x"))
        // One of them put next by hand counts as such.
        player.moveUpNext(fromOffsets: [50], toOffset: 1)
        player.shuffle = true
        #expect(player.upNext.prefix(2).map(\.track.providerID) == ["x0", "t149"])
        let mixed = player.upNext.dropFirst(2).map(\.track.id)
        let inOrder = (Array(100..<149) + Array(150..<200) + Array(1..<picked)).map { songs[$0].id }
        #expect(mixed.sorted() == inOrder.sorted())
        #expect(mixed.prefix(99) != inOrder.prefix(99))
        // A later page is mixed in among them, not behind them.
        player.appendToContext(Array(songs[200...]))
        #expect(player.upNext.prefix(2).map(\.track.providerID) == ["x0", "t149"])
        let page = Set(songs[200...].map(\.id))
        #expect(player.upNext.prefix(100).contains { page.contains($0.track.id) })
        await player.settle()
    }

    /// Undo after a jump: the picked song keeps the rest of the list behind it, the song comes back to those it stood with, and
    /// a later page still goes behind the list's end.
    @Test(arguments: [1, 5, 61, 70, 99])
    func undoOfARemovalAfterAJump(removed: Int) async throws {
        let (player, _) = make()
        let songs = makeTracks(120)
        player.play(Array(songs[..<100]), startAt: 0, shuffled: false)
        let taken = try #require(player.removeUpNext([player.queue[removed].uid], undoManager: nil))
        jump(player, 60)
        player.restoreUpNext(taken)
        #expect(numbers(player) == [0] + Array(60...99) + Array(1...59))
        #expect(player.currentIndex == 1)
        player.appendToContext(Array(songs[100...]))
        #expect(numbers(player) == [0] + Array(60...119) + Array(1...59))
        await player.settle()
    }

    /// A song picked from the list's front: the same order whether the later songs, as pages or sent on, come before or after
    /// it is picked.
    @Test(arguments: [false, true], [false, true])
    func theLaterSongsKeepTheirOrderWhenASongFromTheFrontIsPicked(sent: Bool, pickedFirst: Bool) async {
        let songs = makeTracks(300)
        func more(_ player: PlayerController, _ from: Int) {
            let page = Array(songs[from..<(from + 100)])
            if sent { player.addSent(page) } else { player.appendToContext(page) }
        }
        var (player, _) = make()
        player.play(Array(songs[..<100]), startAt: 90, shuffled: false)
        if pickedFirst { jump(player, 20) }
        more(player, 100)
        more(player, 200)
        if !pickedFirst { jump(player, 20) }
        #expect(numbers(player) == listed([90...90, 20...89, 91...299, 0...19]))
        await player.settle()

        // The front came about by a jump.
        (player, _) = make()
        player.play(Array(songs[..<100]), startAt: 0, shuffled: false)
        more(player, 100)
        jump(player, 150)
        if pickedFirst { jump(player, 20) }
        more(player, 200)
        if !pickedFirst { jump(player, 20) }
        #expect(numbers(player) == listed([0...0, 150...150, 20...149, 151...299, 1...19]))
        await player.settle()
    }

    private func remove(_ player: PlayerController, _ song: Int) throws -> PlayerController.ClearedUpNext {
        try #require(player.removeUpNext([player.queue.first { $0.track.providerID == "t\(song)" }!.uid], undoManager: nil))
    }

    /// Undo after a song from the front was picked: a later page goes behind the list's last song and before the front's first,
    /// also when one of those was the one removed.
    @Test(arguments: [0, 5, 19, 21, 89, 91, 99])
    func undoAfterASongFromTheFrontWasPicked(removed: Int) async throws {
        let (player, _) = make()
        let songs = makeTracks(120)
        player.play(Array(songs[..<100]), startAt: 90, shuffled: false)
        let taken = try remove(player, removed)
        jump(player, 20)
        player.restoreUpNext(taken)
        player.appendToContext(Array(songs[100...]))
        #expect(numbers(player) == listed([90...90, 20...89, 91...119, 0...19]))
        await player.settle()
    }

    /// Later songs that come while shuffling shift the places of the others, a removed one's too: Undo, then shuffle off, and it
    /// stands where it did.
    @Test(arguments: [0, 5, 70, 99], [false, true])
    func undoWhileShufflingAfterLaterSongsCame(removed: Int, sent: Bool) async throws {
        let (player, _) = make()
        let songs = makeTracks(120)
        player.play(Array(songs[..<100]), startAt: 60, shuffled: false)
        player.shuffle = true
        let taken = try remove(player, removed)
        func more(_ from: Int) {
            let page = Array(songs[from..<(from + 10)])
            if sent { player.addSent(page) } else { player.appendToContext(page) }
        }
        more(100)
        player.restoreUpNext(taken)
        let names = Dictionary(uniqueKeysWithValues: player.queue.map { ($0.uid, Int($0.track.providerID.dropFirst())) })
        let expected = listed([60...109, 0...59])
        #expect(player.snapshot().originalOrder?.map { names[$0] } == expected)
        player.shuffle = false
        #expect(numbers(player) == expected)
        more(110)
        #expect(numbers(player) == listed([60...119, 0...59]))
        await player.settle()
    }

    /// What is saved while shuffling names only songs of the queue, not a removed one.
    @Test func theSavedOrderHasNoRemovedSong() async throws {
        let (player, _) = make()
        player.play(makeTracks(6), startAt: 0, shuffled: false)
        player.shuffle = true
        _ = try remove(player, 3)
        #expect(player.snapshot().originalOrder.map(Set.init) == Set(player.queue.map(\.uid)))
        #expect(player.snapshot().originalOrder?.count == 5)
        await player.settle()
    }

    /// A song that waited behind the list's end and was removed still does after shuffle was on and off again.
    @Test(arguments: [1, 5, 59, 70], [false, true])
    func undoAfterShuffleWasOnInBetween(removed: Int, later: Bool) async throws {
        let (player, _) = make()
        let songs = makeTracks(120)
        player.play(Array(songs[..<100]), startAt: 0, shuffled: false)
        jump(player, 60)
        let taken = try remove(player, removed)
        player.shuffle = true
        player.shuffle = false
        // (Songs that came since stand between the ones around it.)
        if later { player.addSent(Array(songs[100..<110])) }
        player.restoreUpNext(taken)
        let last = later ? 109 : 99
        #expect(numbers(player) == listed([0...0, 60...last, 1...59]))
        if later { player.addSent(Array(songs[110...])) } else { player.appendToContext(Array(songs[100...])) }
        #expect(numbers(player) == listed([0...0, 60...119, 1...59]))
        await player.settle()
    }

    /// The same with Undo while it still shuffles.
    @Test func undoWhileShufflingOfASongRemovedBefore() async throws {
        let (player, _) = make()
        player.play(makeTracks(4), startAt: 0, shuffled: false)
        jump(player, 2)
        let taken = try remove(player, 1)
        player.shuffle = true
        player.restoreUpNext(taken)
        player.shuffle = false
        player.appendToContext(makeTracks(2, prefix: "p"))
        #expect(player.queue.map(\.track.providerID) == ["t0", "t2", "t3", "p0", "p1", "t1"])
        await player.settle()
    }

    /// One sent on that the listener puts next is theirs from then on; one removed and brought back is still one of the list's.
    @Test func aSentSongPutNextByHandStaysNext() async throws {
        let (player, _) = make()
        player.play(makeTracks(3), startAt: 2, shuffled: false)
        player.addSent(makeTracks(4, prefix: "y"))
        #expect(player.queue.map(\.track.providerID) == ["t2", "y0", "y1", "y2", "y3", "t0", "t1"])
        player.moveUpNext(uid: player.queue[3].uid, by: -2)
        let removed = try #require(player.removeUpNext([player.queue[4].uid], undoManager: nil))
        player.restoreUpNext(removed)
        #expect(player.queue.map(\.track.providerID) == ["t2", "y2", "y0", "y1", "y3", "t0", "t1"])
        player.shuffle = true
        player.jump(to: player.queue.first { $0.track.providerID == "t0" }!.uid)
        player.shuffle = false
        #expect(player.queue.map(\.track.providerID) == ["t2", "t0", "y2", "t1", "y0", "y1", "y3"])
        await player.settle()
    }

    /// The same page, shuffled in between or not: the same order.
    @Test(arguments: [false, true])
    func aPageAfterTheFrontWasReached(shuffles: Bool) async {
        let (player, _) = make()
        let all = makeTracks(6)
        func page() {
            if shuffles { player.shuffle = true }
            player.appendToContext(Array(all[4...]))
            if shuffles { player.shuffle = false }
        }
        player.play(Array(all[..<4]), startAt: 2)
        player.next()
        player.next()
        page()
        #expect(player.queue.map(\.track.providerID) == ["t2", "t3", "t0", "t1", "t4", "t5"])
        #expect(player.current?.providerID == "t0")
        player.play(Array(all[..<4]), startAt: 2)
        player.jump(to: player.queue[2].uid)
        page()
        #expect(player.queue.map(\.track.providerID) == ["t2", "t0", "t1", "t3", "t4", "t5"])
        #expect(player.current?.providerID == "t0")
        await player.settle()
    }

    /// A song that can't play says so where it stands, also when a jump goes past it.
    @Test func aJumpLeavesASongThatCantPlayWhereItIs() async {
        let (player, provider) = make()
        let songs = makeTracks(7)
        provider.engine.opensAhead = true
        provider.engine.failures[songs[1].id] = ProviderError.notFound
        player.play(Array(songs[..<6]))
        await player.settle()
        for _ in 0..<50 { await Task.yield() }
        let broken = player.queue[1].uid
        #expect(player.passedOver(broken) != nil)
        let there = player.jumped(to: player.queue[3].uid)
        player.jump(to: player.queue[3].uid)
        await player.settle()
        #expect(player.queue.map(\.track.providerID) == ["t0", "t1", "t3", "t4", "t5", "t2"])
        #expect(player.queue == there?.queue && player.currentIndex == 2 && there?.index == 2)
        #expect(player.passedOver(broken) != nil)
        #expect(player.entryBefore?.track.id == songs[0].id)
        // It isn't one of those behind the end either.
        player.appendToContext([songs[6]])
        #expect(player.queue.map(\.track.providerID) == ["t0", "t1", "t3", "t4", "t5", "t6", "t2"])
    }

    @Test func aPageThatCameWhileShufflingStandsBeforeTheFrontAfterwards() async {
        let (player, _) = make()
        let all = makeTracks(8)
        player.play(Array(all[..<5]), startAt: 2)
        player.shuffle = true
        player.appendToContext(Array(all[5...]))
        #expect(Set(player.queue.map(\.track.id)) == Set(all.map(\.id)))
        player.shuffle = false
        #expect(player.queue.map(\.track.providerID) == ["t2", "t3", "t4", "t5", "t6", "t7", "t0", "t1"])
        // And one after it.
        player.appendToContext(makeTracks(1, prefix: "p"))
        #expect(player.queue.map(\.track.providerID) == ["t2", "t3", "t4", "t5", "t6", "t7", "p0", "t0", "t1"])
        await player.settle()
    }

    /// Started shuffled, then in order: its front waits behind the end, and pages go before it.
    @Test func laterPagesGoBeforeWhatShuffleOffMoved() async {
        let (player, _) = make()
        let all = makeTracks(6)
        player.play(Array(all[..<4]), startAt: 2, shuffled: true)
        player.shuffle = false
        #expect(player.queue.map(\.track.providerID) == ["t2", "t3", "t0", "t1"])
        player.appendToContext(Array(all[4...]))
        #expect(player.queue.map(\.track.providerID) == ["t2", "t3", "t4", "t5", "t0", "t1"])
        await player.settle()
    }

    /// On another device the queue goes on with what is sent later: the front of the list waits here for the last page.
    @Test func theFrontOfAListFollowsItsLastPageOnAnotherDevice() async {
        let (player, _) = make()
        let all = makeTracks(8)
        var taken: [[String]] = [], more: [[String]] = []
        player.startsElsewhere = { [unowned player] songs, index, _ in
            #expect(index == 0)
            taken.append(songs.map(\.track.providerID))
            player.listTakenElsewhere()
            return true
        }
        player.moreElsewhere = { more.append($0.map(\.providerID)) }
        player.play(Array(all[..<4]), startAt: 2, shuffled: false, pagesFollow: true)
        #expect(taken.last == ["t2", "t3"])
        let list = player.startedList
        player.append(Array(all[4..<6]), to: list)
        player.append(Array(all[6...]), to: list)
        player.listEnded(list)
        player.listEnded(list)
        #expect(more == [["t4", "t5"], ["t6", "t7"], ["t0", "t1"]])
        // No pages: all of it goes at once.
        player.play(Array(all[..<4]), startAt: 2, shuffled: false)
        #expect(taken.last == ["t2", "t3", "t0", "t1"])
        player.listEnded(player.startedList)
        #expect(more.count == 3)
        // Shuffled there is no front.
        player.play(Array(all[..<4]), startAt: 2, shuffled: true, pagesFollow: true)
        #expect(taken.last?.count == 4)
        player.listEnded(player.startedList)
        #expect(more.count == 3)
        // Something else plays by now: neither the old list's front nor a new one's.
        player.play(Array(all[..<4]), startAt: 2, shuffled: false, pagesFollow: true)
        let old = player.startedList
        player.play([all[7]])
        player.listEnded(old)
        player.listEnded(player.startedList)
        #expect(more.count == 3)
    }

    /// Here the front waits in the queue from the start, whether pages come or not.
    @Test func theFrontOfAListIsThereAtOnceOnThisDevice() async {
        let (player, _) = make()
        player.startsElsewhere = { _, _, _ in false }
        player.moreElsewhere = { _ in Issue.record("sent") }
        player.play(makeTracks(4), startAt: 2, pagesFollow: true)
        #expect(player.queue.map(\.track.providerID) == ["t2", "t3", "t0", "t1"])
        player.listEnded(player.startedList)
        #expect(player.queue.count == 4)
        await player.settle()
    }

    // MARK: before the engine has the song

    @Test func seekAndPauseRightAfterATapCount() async {
        let (player, provider) = make()
        let tracks = makeTracks(2)
        player.play(tracks)
        player.seek(to: 42)
        player.pause()
        #expect(player.state == .paused)
        #expect(player.currentTime == 42)
        await player.settle()
        #expect(provider.engine.loads == [.init(trackID: tracks[0].id, startAt: 42, autoplay: false)])
        #expect(player.state == .paused)
        #expect(player.currentTime == 42)
    }

    /// A stand-in (YouTube's copy of a Spotify song, say) that arrives when the test says so.
    func makeStandIn(_ stand: Track) -> (PlayerController, FakeProvider, Gate) {
        let (player, provider) = make()
        let gate = Gate()
        player.substitute = { _, _ in
            await gate.wait()
            return stand
        }
        return (player, provider, gate)
    }

    @MainActor
    final class Gate {
        private(set) var waiting: CheckedContinuation<Void, Never>?
        func wait() async { await withCheckedContinuation { waiting = $0 } }
        func open() { waiting?.resume(); waiting = nil }
    }

    @Test func pauseAndSeekWhileAStandInIsLookedForCount() async {
        let tracks = makeTracks(2), stand = makeTracks(1, prefix: "y")[0]
        let (player, provider, gate) = makeStandIn(stand)
        provider.engine.failingIDs = [tracks[0].id]
        player.play(tracks)
        #expect(await waitUntil { gate.waiting != nil })
        player.seek(to: 30)
        player.pause()
        #expect(player.state == .paused)
        // The old engine's last words don't change that.
        provider.engine.emit(.state(.playing))
        #expect(player.state == .paused)
        gate.open()
        #expect(await waitUntil { provider.engine.loads.count == 2 })
        await player.settle()
        #expect(provider.engine.lastLoad == .init(trackID: stand.id, startAt: 30, autoplay: false))
        #expect(player.state == .paused)
    }

    @Test func playAgainWhileAStandInIsLookedForPlaysIt() async {
        let tracks = makeTracks(2), stand = makeTracks(1, prefix: "y")[0]
        let (player, provider, gate) = makeStandIn(stand)
        provider.engine.failingIDs = [tracks[0].id]
        player.play(tracks)
        #expect(await waitUntil { gate.waiting != nil })
        player.togglePlayPause()
        #expect(player.state == .paused)
        player.togglePlayPause()
        #expect(player.state == .loading)
        gate.open()
        #expect(await waitUntil { provider.engine.loads.count == 2 })
        await player.settle()
        #expect(provider.engine.lastLoad == .init(trackID: stand.id, startAt: 0, autoplay: true))
        #expect(player.state == .playing)
    }

    @Test func aStandInForASongLeftMeanwhileIsDropped() async {
        let tracks = makeTracks(3), stand = makeTracks(1, prefix: "y")[0]
        let (player, provider, gate) = makeStandIn(stand)
        provider.engine.failingIDs = [tracks[0].id]
        player.play(tracks)
        #expect(await waitUntil { gate.waiting != nil })
        player.next()
        await player.settle()
        gate.open()
        try? await Task.sleep(for: .milliseconds(50))
        #expect(player.current?.id == tracks[1].id)
        #expect(provider.engine.loads.map(\.trackID) == [tracks[0].id, tracks[1].id])
    }

    @Test func repeatOneStartsOverWhereTheEngineSays() async {
        let engine = FakeRestartingEngine()
        let player = PlayerController(scheduler: scheduler)
        player.register(EngineProvider(engine: engine))
        player.autoplay = false
        player.play(makeTracks(1))
        await player.settle()
        player.repeatMode = .one
        engine.onEvent?(.finished)
        #expect(engine.restarts == 1)
        #expect(engine.seeks.isEmpty)
        #expect(player.currentTime == 2)
        #expect(player.state == .playing)
    }

    // MARK: no connection

    static let offline = URLError(.notConnectedToInternet)

    /// The network goes, and the app says which songs play without it (`AppModel.installDownloads`).
    func goOffline(_ player: PlayerController, saved: Set<String> = []) {
        player.beforeLoad = { saved.contains($0.id) ? .play($0) : .unavailable("You're offline.") }
        player.connectionChanged(online: false)
    }

    func goOnline(_ player: PlayerController) {
        player.beforeLoad = nil
        player.connectionChanged(online: true)
    }

    /// Plays `tracks` offline; only `saved` are on the device.
    func makeOffline(_ tracks: [Track], saved: Set<Int> = [], startAt index: Int = 0) -> (PlayerController, FakeProvider) {
        let (player, provider) = make()
        let local = Set(saved.map { tracks[$0].id })
        goOffline(player, saved: local)
        player.play(tracks, startAt: index)
        return (player, provider)
    }

    @Test func offlineTheNextDownloadedSongPlays() async {
        let tracks = makeTracks(5)
        let (player, provider) = makeOffline(tracks, saved: [3])
        await player.settle()
        #expect(player.currentIndex == 3)
        #expect(player.state == .playing)
        #expect(provider.engine.loads.map(\.trackID) == [tracks[3].id])
        #expect(player.queue.count == 5)
        // Nothing after it is on the device: the next one waits its turn.
        provider.engine.finish()
        #expect(player.currentIndex == 4)
        #expect(player.isWaitingForConnection)
        #expect(player.state == .loading)
    }

    @Test func offlineWithoutADownloadedSongItWaitsAndGoesOn() async {
        let tracks = makeTracks(3)
        let (player, provider) = makeOffline(tracks, startAt: 1)
        #expect(player.currentIndex == 0)
        #expect(player.current?.id == tracks[1].id)
        #expect(player.isWaitingForConnection)
        #expect(player.state == .loading)
        #expect(provider.engine.loads.isEmpty)
        // A position chosen meanwhile counts.
        player.seek(to: 60)
        goOnline(player)
        scheduler.advance(by: ConnectionWait.settle)
        await player.settle()
        #expect(!player.isWaitingForConnection)
        #expect(player.state == .playing)
        #expect(provider.engine.loads == [.init(trackID: tracks[1].id, startAt: 60, autoplay: true)])
    }

    @Test func pausedWhileWaitingItStaysPaused() async {
        let tracks = makeTracks(3)
        let (player, provider) = makeOffline(tracks, startAt: 1)
        player.pause()
        #expect(!player.isWaitingForConnection)
        #expect(player.state == .paused)
        #expect(scheduler.pendingCount == 0)
        goOnline(player)
        scheduler.advance(by: 60)
        await player.settle()
        #expect(provider.engine.loads.isEmpty)
        #expect(player.state == .paused)
        // Play goes on with it.
        player.resume()
        await player.settle()
        #expect(provider.engine.lastLoad == .init(trackID: tracks[1].id, startAt: 0, autoplay: true))
    }

    @Test func aLongWaitEndsPaused() async {
        let (player, _) = makeOffline(makeTracks(2))
        scheduler.advance(by: ConnectionWait.limit)
        #expect(!player.isWaitingForConnection)
        #expect(player.state == .paused)
        #expect(player.currentIndex == 0)
    }

    @Test func aSongCutOffByTheNetworkGoesOnWhereItStopped() async {
        let (player, provider) = make()
        let tracks = makeTracks(3)
        player.play(tracks)
        await player.settle()
        provider.engine.play(until: 45)
        goOffline(player)
        #expect(player.state == .playing) // what is buffered still plays
        provider.engine.failMidTrack()
        #expect(player.currentIndex == 0)
        #expect(player.isWaitingForConnection)
        #expect(player.currentTime == 45)
        goOnline(player)
        scheduler.advance(by: ConnectionWait.settle)
        await player.settle()
        #expect(provider.engine.lastLoad == .init(trackID: tracks[0].id, startAt: 45, autoplay: true))
        #expect(player.state == .playing)
        // Still the same play of it: it counts for the history once, after 30 s heard in total.
        provider.engine.play(until: 60)
        #expect(player.recentlyPlayed.count == 1)
    }

    @Test func aWeakConnectionIsTriedAgainBeforeSkipping() async {
        let (player, provider) = make()
        let tracks = makeTracks(2)
        provider.engine.failures[tracks[0].id] = Self.offline
        var skipped: [String] = []
        player.onLoadFailure = { track, _ in skipped.append(track.id) }
        player.play(tracks)
        await player.settle()
        #expect(player.currentIndex == 0)
        #expect(player.isWaitingForConnection)
        #expect(skipped.isEmpty)
        // The second try gets through.
        provider.engine.failures = [:]
        scheduler.advance(by: ConnectionWait.retries[0])
        await player.settle()
        #expect(player.currentIndex == 0)
        #expect(player.state == .playing)
        #expect(provider.engine.loads.count == 2)
    }

    @Test func aDeadConnectionGivesUpOnTheSongItFailedAt() async {
        let (player, provider) = make()
        let tracks = makeTracks(3)
        for track in tracks { provider.engine.failures[track.id] = Self.offline }
        player.play(tracks)
        await player.settle()
        for delay in ConnectionWait.retries {
            #expect(player.isWaitingForConnection)
            #expect(player.currentIndex == 0)
            scheduler.advance(by: delay)
            await player.settle()
        }
        #expect(await waitUntil { player.state == .failed })
        #expect(!player.isWaitingForConnection)
        #expect(player.currentIndex == 0)
        #expect(scheduler.pendingCount == 0)
        #expect(player.lastError != nil)
    }

    /// The stream breaks at the same place each time, after a moment of sound: that moment doesn't start the tries anew.
    @Test func aStreamThatAlwaysBreaksAtTheSamePlaceIsSkippedInTheEnd() async {
        let (player, provider) = make()
        let tracks = makeTracks(3)
        player.play(tracks)
        await player.settle()
        provider.engine.play(until: 45)
        for delay in ConnectionWait.retries {
            provider.engine.play(until: 48)
            provider.engine.failMidTrack(connection: true)
            #expect(player.isWaitingForConnection)
            #expect(player.currentIndex == 0)
            scheduler.advance(by: delay)
            await player.settle()
            #expect(player.state == .playing)
        }
        #expect(provider.engine.loads.count == 1 + ConnectionWait.retries.count)
        provider.engine.play(until: 49)
        provider.engine.failMidTrack(connection: true)
        await player.settle()
        #expect(player.currentIndex == 1)
        #expect(player.state == .playing)
    }

    /// Every song plays a moment and breaks: the player ends on the one it first failed at.
    @Test func songsThatAllBreakAfterAMomentEndAtTheFirst() async {
        let (player, provider) = make()
        player.play(makeTracks(8))
        await player.settle()
        provider.engine.play(until: 30)
        for delay in ConnectionWait.retries {
            provider.engine.failMidTrack(connection: true)
            scheduler.advance(by: delay)
            await player.settle()
        }
        for song in 0..<ConnectionWait.maxSongs {
            #expect(player.currentIndex == song)
            provider.engine.tick(provider.engine.currentTime + 1)
            provider.engine.failMidTrack(connection: true)
            await player.settle()
        }
        #expect(player.state == .failed)
        #expect(player.currentIndex == 0)
        #expect(player.currentTime == 31)
        #expect(scheduler.pendingCount == 0)
    }

    @Test func playingOnGivesASongItsTriesBack() async {
        let (player, provider) = make()
        player.play(makeTracks(2))
        await player.settle()
        for _ in 0..<ConnectionWait.retries.count + 2 {
            provider.engine.play(until: player.currentTime + ConnectionWait.proof + 1)
            provider.engine.failMidTrack(connection: true)
            #expect(player.isWaitingForConnection)
            scheduler.advance(by: ConnectionWait.retries[0])
            await player.settle()
            #expect(player.currentIndex == 0)
            #expect(player.state == .playing)
        }
    }

    /// There is a network, but nothing comes through it: the engine gives up on a stall.
    @Test func aStalledSongIsTriedAgainWhereItStands() async {
        let (player, provider) = make()
        let tracks = makeTracks(2)
        player.play(tracks)
        await player.settle()
        provider.engine.play(until: 70)
        provider.engine.failMidTrack("Playback stalled", connection: true)
        #expect(player.currentIndex == 0)
        #expect(player.isWaitingForConnection)
        scheduler.advance(by: ConnectionWait.retries[0])
        await player.settle()
        #expect(provider.engine.lastLoad == .init(trackID: tracks[0].id, startAt: 70, autoplay: true))
        #expect(player.state == .playing)
    }

    @Test func nextWhileWaitingMovesOn() async {
        let tracks = makeTracks(3)
        let (player, _) = makeOffline(tracks)
        player.next()
        #expect(player.currentIndex == 1)
        #expect(player.isWaitingForConnection)
        player.pause()
        // Next plays, also from a pause: it waits again.
        player.next()
        #expect(player.currentIndex == 2)
        #expect(player.isWaitingForConnection)
    }

    // MARK: failures

    @Test func failedLoadsSkipToNextPlayable() async {
        let (player, provider) = make()
        let tracks = makeTracks(4)
        provider.engine.failingIDs = [tracks[0].id, tracks[1].id]
        player.play(tracks)
        await player.settle()
        #expect(player.current?.id == tracks[2].id)
        #expect(player.state == .playing)
        #expect(provider.engine.loads.map(\.trackID) == tracks.prefix(3).map(\.id))
    }

    @Test func allFailingStopsWithoutLooping() async {
        let (player, provider) = make()
        let tracks = makeTracks(3)
        provider.engine.failingIDs = Set(tracks.map(\.id))
        player.repeatMode = .all
        player.play(tracks)
        await player.settle()
        #expect(player.state == .failed)
        #expect(provider.engine.loads.count == 3)
        #expect(player.lastError?.contains("fake failure") == true)
        // Long queue: gives up after maxConsecutiveFailures.
        let many = makeTracks(20, prefix: "m")
        provider.engine.failingIDs = Set(many.map(\.id))
        player.play(many)
        await player.settle()
        #expect(provider.engine.loads.count == 3 + PlayerController.maxConsecutiveFailures)
        #expect(player.state == .failed)
    }

    @Test func skipAfterGivingUpTriesTheNextTrack() async {
        let (player, provider) = make()
        let tracks = makeTracks(7)
        provider.engine.failingIDs = Set(tracks.map(\.id))
        player.play(tracks)
        await player.settle()
        // Gave up after maxConsecutiveFailures, on the 5th entry.
        #expect(player.state == .failed)
        #expect(player.currentIndex == PlayerController.maxConsecutiveFailures - 1)
        provider.engine.failingIDs = []
        player.next()
        await player.settle()
        #expect(player.currentIndex == PlayerController.maxConsecutiveFailures)
        #expect(player.state == .playing)
    }

    /// Previous passes songs that can't play backwards: the one after them would only take the listener back again.
    @Test func backPassesSongsThatCantPlay() async {
        let (player, provider) = make()
        let tracks = makeTracks(5)
        provider.engine.failingIDs = [tracks[1].id, tracks[2].id]
        player.play(tracks, goingTo: 3)
        await player.settle()
        player.previous()
        await player.settle()
        #expect(player.currentIndex == 0)
        #expect(player.state == .playing)
        // Forward again skips forward, as ever.
        player.next()
        await player.settle()
        #expect(player.currentIndex == 3)
        #expect(player.state == .playing)
    }

    /// Nothing before it can play: the song the listener came from plays again.
    @Test func backWhereNothingPlaysReturns() async {
        let (player, provider) = make()
        let tracks = makeTracks(4)
        provider.engine.failingIDs = [tracks[0].id, tracks[1].id]
        player.play(tracks, goingTo: 2)
        await player.settle()
        player.backOneEntry()
        await player.settle()
        #expect(player.currentIndex == 2)
        #expect(player.state == .playing)
    }

    /// A song gone back to that played for a while and then breaks is one that broke: on to the next.
    @Test func brokenLaterAfterBackSkipsForward() async {
        let (player, provider) = make()
        let tracks = makeTracks(3)
        player.play(tracks, goingTo: 2)
        await player.settle()
        player.previous()
        await player.settle()
        for second in 1...5 { scheduler.advance(by: 1); provider.engine.tick(Double(second)) }
        provider.engine.failMidTrack()
        await player.settle()
        #expect(player.currentIndex == 2)
    }

    /// Offline, back goes to the downloaded song before.
    @Test func offlineBackGoesToTheDownloadedSongBefore() async {
        let tracks = makeTracks(5)
        let (player, _) = makeOffline(tracks, saved: [0, 3])
        await player.settle()
        player.next()
        await player.settle()
        #expect(player.currentIndex == 3)
        player.previous()
        await player.settle()
        #expect(player.currentIndex == 0)
        #expect(player.state == .playing)
    }

    @Test func midTrackFailureSkips() async {
        let (player, provider) = make()
        let tracks = makeTracks(3)
        player.play(tracks)
        await player.settle()
        provider.engine.failMidTrack()
        await player.settle()
        #expect(player.current?.id == tracks[1].id)
        #expect(player.state == .playing)
    }

    @Test func missingProviderCountsAsFailure() async {
        let (player, _) = make()
        let spotify = makeTracks(1, prefix: "s", provider: .spotify)
        let ytm = makeTracks(1, prefix: "y")
        player.play(spotify + ytm)
        await player.settle()
        #expect(player.current?.id == ytm[0].id)
    }

    // MARK: races and providers

    @Test func rapidSkipsSettleOnTheLastTrack() async {
        let (player, provider) = make()
        let tracks = makeTracks(6)
        provider.engine.holdLoads = true
        // Each load reaches the engine before the next skip, so three of them go stale mid-flight.
        player.play(tracks)
        #expect(await waitUntil { provider.engine.heldCount == 1 })
        player.next()
        #expect(await waitUntil { provider.engine.heldCount == 2 })
        player.next()
        #expect(await waitUntil { provider.engine.heldCount == 3 })
        player.next()
        #expect(player.current?.id == tracks[3].id)
        #expect(await waitUntil { provider.engine.heldCount == 4 })
        // Finish the newest first, then let the stale ones complete.
        provider.engine.release(at: 3)
        await waitUntil { player.state == .playing }
        let prepareCount = provider.engine.prepared.count
        provider.engine.release(at: 0)
        provider.engine.release(at: 0)
        provider.engine.release(at: 0)
        await player.settle()
        try? await Task.sleep(for: .milliseconds(50))
        #expect(player.current?.id == tracks[3].id)
        #expect(player.currentIndex == 3)
        // Stale loads finishing late don't re-prepare old neighbors.
        #expect(provider.engine.prepared.count == prepareCount)
        #expect(provider.engine.lastPrepared == tracks[4].id)
    }

    @Test func skipsBeforeTheLoadTaskRunsNeverReachTheEngine() async {
        let (player, provider) = make()
        let tracks = makeTracks(4)
        player.play(tracks)
        player.next()
        player.next()
        await player.settle()
        try? await Task.sleep(for: .milliseconds(50))
        // The superseded loads would bump the engine's generation and cancel the real one.
        #expect(provider.engine.loads.map(\.trackID) == [tracks[2].id])
        #expect(player.current?.id == tracks[2].id)
        #expect(player.state == .playing)
    }

    @Test func switchingProvidersBeforeTheLoadRunsKeepsTheOldEngineSilent() async {
        let player = PlayerController(scheduler: scheduler)
        let ytm = FakeProvider(id: .youtubeMusic)
        let spotify = FakeProvider(id: .spotify)
        player.register(ytm)
        player.register(spotify)
        player.autoplay = false
        let a = makeTracks(1, prefix: "a", provider: .youtubeMusic)
        let b = makeTracks(1, prefix: "b", provider: .spotify)
        player.play(a + b)
        // Skip to the Spotify track before the queued YouTube load task gets to run.
        player.next()
        await player.settle()
        try? await Task.sleep(for: .milliseconds(50))
        #expect(ytm.engine.loads.isEmpty)
        #expect(spotify.engine.loads.map(\.trackID) == [b[0].id])
        #expect(player.current?.id == b[0].id)
        #expect(player.state == .playing)
    }

    @Test func switchingProvidersStopsTheOldEngine() async {
        let player = PlayerController(scheduler: scheduler)
        let ytm = FakeProvider(id: .youtubeMusic)
        let spotify = FakeProvider(id: .spotify)
        player.register(ytm)
        player.register(spotify)
        player.autoplay = false
        let a = makeTracks(1, prefix: "a", provider: .youtubeMusic)
        let b = makeTracks(1, prefix: "b", provider: .spotify)
        player.play(a + b)
        await player.settle()
        // The next track belongs to another engine, so nothing is prepared across providers.
        #expect(ytm.engine.lastPrepared == .some(nil))
        player.next()
        await player.settle()
        #expect(ytm.engine.stops == 1)
        #expect(spotify.engine.lastLoad?.trackID == b[0].id)
        // Late events from the old engine are ignored.
        ytm.engine.emit(.state(.paused))
        ytm.engine.emit(.finished)
        #expect(player.state == .playing)
        #expect(player.current?.id == b[0].id)
    }

    // MARK: autoplay

    @Test func autoplayAtEndFetchesRadioOnceAndAdvances() async {
        let (player, provider) = make(autoplay: false)
        let tracks = makeTracks(2)
        player.play(tracks, goingTo: 1)
        await player.settle()
        provider.radioResult = [tracks[0], tracks[1]] + makeTracks(3, prefix: "r") + makeTracks(3, prefix: "r")
        provider.holdRadio = true
        player.autoplay = true
        await waitUntil { provider.radioCalls.count == 1 }
        // Pressing Next repeatedly while the fetch runs doesn't start more fetches or skip ahead.
        player.next()
        player.next()
        provider.releaseRadio()
        await player.settle()
        #expect(provider.radioCalls.count == 1)
        #expect(player.queue.map(\.track.id) == tracks.map(\.id) + makeTracks(3, prefix: "r").map(\.id))
        #expect(player.current?.id == "youtubeMusic:r0")
    }

    /// Plays the last of two tracks with autoplay on and the radio fetch held, so the queue runs out
    /// while the fetch is pending.
    func playLastTrackWithRadioHeld() async -> (PlayerController, FakeProvider) {
        let (player, provider) = make(autoplay: true)
        provider.holdRadio = true
        provider.radioResult = makeTracks(3, prefix: "r")
        player.play(makeTracks(2), goingTo: 1)
        await waitUntil { provider.radioCalls.count == 1 }
        return (player, provider)
    }

    /// A song picked from History while the queue waits on autoplay radio keeps playing when the radio lands.
    @Test func playNowWhileWaitingOnRadioIsNotSkipped() async {
        let (player, provider) = await playLastTrackWithRadioHeld()
        provider.engine.finish()
        let picked = makeTracks(1, prefix: "h")[0]
        player.playNow(picked)
        provider.releaseRadio()
        await player.settle()
        #expect(player.current?.id == picked.id)
        #expect(player.upNext.map(\.track.id).contains("youtubeMusic:r0"))
    }

    @Test func nextWhilePausedOnTheLastTrackPlaysTheRadio() async {
        let (player, provider) = await playLastTrackWithRadioHeld()
        player.pause()
        player.next()
        provider.releaseRadio()
        await player.settle()
        #expect(player.current?.id == "youtubeMusic:r0")
        #expect(provider.engine.lastLoad == .init(trackID: "youtubeMusic:r0", startAt: 0, autoplay: true))
        #expect(player.state == .playing)
    }

    @Test func pausingWhileWaitingOnRadioKeepsThePause() async {
        let (player, provider) = await playLastTrackWithRadioHeld()
        provider.engine.finish()
        player.pause()
        provider.releaseRadio()
        await player.settle()
        #expect(player.current?.id == "youtubeMusic:r0")
        #expect(provider.engine.lastLoad?.autoplay == false)
        #expect(player.state == .paused)
    }

    @Test func playWhileWaitingOnRadioPlaysTheNextTrack() async {
        let (player, provider) = await playLastTrackWithRadioHeld()
        player.pause()
        player.next()
        player.resume()
        provider.releaseRadio()
        await player.settle()
        #expect(player.current?.id == "youtubeMusic:r0")
        #expect(provider.engine.lastLoad?.autoplay == true)
        #expect(player.state == .playing)
    }

    @Test func stopWhileWaitingOnRadioDoesNotRestart() async {
        let (player, provider) = await playLastTrackWithRadioHeld()
        let tracks = makeTracks(2)
        provider.engine.finish()
        player.stop()
        let loads = provider.engine.loads.count
        provider.releaseRadio()
        await player.settle()
        #expect(provider.engine.loads.count == loads)
        #expect(player.current?.id == tracks[1].id)
        #expect(player.state == .paused)
        // The radio tracks still join Up Next for when the listener presses Play.
        #expect(player.upNext.count == 3)
    }

    @Test func autoplayRadioForAReplacedQueueIsDiscarded() async {
        let (player, provider) = make(autoplay: true)
        provider.holdRadio = true
        provider.radioResult = makeTracks(3, prefix: "r")
        player.play(makeTracks(1, prefix: "old"))
        await waitUntil { provider.radioCalls.count == 1 }
        let fresh = makeTracks(5, prefix: "new")
        provider.holdRadio = false
        player.play(fresh)
        provider.releaseRadio()
        await player.settle()
        #expect(!player.queue.contains { $0.track.id.contains(":r") })
        #expect(player.queue.map(\.track.id) == fresh.map(\.id))
    }

    @Test func autoplayWithEmptyRadioEndsAndDoesNotRefetch() async {
        let (player, provider) = make(autoplay: true)
        provider.radioResult = []
        player.play(makeTracks(1))
        await player.settle()
        #expect(provider.radioCalls.count == 1)
        provider.engine.finish()
        await player.settle()
        #expect(player.state == .ended)
        #expect(provider.radioCalls.count == 1)
    }

    @Test func autoplayAsksAgainAfterANetworkError() async {
        let (player, provider) = make(autoplay: true)
        provider.radioError = ProviderError.network("timed out")
        provider.radioResult = makeTracks(3, prefix: "r")
        player.play(makeTracks(1))
        await player.settle()
        #expect(provider.radioCalls.count == 1)
        // Nothing more happens until the song is over.
        #expect(scheduler.pendingCount == 0)
        provider.engine.finish()
        await player.settle()
        #expect(await waitUntil { scheduler.pendingCount == 1 })
        #expect(player.state == .loading)
        #expect(provider.radioCalls.count == 2)
        provider.radioError = nil
        scheduler.advance(by: ConnectionWait.autoplayRetries[0])
        #expect(await waitUntil { player.current?.id == "youtubeMusic:r0" })
        await player.settle()
        #expect(player.state == .playing)
        #expect(provider.radioCalls.count == 3)
    }

    @Test func autoplayGivesUpWithAWayToTryAgain() async {
        let (player, provider) = make(autoplay: true)
        provider.radioError = ProviderError.network("timed out")
        provider.radioResult = makeTracks(3, prefix: "r")
        var failures = 0
        player.onAutoplayFailure = { failures += 1 }
        player.play(makeTracks(1))
        await player.settle()
        provider.engine.finish()
        for delay in ConnectionWait.autoplayRetries {
            #expect(await waitUntil { scheduler.pendingCount == 1 })
            scheduler.advance(by: delay)
        }
        #expect(await waitUntil { player.state == .ended })
        #expect(failures == 1)
        #expect(provider.radioCalls.count == 2 + ConnectionWait.autoplayRetries.count)
        provider.radioError = nil
        player.retryAutoplay()
        #expect(player.state == .loading)
        #expect(await waitUntil { player.current?.id == "youtubeMusic:r0" && player.state == .playing })
    }

    @Test func autoplayWaitsForTheNetwork() async {
        let (player, provider) = make(autoplay: true)
        provider.radioError = ProviderError.network("offline")
        provider.radioResult = makeTracks(3, prefix: "r")
        player.play(makeTracks(1))
        await player.settle()
        player.connectionChanged(online: false)
        provider.engine.finish()
        #expect(player.isWaitingForConnection)
        #expect(player.isWaitingForAutoplay)
        #expect(player.state == .loading)
        scheduler.advance(by: ConnectionWait.autoplayLimit - 1)
        #expect(player.isWaitingForConnection)
        provider.radioError = nil
        goOnline(player)
        scheduler.advance(by: ConnectionWait.settle)
        #expect(await waitUntil { player.current?.id == "youtubeMusic:r0" && player.state == .playing })
        #expect(!player.isWaitingForConnection)
    }

    /// A list that ended offline doesn't start other songs by itself much later.
    @Test func autoplayWaitsOnlyAMomentForTheNetwork() async {
        let (player, provider) = make(autoplay: true)
        provider.radioError = ProviderError.network("offline")
        provider.radioResult = makeTracks(3, prefix: "r")
        var failures = 0
        player.onAutoplayFailure = { failures += 1 }
        player.play(makeTracks(1))
        await player.settle()
        player.connectionChanged(online: false)
        provider.engine.finish()
        scheduler.advance(by: ConnectionWait.autoplayLimit)
        #expect(player.state == .ended)
        #expect(!player.isWaitingForConnection)
        #expect(failures == 1)
        provider.radioError = nil
        goOnline(player)
        scheduler.advance(by: 60)
        await player.settle()
        #expect(player.state == .ended)
        #expect(player.currentIndex == 0)
    }

    /// Next in the last song while offline: the song still plays, and the end of the wait doesn't cut it off.
    @Test func theEndOfTheWaitLeavesASongThatStillPlays() async {
        let (player, provider) = make(autoplay: true)
        provider.radioError = ProviderError.network("offline")
        player.play(makeTracks(1))
        await player.settle()
        player.connectionChanged(online: false)
        player.next()
        #expect(player.isWaitingForConnection)
        scheduler.advance(by: ConnectionWait.autoplayLimit)
        #expect(!player.isWaitingForConnection)
        #expect(player.state == .playing)
        #expect(player.currentIndex == 0)
    }

    /// From the end of the last song on nothing is heard, whatever the state says: the app has to be kept awake.
    @Test func tellsWhenTheLastSongIsOverAndAutoplayIsFetched() async {
        let (player, provider) = await playLastTrackWithRadioHeld()
        #expect(!player.isWaitingForAutoplay)
        var told = false
        player.addChangeHandler { change in if change == .state, player.isWaitingForAutoplay { told = true } }
        provider.engine.finish()
        #expect(told)
        player.pause()
        #expect(!player.isWaitingForAutoplay)
        #expect(player.state == .paused)
        provider.releaseRadio()
    }

    /// Next at the end of the queue, then back into the song: the radio that lands must not cut it off.
    @Test func goingBackIntoTheSongEndsTheWaitForTheRadio() async {
        let (player, provider) = await playLastTrackWithRadioHeld()
        provider.engine.play(until: 20)
        player.next()
        player.seek(to: 5)
        let loads = provider.engine.loads.count
        provider.releaseRadio()
        #expect(await waitUntil { player.upNext.count == 3 })
        #expect(player.currentIndex == 1)
        #expect(player.currentTime == 5)
        #expect(provider.engine.loads.count == loads)
        #expect(player.state == .playing)
    }

    @Test func previousEndsTheWaitForTheRadio() async {
        let (player, provider) = await playLastTrackWithRadioHeld()
        player.next()
        player.previous()
        #expect(player.currentIndex == 0)
        provider.releaseRadio()
        #expect(await waitUntil { player.queue.count == 5 })
        await player.settle()
        #expect(player.currentIndex == 0)
        #expect(player.state == .playing)
    }
}
