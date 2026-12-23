import Foundation
import Testing
@testable import OpenMusicCore

// The same cases as windows/tests/OpenMusic.Core.Tests/PlayerAdjustmentTests.cs.

/// An engine that plays songs at their own tempo, from their own start to their own end.
@MainActor
final class AdjustingFakeEngine: FakeEngine, SongAdjustingEngine {
    var adjustment: (@MainActor (Track) -> SongAdjustment)?
    var keepsNextReady = false
    private(set) var changes = 0
    /// The next song is open and can start at once.
    var canBlend = false
    private(set) var blends: [String] = []

    func adjustmentsChanged() { changes += 1 }

    func blend(into next: Track, over seconds: TimeInterval) -> Bool {
        guard canBlend else { return false }
        blends.append(next.id)
        return true
    }

    func of(_ index: Int) -> SongAdjustment { adjustment?(makeTracks(index + 1)[index]) ?? .none }
}

/// Tells the new place while it is asked to go there, as Spotify's engine does.
@MainActor
final class AnsweringFakeEngine: FakeEngine {
    override func seek(to seconds: TimeInterval) {
        super.seek(to: seconds)
        tick(seconds)
    }
}

@MainActor
struct PlayerAdjustmentTests {
    private let first = "youtubeMusic:t0"

    private func make() -> (PlayerController, AdjustingFakeEngine) {
        let player = PlayerController(scheduler: ManualScheduler())
        player.autoplay = false
        let engine = AdjustingFakeEngine()
        player.register(FakeProvider(engine: engine))
        return (player, engine)
    }

    /// A player whose engine drives another app: no tempo, and starts and ends are the controller's to keep.
    private func makePlain(_ engine: FakeEngine? = nil) -> (PlayerController, FakeEngine, ManualScheduler) {
        let clock = ManualScheduler()
        let player = PlayerController(scheduler: clock)
        player.autoplay = false
        let provider = engine.map { FakeProvider(id: .spotify, engine: $0) } ?? FakeProvider(id: .spotify)
        player.register(provider)
        return (player, provider.engine, clock)
    }

    /// The song plays on to `until`, and as much time goes by.
    private func listen(_ engine: FakeEngine, _ clock: ManualScheduler, until: TimeInterval) {
        var now = engine.currentTime
        while now < until {
            let step = min(1, until - now)
            clock.advance(by: step)
            now += step
            engine.tick(now)
        }
    }

    /// Between two ticks the clock says where the song is: a line tapped as the one sung now has to fit.
    @Test func theExactTimeGoesOnBetweenTicks() async {
        let (player, engine, clock) = makePlain()
        player.play(makeTracks(2, provider: .spotify))
        await player.settle()
        engine.emit(.state(.playing))
        engine.tick(10)
        clock.advance(by: 0.4)
        #expect(player.currentTime == 10)
        #expect(abs(player.exactTime - 10.4) < 0.001)
        // No tick for long: the sound may have stopped.
        clock.advance(by: 5)
        #expect(player.exactTime == 11)
        player.seek(to: 30)
        #expect(player.exactTime == 30)
        engine.emit(.state(.paused))
        clock.advance(by: 0.5)
        #expect(player.exactTime == 30)
    }

    private func trims(_ trim: SongTrim, for id: String = "youtubeMusic:t0") -> SongRecords<SongTrim> {
        var trims = SongRecords<SongTrim>()
        trims.set(trim, for: id, now: 1)
        return trims
    }

    @Test func nothingIsAdjustedUntilSomeoneAsks() async throws {
        let (player, engine) = make()
        player.play(makeTracks(3))
        await player.settle()
        #expect(engine.of(0) == .none)
        #expect(player.tempo == .normal)
        #expect(player.currentTrim.isEmpty)
        #expect(!engine.keepsNextReady)
        engine.canBlend = true
        player.next()
        await player.settle()
        #expect(engine.blends.isEmpty)
        engine.tick(10)
        player.previous()
        #expect(engine.seeks.last == 0)
    }

