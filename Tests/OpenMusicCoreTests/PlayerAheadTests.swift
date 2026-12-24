import Foundation
import Testing
@testable import OpenMusicCore

/// A next song that can't play is found out while the one before it plays: its copy goes into its place, or it is passed
/// over and the one after it is made ready. The Windows twin is PlayerAheadTests.cs.
/// (Every test has songs of its own: which copies are broken is remembered for the whole app.)
@MainActor
@Suite(.serialized) struct PlayerAheadTests {
    let scheduler = ManualScheduler()

    /// What was asked for and told.
    @MainActor final class Log {
        var asked: [String] = []
        var skipped: [SkippedSong] = []
        var heard: [String] = []
        var failed: [String] = []
        /// What the search answers, by the song asked for; nothing: there is no copy.
        var copies: [String: [Track]] = [:]
        var error: (any Error)?
        var gate: PlayerControllerTests.Gate?
    }

    /// "a0" plays and the others follow; those in `broken` can't be opened.
    func playing(_ prefix: String, _ count: Int, broken: [Int: any Error] = [:], copies: [Int: [Track]] = [:], startAt: Int = 0, settles: Bool = true,
                 setUp: (PlayerController, FakeEngine, Log) -> Void = { _, _, _ in }) async -> (PlayerController, FakeEngine, Log, [Track]) {
        let player = PlayerController(scheduler: scheduler), provider = FakeProvider(), log = Log()
        let songs = makeTracks(count, prefix: prefix)
        player.register(provider)
        player.autoplay = false
        provider.engine.opensAhead = true
        for (i, error) in broken { provider.engine.failures[songs[i].id] = error }
        for (i, found) in copies { log.copies[songs[i].id] = found }
        player.substitute = { song, _ in
            log.asked.append(song.id)
            await log.gate?.wait()
            if let error = log.error { throw error }
            return log.copies[song.id]?.isEmpty == false ? log.copies[song.id]?.removeFirst() : nil
        }
        player.onSkipped = { log.skipped.append($0) }
        player.onLoadFailure = { song, _ in log.failed.append(song.id) }
        player.onStandInHeard = { entry, _ in log.heard.append(entry.track.id) }
        setUp(player, provider.engine, log)
        player.play(songs, startAt: startAt)
        if settles { await player.settle() }
        await calm()
        return (player, provider.engine, log, songs)
    }

    /// Whatever goes on in the background is through.
    func calm() async { for _ in 0..<60 { await Task.yield() } }

    func copy(_ id: String, of song: Track) -> Track {
        var copy = Track(providerID: id, provider: .youtubeMusic, title: song.title, artists: song.artists, duration: song.duration)
        copy.extra = ["substituteFor": song.id, "substituteFrom": song.provider.rawValue, "substituteTitle": song.title]
        return copy
    }

    func passed(_ player: PlayerController) -> [Int] { player.queue.indices.filter { player.passedOver(player.queue[$0].uid) != nil } }

    // MARK: One that can't play

    @Test func aNextSongThatCantPlayIsPassedOver() async throws {
        let (player, engine, log, songs) = await playing("a", 3, broken: [1: ProviderError.notFound])
        #expect(log.asked == [songs[1].id])
        #expect(passed(player) == [1])
        // The one after it is ready, and what Up Next shows as next.
        #expect(engine.lastPrepared == songs[2].id)
        #expect(player.nextEntry?.track.id == songs[2].id)
        #expect(player.queue.count == 3)
        // One notice, now, with the reason of its own service.
        let told = try #require(log.skipped.first)
        #expect(log.skipped.count == 1 && told.isAhead && told.hasNoCopy && told.track.id == songs[1].id && told.uid == player.queue[1].uid)
        #expect((told.error as? ProviderError) == .notFound)
        #expect(player.state == .playing && player.lastError == nil)

        engine.finish()
        await player.settle()
        #expect(player.current?.id == songs[2].id)
        #expect(!engine.loads.contains { $0.trackID == songs[1].id })
        #expect(log.skipped.count == 1 && log.failed.isEmpty)
    }