    @Test func aTempoHoldsForNowOrIsRememberedForOneSong() async throws {
        let (player, engine) = make()
        var saved: [SongRecords<SongTempo>] = []
        player.onTemposChanged = { saved.append($0) }
        player.play(makeTracks(3))
        await player.settle()
        player.setTempo(SongTempo(rate: 0.8, keepPitch: false))
        #expect(player.rate == 0.8)
        #expect(engine.of(1).tempo.rate == 0.8)
        #expect(saved.isEmpty)

        // For this song alone: the others are back at their own.
        player.rememberTempo(true)
        #expect(player.remembersTempo)
        #expect(engine.of(0).tempo == SongTempo(rate: 0.8, keepPitch: false))
        #expect(engine.of(1).tempo.rate == 1)
        #expect(saved.last?[first] == SongTempo(rate: 0.8, keepPitch: false))
        player.setTempo(SongTempo(rate: 0.7))
        #expect(saved.last?[first] == SongTempo(rate: 0.7))

        player.next()
        await player.settle()
        #expect(player.rate == 1)
        #expect(!player.remembersTempo)
        player.previous()
        await player.settle()
        #expect(player.rate == 0.7)

        // Not remembered any more, it goes on as it is; one tap and everything is at 1x.
        player.rememberTempo(false)
        #expect(player.rate == 0.7)
        #expect(engine.of(1).tempo.rate == 0.7)
        player.rememberTempo(true)
        player.resetTempo()
        #expect(player.rate == 1)
        #expect(saved.last?[first] == nil)
        #expect(saved.last?.removed[first] != nil)
        #expect(engine.changes > 0)
    }

    @Test func aSongFromAnotherServiceKeepsItsOwnSettings() async throws {
        let (player, engine) = make()
        player.play(makeTracks(1))
        await player.settle()
        player.setTempo(SongTempo(rate: 1.5))
        player.rememberTempo(true)
        var stand = makeTracks(1, prefix: "other")[0]
        stand.extra["substituteFor"] = first
        #expect(engine.adjustment?(stand).tempo.rate == 1.5)
        // Flow's editor plans with the same.
        #expect(player.tempo(of: stand).rate == 1.5)
        #expect(player.tempo(of: makeTracks(1, prefix: "third")[0]).rate == 1)
    }

    @Test func listeningTimeIsTheListenersNotTheSongs() async throws {
        let (player, engine) = make()
        var played = 0
        player.onTrackPlayed = { _ in played += 1 }
        player.play(makeTracks(2))
        await player.settle()
        player.setTempo(SongTempo(rate: 2))
        // Half a second of listening moves the song a whole one.
        engine.play(until: 59)
        #expect(played == 0)
        engine.play(until: 61)
        #expect(played == 1)
    }

    /// After a Flow transition the engine may play the song a little off its own tempo: the position moves as it is heard,
    /// and whoever carries it on by the clock (the hub's state) is told when that changes, while the tempo set for the
    /// song stays what the listener chose (merge of audit 2026-12-20).
    @Test func aBendIsHowFastThePositionMoves() async {
        let clock = ManualScheduler()
        let player = PlayerController(scheduler: clock)
        player.autoplay = false
        let engine = AdjustingFakeEngine()
        player.register(FakeProvider(engine: engine))
        var told = 0
        _ = player.addChangeHandler { change in if change == .timing { told += 1 } }
        player.play(makeTracks(2))
        await player.settle()
        engine.tick(10)
        #expect(player.heardRate == 1)
        let before = told
        engine.heardRate = 0.9917
        engine.tick(11)
        #expect(player.heardRate == 0.9917)
        #expect(player.rate == 1)
        #expect(player.tempo == .normal)
        #expect(told == before + 1)
        clock.advance(by: 0.5)
        #expect(abs(player.exactTime - (11 + 0.5 * 0.9917)) < 0.000001)
        // Ticks at the same rate say nothing new.
        engine.tick(12)
        engine.tick(13)
        #expect(told == before + 1)
        // A pause gives the bend up: the next event says so.
        engine.heardRate = nil
        engine.pause()
        #expect(player.heardRate == 1)
        #expect(told == before + 2)
        // A tempo set for the song is how fast it moves, when nothing bends it.
        player.setTempo(SongTempo(rate: 0.8))
        #expect(player.heardRate == 0.8)
    }

    /// The listening counted for a bent song is the time it was heard (`listeningTimeIsTheListenersNotTheSongs`).
    @Test func aBentSongCountsTheTimeItWasHeard() async throws {
        let (player, engine) = make()
        var played = 0
        player.onTrackPlayed = { _ in played += 1 }
        player.play(makeTracks(2))
        await player.settle()
        engine.heardRate = 2
        engine.tick(0)
        engine.play(until: 59)
        #expect(played == 0)
        engine.play(until: 61)
        #expect(played == 1)
    }

    @Test func aShortPieceCountsFromHalfOfIt() async throws {
        let (player, engine) = make()
        var played = 0
        player.onTrackPlayed = { _ in played += 1 }
        player.setSongRecords(trims: trims(SongTrim(startMs: 100_000, endMs: 120_000)))
        player.play(makeTracks(2))
        await player.settle()
        engine.tick(100)
        engine.play(until: 109)
        #expect(played == 0)
        engine.play(until: 111)
        #expect(played == 1)
    }