    @Test func nextGoesPastIt() async {
        let (player, engine, log, songs) = await playing("b", 3, broken: [1: ProviderError.notFound])
        player.next()
        await player.settle()
        #expect(player.current?.id == songs[2].id)
        #expect(engine.loads.map(\.trackID) == [songs[0].id, songs[2].id])
        #expect(log.asked.count == 1)
    }

    @Test func withoutASubstituteItIsPassedOverToo() async {
        // Only This Service: nothing is looked for.
        let (player, engine, log, songs) = await playing("c", 3, broken: [1: ProviderError.unplayable("gone")]) { player, _, _ in player.substitute = nil }
        #expect(passed(player) == [1])
        #expect(engine.lastPrepared == songs[2].id)
        #expect(log.skipped.map(\.hasNoCopy) == [false])
    }

    @Test func itsCopyTakesItsPlaceAndIsReady() async {
        let own = makeTracks(2, prefix: "d")[1], found = copy("d-copy", of: own)
        let (player, engine, log, songs) = await playing("d", 3, broken: [1: ProviderError.notFound], copies: [1: [found]])
        let uid = player.queue[1].uid
        #expect(player.queue[1].track.id == found.id)
        #expect(player.queue[1].playsFor?.id == songs[1].id)
        #expect(engine.lastPrepared == found.id)
        // Not a word before it is heard.
        #expect(log.skipped.isEmpty && log.heard.isEmpty && passed(player).isEmpty)
        engine.finish()
        await player.settle()
        #expect(player.currentEntry?.uid == uid)
        #expect(log.heard == [found.id])
        engine.emit(.state(.paused))
        engine.emit(.state(.playing))
        #expect(log.heard.count == 1 && log.asked.count == 1)
    }

    @Test(arguments: [ProviderError.server(503, "busy"), .network("lost"), .rateLimited, .notSignedIn, .decoding("odd"),
                      .unplayable("Sign in to confirm you\u{2019}re not a bot")])
    func whatMayPassIsntActedOn(_ error: ProviderError) async {
        let (player, engine, log, songs) = await playing("e", 3, broken: [1: error])
        #expect(log.asked.isEmpty && log.skipped.isEmpty && passed(player).isEmpty)
        #expect(engine.lastPrepared == songs[1].id)
        #expect(player.nextEntry?.track.id == songs[1].id)
    }

    @Test func aCopyThatCantPlayIsReplacedOnce() async {
        let own = makeTracks(2, prefix: "f")[1]
        let copies = ["f-1", "f-2", "f-3"].map { copy($0, of: own) }
        let (player, engine, log, songs) = await playing("f", 3, broken: [1: ProviderError.notFound], copies: [1: copies]) { _, engine, _ in
            for copy in copies { engine.failures[copy.id] = ProviderError.unplayable("no") }
        }
        // The third isn't tried any more.
        #expect(log.asked == [songs[1].id, songs[1].id])
        #expect(engine.prepared.compactMap { $0 }.filter { $0.contains("f-") } == [copies[0].id, copies[1].id])
        #expect(StandInMemory.isBroken(copies[0].id) && StandInMemory.isBroken(copies[1].id) && !StandInMemory.isBroken(copies[2].id))
        // The song itself is in its place again, and why it can't play is its own reason.
        #expect(passed(player) == [1])
        #expect(player.queue[1].track.id == songs[1].id && player.queue[1].playsFor == nil)
        #expect((player.passedOver(player.queue[1].uid)?.error as? ProviderError) == .notFound)
        #expect(engine.lastPrepared == songs[2].id)
        #expect(log.skipped.count == 1)
    }

    @Test func theSecondCopyPlays() async {
        let own = makeTracks(2, prefix: "g")[1]
        let copies = ["g-1", "g-2"].map { copy($0, of: own) }
        let (player, engine, log, _) = await playing("g", 3, broken: [1: ProviderError.notFound], copies: [1: copies]) { _, engine, _ in
            engine.failures[copies[0].id] = ProviderError.notFound
        }
        #expect(player.queue[1].track.id == copies[1].id && engine.lastPrepared == copies[1].id)
        #expect(log.skipped.isEmpty)
    }

    @Test func aServiceThatCouldntBeAskedIsNoAnswer() async {
        let (player, engine, log, songs) = await playing("h", 3, broken: [1: ProviderError.notFound]) { _, _, log in log.error = ProviderError.network("lost") }
        #expect(log.asked.count == 1 && log.skipped.isEmpty && passed(player).isEmpty)
        player.setSleepTimerEndOfTrack()
        player.cancelSleepTimer()
        await calm()
        #expect(log.asked.count == 1)
        // Once more a minute later, then not before its turn.
        scheduler.advance(by: 61)
        await calm()
        #expect(log.asked.count == 2 && passed(player).isEmpty)
        scheduler.advance(by: 300)
        await calm()
        #expect(log.asked.count == 2)
        // Its own service wasn't asked over and over meanwhile.
        #expect(engine.prepared.filter { $0 == songs[1].id }.count == 1)
        engine.finish()
        await player.settle()
        #expect(await waitUntil { player.current?.id == songs[2].id })
        #expect(log.asked.count == 3)
        // The notice doesn't say that there is no copy.
        #expect(log.skipped.map(\.isAhead) == [false] && log.skipped.map(\.hasNoCopy) == [false])
    }

    @Test func aSearchThatOutlastsTheSongIsWaitedFor() async {
        let own = makeTracks(2, prefix: "i")[1], found = copy("i-copy", of: own), gate = PlayerControllerTests.Gate()
        let (player, engine, log, songs) = await playing("i", 3, broken: [1: ProviderError.notFound], copies: [1: [found]]) { _, _, log in log.gate = gate }
        #expect(await waitUntil { gate.waiting != nil })
        #expect(player.isFindingStandIn(player.queue[1].uid))
        engine.finish()
        await player.settle()
        #expect(player.current?.id == songs[1].id && player.state == .loading)
        gate.open()
        #expect(await waitUntil { player.current?.id == found.id && player.state == .playing })
        // The same search, and the song's own service isn't asked again.
        #expect(log.asked == [songs[1].id])
        #expect(engine.loads.map(\.trackID) == [songs[0].id, found.id])
        #expect(log.skipped.isEmpty)
    }

    @Test func aSearchThatOutlastsTheSongAndFindsNothingSkipsItOnce() async {
        let gate = PlayerControllerTests.Gate()
        let (player, engine, log, songs) = await playing("j", 3, broken: [1: ProviderError.notFound]) { _, _, log in log.gate = gate }
        #expect(await waitUntil { gate.waiting != nil })
        engine.finish()
        await player.settle()
        gate.open()
        #expect(await waitUntil { player.current?.id == songs[2].id })
        await calm()
        #expect(log.asked.count == 1)
        #expect(log.skipped.map(\.track.id) == [songs[1].id])
    }

    // MARK: Where nothing is decided ahead

    @Test func repeatOneSleepAndOfflineLeaveItAlone() async {
        let cases: [(PlayerController) -> Void] = [{ $0.repeatMode = .one }, { $0.connectionChanged(online: false) }]
        for (i, setUp) in cases.enumerated() {
            let (player, engine, log, songs) = await playing("k\(i)-", 3)
            setUp(player)
            engine.onPrepareFailed?(songs[1].id, ProviderError.notFound)
            await calm()
            #expect(log.asked.isEmpty && passed(player).isEmpty && log.skipped.isEmpty)
        }
        let (player, engine, log, songs) = await playing("l", 3)
        player.setSleepTimerEndOfTrack()
        engine.onPrepareFailed?(songs[1].id, ProviderError.notFound)
        await calm()
        #expect(log.asked.isEmpty && passed(player).isEmpty)
        // Nor about a song that isn't next.
        player.cancelSleepTimer()
        engine.onPrepareFailed?(songs[2].id, ProviderError.notFound)
        await calm()
        #expect(log.asked.isEmpty && passed(player).isEmpty)
    }