    @Test func startAndEndAreSetWhereTheSongIs() async throws {
        let (player, engine) = make()
        var saved: SongRecords<SongTrim>?
        player.onTrimsChanged = { saved = $0 }
        player.play(makeTracks(3))
        await player.settle()
        #expect(engine.lastLoad?.startAt == 0)
        engine.tick(12.5)
        player.startHere()
        engine.tick(150)
        player.endHere()
        let trim = SongTrim(startMs: 12_500, endMs: 150_000)
        #expect(player.currentTrim == trim)
        #expect(saved?[first] == trim)
        #expect(engine.of(0).trim == trim)
        // Nothing jumped, and the song goes on.
        #expect(engine.seeks.isEmpty)
        #expect(player.currentIndex == 0)

        // Back to the start means its own.
        player.previous()
        #expect(engine.seeks.last == 12.5)
        player.setTrim(.none, for: try #require(player.currentEntry?.track))
        #expect(player.currentTrim.isEmpty)
        #expect(saved?.removed[first] != nil)
        #expect(engine.of(0) == .none)
    }

    /// The lock screen counts on from what it was told last, and a song handed over starts at its own start.
    @Test func aPlaceTheEngineChoseItselfIsTold() async throws {
        let clock = ManualScheduler()
        let player = PlayerController(scheduler: clock)
        player.autoplay = false
        let engine = AdjustingFakeEngine()
        player.register(FakeProvider(engine: engine))
        player.play(makeTracks(3))
        await player.settle()
        var told: [TimeInterval] = []
        player.addChangeHandler { change in if change == .timing { told.append(player.currentTime) } }
        engine.emit(.state(.playing))
        engine.tick(0.2)
        clock.advance(by: 0.5)
        engine.tick(0.7)
        #expect(told.isEmpty)

        player.next()
        await player.settle()
        engine.emit(.state(.playing))
        engine.tick(30.2)
        #expect(told.last == 30.2)
        let count = told.count
        for step in 1...6 {
            clock.advance(by: 0.5)
            engine.tick(30.2 + 0.5 * Double(step))
        }
        #expect(told.count == count)
    }

    @Test func anEngineThatOnlyPlaysWholeSongsIsStartedAndEndedByThePlayer() async throws {
        let (player, engine, clock) = makePlain()
        player.setSongRecords(trims: trims(SongTrim(startMs: 30_000, endMs: 60_000), for: "spotify:t0"))
        player.play(makeTracks(3, provider: .spotify))
        await player.settle()
        #expect(engine.lastLoad == FakeEngine.Load(trackID: "spotify:t0", startAt: 30, autoplay: true))
        #expect(!player.canSetTempo)
        player.setTempo(SongTempo(rate: 0.5))
        #expect(player.rate == 1)
        engine.tick(30)
        engine.play(until: 59)
        #expect(player.currentIndex == 0)
        engine.play(until: 60)
        await player.settle()
        #expect(player.currentIndex == 1)
        #expect(engine.lastLoad == FakeEngine.Load(trackID: "spotify:t1", startAt: 0, autoplay: true))

        // Where the listener goes past the end on purpose, the song plays on.
        player.previous()
        await player.settle()
        player.seek(to: 100)
        engine.play(until: 120)
        #expect(player.currentIndex == 0)
        // And over again from its start.
        player.repeatMode = .one
        player.seek(to: 40)
        listen(engine, clock, until: 60)
        #expect(player.currentIndex == 0)
        #expect(engine.seeks.last == 30)
        listen(engine, clock, until: 60)
        #expect(engine.seeks.filter { $0 == 30 }.count == 2)
    }

    @Test func anOldPlaceToldAfterAJumpDoesNotEndTheSong() async throws {
        let (player, engine, clock) = makePlain()
        player.setSongRecords(trims: trims(SongTrim(startMs: 30_000, endMs: 60_000), for: "spotify:t0"))
        player.play(makeTracks(3, provider: .spotify))
        await player.settle()
        // Past the end on purpose, and back: Spotify still tells the old place, also after the new one was told once.
        player.seek(to: 100)
        listen(engine, clock, until: 105)
        player.seek(to: 40)
        engine.tick(105.5)
        engine.tick(40.2)
        clock.advance(by: 3)
        engine.tick(108)
        #expect(player.currentIndex == 0)
        engine.tick(44)
        // The end counts as ever.
        listen(engine, clock, until: 60)
        await player.settle()
        #expect(player.currentIndex == 1)

        // Repeat One: over once, not again for each old place told.
        player.previous()
        await player.settle()
        player.repeatMode = .one
        engine.tick(30)
        listen(engine, clock, until: 60)
        let again = engine.seeks.count
        engine.tick(60.5)
        clock.advance(by: 1)
        engine.tick(61.5)
        #expect(engine.seeks.count == again)
        // A jump that never arrived: the song is over after all.
        clock.advance(by: 10)
        engine.tick(71.5)
        #expect(engine.seeks.count == again + 1)
    }

    @Test func anEngineThatAnswersAJumpAtOncePlaysOnPastTheEnd() async throws {
        let (player, _, _) = makePlain(AnsweringFakeEngine())
        player.setSongRecords(trims: trims(SongTrim(endMs: 60_000), for: "spotify:t0"))
        player.play(makeTracks(3, provider: .spotify))
        await player.settle()
        player.seek(to: 100)
        await player.settle()
        #expect(player.currentIndex == 0)
        #expect(player.currentTime == 100)
    }

    @Test func startHereAndEndHereSayWhereItReallyIs() async throws {
        let (player, engine) = make()
        player.play(makeTracks(3))
        await player.settle()
        #expect(player.startHere() == nil)
        engine.tick(2)
        #expect(player.endHere() == 5)
        #expect(player.endHere() == nil)
        engine.tick(199)
        #expect(player.startHere() == 195)
        #expect(player.currentTrim == SongTrim(startMs: 195_000))
        // Back at the song's own start and end.
        engine.tick(0)
        #expect(player.startHere() == 0)
        engine.tick(100)
        player.endHere()
        engine.tick(200)
        #expect(player.endHere() == 200)
        #expect(player.currentTrim.isEmpty)
    }

    @Test func whatWasSetBeforeTheSavedOnesWereReadStays() async throws {
        let (player, _) = make()
        player.play(makeTracks(3))
        await player.settle()
        player.setTempo(SongTempo(rate: 1.5))
        player.rememberTempo(true)
        var saved = SongRecords<SongTempo>()
        saved.set(SongTempo(rate: 0.5), for: first, now: 1)
        saved.set(SongTempo(rate: 0.75), for: "youtubeMusic:t1", now: 1)
        let newer = player.addSavedSongRecords(tempos: saved, trims: trims(SongTrim(startMs: 30_000)))
        #expect(newer.tempos)
        #expect(!newer.trims)
        #expect(player.rate == 1.5)
        #expect(player.tempos["youtubeMusic:t1"]?.rate == 0.75)
        #expect(player.currentTrim.start == 30)
    }

    @Test func aSongResumedInTheMiddleStaysThere() async throws {
        let (player, engine, _) = makePlain()
        player.setSongRecords(trims: trims(SongTrim(startMs: 30_000), for: "spotify:t0"))
        player.play(makeTracks(1, provider: .spotify))
        await player.settle()
        player.seek(to: 90)
        let snapshot = player.snapshot()
        let (again, other, _) = makePlain()
        again.setSongRecords(trims: player.trims)
        again.restore(snapshot)
        again.resume()
        await again.settle()
        #expect(other.lastLoad?.startAt == 90)
        #expect(engine.seeks == [90])
    }

    @Test func aSoftNextBlendsOnlyWhenTheNextSongIsReady() async throws {
        let (player, engine) = make()
        player.softNext = true
        #expect(engine.keepsNextReady)
        player.play(makeTracks(6))
        await player.settle()
        player.next()
        await player.settle()
        #expect(engine.blends.isEmpty)
        #expect(player.currentIndex == 1)

        engine.canBlend = true
        player.next()
        #expect(engine.blends == ["youtubeMusic:t2"])
        // The song is loaded as ever (the engine takes over what already plays), and a second Next right away cuts.
        player.next()
        await player.settle()
        #expect(player.currentIndex == 3)
        #expect(engine.blends.count == 1)
        #expect(engine.lastLoad == FakeEngine.Load(trackID: "youtubeMusic:t3", startAt: 0, autoplay: true))

        // Paused: the next song waits, as ever. Going back never blends.
        player.pause()
        player.next()
        player.resume()
        await player.settle()
        player.previous()
        await player.settle()
        #expect(engine.blends.count == 1)
        player.softNext = false
        #expect(!engine.keepsNextReady)
    }

    @Test func aFileOfTemposAndTrimsComesBack() async throws {
        let folder = FileManager.default.temporaryDirectory.appending(path: UUID().uuidString)
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: folder) }
        let store = SongRecordStore<SongTrim>(url: folder.appending(path: "trim.json"))
        #expect(await store.load().records.records.isEmpty)
        store.save(trims(SongTrim(startMs: 5, endMs: 9000)))
        store.flush()
        let again = SongRecordStore<SongTrim>(url: folder.appending(path: "trim.json"))
        #expect(await again.load().records[first] == SongTrim(startMs: 5, endMs: 9000))
        try Data("nonsense".utf8).write(to: folder.appending(path: "speed.json"))
        let tempos = await SongRecordStore<SongTempo>(url: folder.appending(path: "speed.json")).load()
        #expect(tempos.records.records.isEmpty)
        #expect(tempos.problem != nil)
    }
}