    // MARK: Several in a row

    @Test func fourInARowThreeAhead() async {
        let broken = Dictionary(uniqueKeysWithValues: (1...4).map { ($0, ProviderError.notFound as any Error) })
        let (player, engine, log, songs) = await playing("m", 6, broken: broken)
        #expect(passed(player) == [1, 2, 3])
        #expect(log.asked == songs[1...3].map(\.id))
        #expect(log.skipped.count == 3)
        // The fourth is left for its turn: nothing is made ready, so no transition is planned.
        #expect(engine.lastPrepared == .some(nil))
        #expect(player.nextEntry?.track.id == songs[4].id)
        engine.finish()
        #expect(await waitUntil { player.current?.id == songs[5].id && player.state == .playing })
        #expect(log.skipped.map(\.isAhead) == [true, true, true, false])
        #expect(log.asked == songs[1...4].map(\.id))
    }

    @Test func theNextSongMayLookAtThreeMore() async {
        let (player, engine, log, songs) = await playing("n", 8, broken: Dictionary(uniqueKeysWithValues: [1, 2, 4, 5, 6].map { ($0, ProviderError.notFound as any Error) }))
        #expect(passed(player) == [1, 2])
        engine.finish()
        await player.settle()
        await calm()
        #expect(player.current?.id == songs[3].id)
        #expect(passed(player) == [1, 2, 4, 5, 6])
        #expect(engine.lastPrepared == songs[7].id)
        #expect(log.skipped.count == 5)
    }

    @Test func thoseSkippedAheadDontCountAsFailures() async {
        // Three ahead and then five that fail at their turn: only those count.
        let (player, engine, _, songs) = await playing("o", 9, broken: Dictionary(uniqueKeysWithValues: (1...7).map { ($0, ProviderError.notFound as any Error) }))
        engine.finish()
        #expect(await waitUntil { player.current?.id == songs[8].id && player.state == .playing })
    }

    // MARK: Repeat, Previous

    @Test func repeatAllGoesPastThem() async {
        let (player, engine, log, songs) = await playing("p", 3, broken: [0: ProviderError.notFound], startAt: 2) { player, _, _ in player.repeatMode = .all }
        #expect(passed(player) == [0])
        #expect(engine.lastPrepared == songs[1].id)
        engine.finish()
        await player.settle()
        #expect(player.current?.id == songs[1].id && log.skipped.count == 1)
    }

    @Test func repeatAllWithNothingElseStartsTheSongAgain() async {
        let (player, engine, log, songs) = await playing("q", 3, broken: [1: ProviderError.notFound, 2: ProviderError.notFound]) { player, _, _ in player.repeatMode = .all }
        #expect(passed(player) == [1, 2])
        for _ in 0..<4 {
            engine.finish()
            await player.settle()
            #expect(player.current?.id == songs[0].id && player.state == .playing)
        }
        #expect(log.skipped.count == 2 && log.asked.count == 2)
        #expect(!engine.loads.contains { $0.trackID != songs[0].id })
    }

    @Test func repeatAllWithNothingAtAllStops() async {
        let (player, engine, _, songs) = await playing("r", 3, broken: [1: ProviderError.notFound, 2: ProviderError.notFound]) { player, _, _ in player.repeatMode = .all }
        engine.failures[songs[0].id] = ProviderError.notFound
        engine.failMidTrack("gone")
        #expect(await waitUntil { player.state == .failed || player.state == .ended })
        await calm()
        let loads = engine.loads.count
        await calm()
        #expect(loads < 8 && engine.loads.count == loads)
    }

    @Test func previousGoesPastThemWithoutAWord() async {
        let (player, engine, log, songs) = await playing("s", 4, broken: [1: ProviderError.notFound])
        engine.finish()
        await player.settle()
        #expect(player.current?.id == songs[2].id)
        #expect(player.entryBefore?.track.id == songs[0].id)
        player.previous()
        await player.settle()
        #expect(player.current?.id == songs[0].id)
        #expect(!engine.loads.contains { $0.trackID == songs[1].id })
        #expect(log.skipped.count == 1 && log.asked.count == 1)
    }

    @Test func previousStartsTheSongAgainWhenAllBeforeItArePassedOver() async {
        let (player, engine, _, songs) = await playing("t", 3, broken: [0: ProviderError.notFound], startAt: 2) { player, _, _ in player.repeatMode = .all }
        player.repeatMode = .off
        engine.finish()
        await player.settle()
        player.jump(to: player.queue[1].uid)
        await player.settle()
        engine.tick(1)
        player.previous()
        await player.settle()
        #expect(player.current?.id == songs[1].id && player.currentTime == 0)
    }

    // MARK: How the mark goes

    @Test func afterHalfAnHourItIsTriedAgain() async {
        let (player, engine, log, songs) = await playing("u", 3, broken: [1: ProviderError.notFound])
        scheduler.advance(by: 29 * 60)
        #expect(passed(player) == [1])
        scheduler.advance(by: 2 * 60)
        #expect(passed(player).isEmpty)
        engine.failures = [:]
        engine.finish()
        await player.settle()
        #expect(player.current?.id == songs[1].id && player.state == .playing)
        #expect(log.skipped.count == 1)
    }

    @Test func aTapTriesItAfresh() async {
        let (player, engine, log, songs) = await playing("v", 3, broken: [1: ProviderError.notFound])
        StandInMemory.noteNone(songs[1].id, on: .youtubeMusic)
        engine.failures = [:]
        player.jump(to: player.queue[1].uid)
        #expect(!StandInMemory.hasNone(songs[1].id, on: .youtubeMusic))
        await player.settle()
        #expect(player.current?.id == songs[1].id && player.state == .playing)
        #expect(engine.lastLoad?.trackID == songs[1].id && passed(player).isEmpty)
        #expect(log.skipped.count == 1)
    }

    @Test func aTapOnOneThatStillCantPlayTellsAgain() async {
        let (player, _, log, songs) = await playing("w", 3, broken: [1: ProviderError.notFound])
        player.jump(to: player.queue[1].uid)
        #expect(await waitUntil { player.current?.id == songs[2].id })
        #expect(log.skipped.map(\.isAhead) == [true, false] && log.asked.count == 2)
    }

    @Test func otherSourcesANewQueueAndTheNetworkClearIt() async {
        let (player, engine, log, songs) = await playing("x", 3, broken: [1: ProviderError.notFound])
        player.sourcesChanged()
        await calm()
        // Looked at again, and passed over again: the listener chose something else, so it is told again.
        #expect(log.asked.count == 2 && passed(player) == [1] && log.skipped.count == 2)

        engine.failures = [:]
        player.connectionChanged(online: false)
        player.connectionChanged(online: true)
        #expect(passed(player).isEmpty)
        #expect(engine.lastPrepared == songs[1].id)

        engine.failures = [songs[1].id: ProviderError.notFound]
        player.play(songs)
        await player.settle()
        #expect(player.queue.allSatisfy { player.passedOver($0.uid) == nil } || log.skipped.count == 3)
    }

    @Test func aMoveKeepsIt() async {
        let (player, engine, _, songs) = await playing("y", 4, broken: [1: ProviderError.notFound])
        let uid = player.queue[1].uid
        player.moveUpNext(fromOffsets: IndexSet(integer: 0), toOffset: 2)
        await calm()
        #expect(player.passedOver(uid) != nil)
        #expect(player.nextEntry?.track.id == songs[2].id && engine.lastPrepared == songs[2].id)
    }

    // MARK: The version picker

    @Test func aChosenVersionTakesThePlaceOfASkippedSong() async {
        let own = makeTracks(2, prefix: "z")[1], chosen = copy("z-chosen", of: own)
        let (player, engine, log, songs) = await playing("z", 3, broken: [1: ProviderError.notFound])
        player.chooseCopy(chosen, for: songs[1])
        await calm()
        #expect(passed(player).isEmpty)
        #expect(player.queue[1].track.id == chosen.id && player.queue[1].playsFor?.id == songs[1].id)
        #expect(engine.lastPrepared == chosen.id)
        // What plays goes on, and nothing was looked for.
        #expect(player.current?.id == songs[0].id && engine.loads.count == 1 && log.asked.count == 1)
        // Chosen as a copy, and back to the song itself.
        player.chooseCopy(nil, for: player.queue[1].track)
        #expect(player.queue[1].track.id == songs[1].id && player.queue[1].playsFor == nil)
    }

    /// Nothing else is left to play, so the player stands at the song: the version chosen for it plays there.
    @Test func aChosenVersionPlaysWhereThePlayerStopped() async {
        let own = makeTracks(1, prefix: "zz")[0], chosen = copy("zz-chosen", of: own)
        let (player, engine, log, _) = await playing("zz", 1, broken: [0: ProviderError.notFound])
        #expect(player.state == .failed && log.skipped.count == 1 && log.skipped.first?.isAhead == false)
        player.chooseCopy(chosen, for: own)
        player.replaceCurrent(with: chosen, at: 0)
        player.resume()
        await player.settle()
        #expect(player.state == .playing && engine.loads.last?.trackID == chosen.id)
        // The entry still knows its own song.
        #expect(player.currentEntry?.playsFor?.id == own.id)
    }

    // MARK: Autoplay and the sleep timer

    @Test func autoplayCountsOnlyThoseThatPlay() async {
        let more = makeTracks(3, prefix: "aa-more")
        var provider: FakeProvider?
        let (player, engine, _, songs) = await playing("aa", 4, broken: [2: ProviderError.notFound], startAt: 1) { player, _, _ in
            provider = player.provider(for: .youtubeMusic) as? FakeProvider
            provider?.radioResult = more
            player.autoplay = true
        }
        // One follows that plays: more are asked for.
        #expect(await waitUntil { player.queue.contains(where: \.isAutoplay) })
        #expect(passed(player) == [2])
        engine.finish()
        await player.settle()
        #expect(player.current?.id == songs[3].id)
    }

    @Test func whenNothingElsePlaysAutoplayIsWaitedFor() async {
        let more = makeTracks(3, prefix: "ab-more")
        var provider: FakeProvider?
        let (player, engine, _, _) = await playing("ab", 2, broken: [1: ProviderError.notFound], settles: false) { player, _, _ in
            provider = player.provider(for: .youtubeMusic) as? FakeProvider
            provider?.holdRadio = true
            provider?.radioResult = more
            player.autoplay = true
        }
        #expect(passed(player) == [1] && player.nextEntry == nil)
        engine.finish()
        await calm()
        provider?.releaseRadio()
        #expect(await waitUntil { player.current?.id == more[0].id && player.state == .playing })
    }

    @Test func theSleepTimerStopsAtTheLastSongThatPlays() async {
        let (player, engine, _, songs) = await playing("ac", 2, broken: [1: ProviderError.notFound])
        player.setSleepTimerEndOfList()
        engine.finish()
        await player.settle()
        #expect(player.state != .playing)
        #expect(player.sleepTimer == .off)
        #expect(!engine.loads.contains { $0.trackID == songs[1].id && $0.autoplay })
    }

    // MARK: Songs that are to play from another service

    @Test func aSongSetToPlayElsewhereWithoutACopyIsPassedOver() async throws {
        let player = PlayerController(scheduler: scheduler), youtube = FakeProvider(), spotify = FakeProvider(id: .spotify), log = Log()
        player.register(youtube)
        player.register(spotify)
        player.autoplay = false
        player.playsElsewhere = { $0.provider == .spotify }
        player.playsItself = { _ in false }
        player.substitute = { song, _ in
            log.asked.append(song.id)
            return nil
        }
        player.standInAhead = { _, _ in nil }
        player.onSkipped = { log.skipped.append($0) }
        let songs = makeTracks(1, prefix: "ad") + makeTracks(1, prefix: "ad-s", provider: .spotify) + makeTracks(1, prefix: "ad-t")
        player.play(songs)
        await player.settle()
        #expect(await waitUntil { log.skipped.count == 1 })
        #expect(log.skipped[0].error is PlaysElsewhereError)
        #expect(!log.skipped[0].message.contains("only shows songs here"))
        #expect(youtube.engine.lastPrepared == songs[2].id)
        // At its turn it is the same reason.
        player.jump(to: player.queue[1].uid)
        #expect(await waitUntil { player.current?.id == songs[2].id })
        #expect(log.skipped.count == 2 && log.skipped[1].message == log.skipped[0].message)
        #expect(spotify.engine.loads.isEmpty)
    }

    // MARK: At the song's turn

    @Test func aCopyThatFailsAtItsTurnIsReplacedToo() async {
        let own = makeTracks(1, prefix: "ae")[0]
        let copies = ["ae-1", "ae-2"].map { copy($0, of: own) }
        let (player, engine, log, _) = await playing("ae", 2, broken: [0: ProviderError.notFound], copies: [0: copies]) { _, engine, _ in
            engine.failures[copies[0].id] = ProviderError.notFound
        }
        #expect(await waitUntil { player.current?.id == copies[1].id && player.state == .playing })
        #expect(player.currentEntry?.playsFor?.id == own.id)
        #expect(log.asked == [own.id, own.id] && log.skipped.isEmpty)
        #expect(await waitUntil { log.heard == [copies[1].id] })
        #expect(engine.loads.filter { $0.trackID == own.id }.count == 1)
    }

    // MARK: A queue saved before

    func eightD(of song: Track, id: String) -> Track {
        var wrong = copy(id, of: song)
        wrong.extra["substituteTitle"] = song.title + " (8D Audio)"
        return wrong
    }

    @Test func aSavedCopyThatIsAnotherRecordingGivesItsPlaceBack() {
        let songs = makeTracks(5, prefix: "af", provider: .soundcloud)
        var entries = songs.map { QueueEntry(track: eightD(of: $0, id: "8d-" + $0.providerID)) }
        entries[0].playsFor = songs[0]
        // Saved without its song: it is built from what the copy says.
        // One with the right copy, one that doesn't say what it is, and one the listener chose.
        entries[2].track = copy("right-af2", of: songs[2])
        entries[2].playsFor = songs[2]
        entries[3].track.extra["substituteTitle"] = nil
        StandInChoices.set(entries[4].track, for: songs[4].id)
        defer { StandInChoices.set(nil, for: songs[4].id) }
        let player = PlayerController(scheduler: scheduler)
        player.register(FakeProvider())
        player.restore(PlayerSnapshot(queue: entries, currentIndex: 1, position: 63, shuffle: false, repeatMode: .off, originalOrder: nil,
                                      recentlyPlayed: [], savedAt: scheduler.now))
        #expect(player.queue.map(\.track.id) == [songs[0].id, songs[1].id, entries[2].track.id, entries[3].track.id, entries[4].track.id])
        #expect(player.queue[0].playsFor == nil)
        #expect(player.queue[1].track.title == songs[1].title)
        #expect(player.currentTime == 63)
    }
}
