import AVFoundation
import Foundation
import Testing
@testable import OpenMusicCore

/// Real AVPlayer against generated AAC files on disk. Serialized because they run on wall-clock time.
@MainActor
@Suite(.serialized)
struct AVPlaybackEngineTests {
    let track = makeTracks(1, prefix: "e")[0]
    let nextTrack = makeTracks(1, prefix: "n")[0]

    @Test func playsAndReportsTime() async throws {
        let url = try AudioFixture.tone(seconds: 6)
        let engine = AVPlaybackEngine(resolver: FakeResolver(urls: [url]))
        let log = EventLog()
        log.attach(to: engine)
        try await engine.load(track, startAt: 0, autoplay: true)
        #expect(await waitUntil { log.lastState == .playing })
        #expect(await waitUntil { engine.currentTime > 1.0 })
        #expect(log.timeEvents >= 1)
        #expect(engine.duration.map { abs($0 - 6) < 0.2 } == true)
        #expect(engine.isTimeObserverAttached)
        engine.stop()
        #expect(log.lastState == .idle)
        #expect(!engine.isTimeObserverAttached)
    }

    /// Stream Info: the facts are the asked song's, never those of the song the player still has.
    @Test func streamFactsBelongToTheirSong() async throws {
        let url = try AudioFixture.tone(seconds: 6)
        let engine = AVPlaybackEngine(resolver: FakeResolver(urls: [url]))
        #expect(await engine.streamFacts(for: track) == nil)
        try await engine.load(track, startAt: 0, autoplay: false)
        #expect(await engine.streamFacts(for: track)?.isFile == true)
        #expect(await engine.streamFacts(for: nextTrack) == nil)
        engine.stop()
        #expect(await engine.streamFacts(for: track) == nil)
    }

    @Test func startsAtRequestedPositionPaused() async throws {
        let url = try AudioFixture.tone(seconds: 6)
        let engine = AVPlaybackEngine(resolver: FakeResolver(urls: [url]))
        let log = EventLog()
        log.attach(to: engine)
        try await engine.load(track, startAt: 3, autoplay: false)
        #expect(log.lastState == .paused)
        #expect(abs(engine.currentTime - 3) < 0.1)
        #expect(!engine.isTimeObserverAttached)
        engine.stop()
    }

    @Test func pausedEngineSchedulesNoTimeEvents() async throws {
        let url = try AudioFixture.tone(seconds: 8)
        let engine = AVPlaybackEngine(resolver: FakeResolver(urls: [url]))
        let log = EventLog()
        log.attach(to: engine)
        try await engine.load(track, startAt: 0, autoplay: true)
        #expect(await waitUntil { engine.currentTime > 0.6 })
        engine.pause()
        #expect(await waitUntil { log.lastState == .paused && !engine.isTimeObserverAttached })
        let before = log.timeEvents
        try await Task.sleep(for: .seconds(1.5))
        #expect(log.timeEvents == before)
        engine.play()
        #expect(await waitUntil { log.lastState == .playing && engine.isTimeObserverAttached })
        engine.stop()
    }

    @Test func reResolvesWhenTheFirstURLFails() async throws {
        let good = try AudioFixture.tone(seconds: 6)
        let resolver = FakeResolver(urls: [AudioFixture.missing, good])
        let engine = AVPlaybackEngine(resolver: resolver)
        let log = EventLog()
        log.attach(to: engine)
        try await engine.load(track, startAt: 0, autoplay: true)
        #expect(await waitUntil { log.lastState == .playing && engine.currentTime > 0.5 })
        #expect(resolver.calls == 2)
        #expect(engine.recoveryCount == 1)
        #expect(log.failures.isEmpty)
        engine.stop()
    }

    @Test func midTrackFailureResumesAtTheSamePosition() async throws {
        let first = try AudioFixture.tone(seconds: 10)
        let fresh = try AudioFixture.copy(of: first)
        let resolver = FakeResolver(urls: [first, fresh])
        let engine = AVPlaybackEngine(resolver: resolver)
        let log = EventLog()
        log.attach(to: engine)
        try await engine.load(track, startAt: 0, autoplay: true)
        #expect(await waitUntil { engine.currentTime >= 2.0 })
        let position = engine.currentTime
        engine.simulateStreamFailure()
        #expect(log.lastState == .buffering)
        #expect(await waitUntil { log.lastState == .playing })
        #expect(resolver.calls == 2)
        let resumed = engine.currentTime
        #expect(resumed >= position - 0.75)
        #expect(resumed < position + 1.5)
        #expect(await waitUntil { engine.currentTime > resumed + 0.5 })
        #expect(log.failures.isEmpty)
        engine.stop()
    }

    @Test func recoveryBypassesTheResolverCache() async throws {
        // The first URL is dead but nominally valid for hours; a cached lookup would return it again.
        let good = try AudioFixture.tone(seconds: 6)
        let resolver = CachingResolver(urls: [AudioFixture.missing, good])
        let engine = AVPlaybackEngine(resolver: resolver)
        let log = EventLog()
        log.attach(to: engine)
        try await engine.load(track, startAt: 0, autoplay: true)
        #expect(await waitUntil { log.lastState == .playing && engine.currentTime > 0.5 })
        #expect(resolver.fetches == 2)
        #expect(engine.recoveryCount == 1)
        #expect(log.failures.isEmpty)
        engine.stop()
    }

    @Test func midTrackRecoveryFetchesAFreshURL() async throws {
        let first = try AudioFixture.tone(seconds: 10)
        let fresh = try AudioFixture.copy(of: first)
        let resolver = CachingResolver(urls: [first, fresh])
        let engine = AVPlaybackEngine(resolver: resolver)
        let log = EventLog()
        log.attach(to: engine)
        try await engine.load(track, startAt: 0, autoplay: true)
        #expect(await waitUntil { engine.currentTime >= 1.0 })
        engine.simulateStreamFailure()
        #expect(await waitUntil { log.lastState == .playing })
        #expect(resolver.fetches == 2)
        engine.stop()
    }

    @Test func givesUpAfterRepeatedFailures() async throws {
        let resolver = FakeResolver(urls: [AudioFixture.missing])
        let engine = AVPlaybackEngine(resolver: resolver)
        engine.maxRecoveryAttempts = 2
        let log = EventLog()
        log.attach(to: engine)
        try await engine.load(track, startAt: 0, autoplay: true)
        #expect(await waitUntil { log.failures.count == 1 })
        #expect(log.lastState == .failed)
        #expect(resolver.calls == 3)
        try await Task.sleep(for: .milliseconds(300))
        #expect(log.failures.count == 1)
        engine.stop()
    }

    @Test func resolverErrorsSurfaceFromLoad() async throws {
        let engine = AVPlaybackEngine(resolver: FakeResolver([.failure(.unplayable("region locked"))]))
        await #expect(throws: ProviderError.unplayable("region locked")) {
            try await engine.load(track, startAt: 0, autoplay: true)
        }
    }

    @Test func reportsTheStreamLengthForLoadedAndPreparedTracks() async throws {
        let url = try AudioFixture.tone(seconds: 2)
        let engine = AVPlaybackEngine(resolver: FakeResolver([.success(PlayableStream(url: url, duration: 406))]))
        var reported: [String: TimeInterval] = [:]
        engine.onDurationResolved = { id, seconds in reported[id] = seconds }
        let next = Track(providerID: "next", provider: .youtubeMusic, title: "Next")
        try await engine.load(track, startAt: 0, autoplay: false)
        engine.prepareNext(next)
        #expect(await waitUntil { reported[next.id] != nil })
        #expect(reported == [track.id: 406, next.id: 406])
        engine.stop()
    }

    @Test func expiredStreamIsRefreshedOnResume() async throws {
        let url = try AudioFixture.tone(seconds: 6)
        let expiring = PlayableStream(url: url, expiresAt: Date().addingTimeInterval(5))
        let resolver = FakeResolver([.success(expiring), .success(PlayableStream(url: url))])
        let engine = AVPlaybackEngine(resolver: resolver)
        let log = EventLog()
        log.attach(to: engine)
        try await engine.load(track, startAt: 1, autoplay: false)
        engine.play()
        #expect(await waitUntil { log.lastState == .playing })
        #expect(resolver.calls == 2)
        #expect(engine.currentTime >= 0.9)
        engine.stop()
    }

    @Test func supersededLoadThrowsCancellation() async throws {
        let url = try AudioFixture.tone(seconds: 4)
        let resolver = FakeResolver(urls: [url])
        resolver.delay = 0.3
        let engine = AVPlaybackEngine(resolver: resolver)
        let first = Task { try await engine.load(track, startAt: 0, autoplay: true) }
        try await Task.sleep(for: .milliseconds(100)) // first load is now waiting on the resolver
        try await engine.load(nextTrack, startAt: 0, autoplay: true)
        await #expect(throws: CancellationError.self) { try await first.value }
        engine.stop()
    }

    @Test func cancelledCallerNeverLoads() async throws {
        let url = try AudioFixture.tone(seconds: 4)
        let resolver = FakeResolver(urls: [url])
        let engine = AVPlaybackEngine(resolver: resolver)
        let log = EventLog()
        log.attach(to: engine)
        let load = Task { try await engine.load(track, startAt: 0, autoplay: true) }
        load.cancel()
        await #expect(throws: CancellationError.self) { try await load.value }
        #expect(resolver.calls == 0)
        #expect(log.states.isEmpty)
        #expect(engine.duration == nil)
    }

    @Test func stopDuringLoadKeepsTheEngineSilent() async throws {
        let url = try AudioFixture.tone(seconds: 4)
        let resolver = FakeResolver(urls: [url])
        resolver.delay = 0.3
        let engine = AVPlaybackEngine(resolver: resolver)
        let log = EventLog()
        log.attach(to: engine)
        let load = Task { try await engine.load(track, startAt: 0, autoplay: true) }
        try await Task.sleep(for: .milliseconds(100)) // waiting on the resolver
        engine.stop()
        await #expect(throws: CancellationError.self) { try await load.value }
        try await Task.sleep(for: .milliseconds(300))
        #expect(log.lastState == .idle)
        #expect(engine.duration == nil)
        #expect(!engine.isTimeObserverAttached)
    }

    @Test func doubledDirectStreamDurationFallsBackToTheCatalog() {
        #expect(AVPlaybackEngine.playableDuration(reported: 400, expected: 200) == 200)
        // The service rounds: the audio's own length counts, as for the kept file.
        #expect(AVPlaybackEngine.playableDuration(reported: 320.14, expected: 161) == 160.07)
        #expect(AVPlaybackEngine.playableDuration(reported: 390, expected: 200) == 200)
        #expect(AVPlaybackEngine.playableDuration(reported: 201.5, expected: 200) == 201.5)
        #expect(AVPlaybackEngine.playableDuration(reported: 180, expected: nil) == 180)
        #expect(AVPlaybackEngine.playableDuration(reported: .nan, expected: 200) == nil)
        #expect(AVPlaybackEngine.playableDuration(reported: nil, expected: 200) == nil)
    }

    /// The editor tells before a song is open whether iOS will report it twice as long: YouTube's own file, streamed or kept, but
    /// not the flat one a PC keeps of it, nor HLS.
    @Test func whichStreamsAreReportedDouble() throws {
        func box(_ type: String, _ bytes: Int = 4) -> Data { Data([0, 0, 0, UInt8(8 + bytes)]) + Data(type.utf8) + Data(count: bytes) }
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString, isDirectory: true)
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: folder) }
        func kept(_ boxes: [String]) throws -> PlayableStream {
            let file = folder.appendingPathComponent(boxes.joined() + ".m4a")
            try boxes.map { box($0) }.reduce(Data(), +).write(to: file)
            return PlayableStream(url: file, duration: 160)
        }
        #expect(AVPlaybackEngine.isReportedDouble(try kept(["ftyp", "moov", "sidx", "moof", "mdat"])))
        #expect(!AVPlaybackEngine.isReportedDouble(try kept(["ftyp", "moov", "mdat"])))
        #expect(!AVPlaybackEngine.isReportedDouble(try kept(["ftyp", "mdat", "moov"])))
        #expect(!AVPlaybackEngine.isReportedDouble(PlayableStream(url: folder.appendingPathComponent("gone.m4a"))))
        let url = URL(string: "https://example.com/audio")!
        #expect(AVPlaybackEngine.isReportedDouble(PlayableStream(url: url, silenceSource: .indexed(url: url, headers: [:], initRange: 0...1, indexRange: 2...3))))
        #expect(!AVPlaybackEngine.isReportedDouble(PlayableStream(url: url, silenceSource: .hls(url: url, headers: [:]))))
        #expect(!AVPlaybackEngine.isReportedDouble(PlayableStream(url: url)))
    }

    /// The editor counts a transition back from the end the player will find, also for a song measured before that was known
    /// (it holds the service's rounded length).
    @Test func theEditorPlansWithTheEndThePlayerFound() {
        let analyzer = FlowAnalyzer(file: nil)
        let measured = FlowInfo(intro: nil, tail: nil, lead: 0, length: 161)
        #expect(analyzer.sized(measured, id: "a").length == 161)
        analyzer.lasts("a", 160.07)
        #expect(analyzer.sized(measured, id: "a").length == 160.07)
        #expect(analyzer.sized(measured, id: "b").length == 161)
        analyzer.lasts("a", 0)
        analyzer.lasts("a", .nan)
        #expect(analyzer.sized(measured, id: "a").length == 160.07)
    }

    @Test func handsOffToThePreparedTrackWithoutReloading() async throws {
        let a = try AudioFixture.tone(seconds: 2, frequency: 440)
        let b = try AudioFixture.tone(seconds: 4, frequency: 660)
        let resolver = FakeResolver(urls: [a, b])
        let engine = AVPlaybackEngine(resolver: resolver)
        let log = EventLog()
        log.attach(to: engine)
        try await engine.load(track, startAt: 0, autoplay: true)
        engine.prepareNext(nextTrack)
        #expect(await waitUntil { engine.standbyTrackID == nextTrack.id })
        #expect(await waitUntil { log.finishedCount == 1 })
        // The engine already started the next track; the controller's load adopts it.
        try await engine.load(nextTrack, startAt: 0, autoplay: true)
        #expect(resolver.calls == 2)
        #expect(await waitUntil { engine.currentTime > 0.5 && log.lastState == .playing })
        #expect(engine.duration.map { abs($0 - 4) < 0.2 } == true)
        engine.stop()
    }

    /// The song after this one can't be found: told at once, not when its turn comes, and no transition into it is shown.
    @Test func aNextSongThatDoesntOpenIsToldAtOnce() async throws {
        let (transition, wanted) = (AVPlaybackEngine.transition, AVPlaybackEngine.flowWantedCheck)
        defer { (AVPlaybackEngine.transition, AVPlaybackEngine.flowWantedCheck) = (transition, wanted) }
        AVPlaybackEngine.transition = { _, _ in TransitionChoice(style: .fade) }
        AVPlaybackEngine.flowWantedCheck = { true }
        let resolver = FakeResolver([.success(PlayableStream(url: try AudioFixture.tone(seconds: 6))), .failure(.notFound)])
        let engine = AVPlaybackEngine(resolver: resolver)
        engine.volume = 0
        var failed: [String] = []
        engine.onPrepareFailed = { id, error in
            failed.append(id)
            #expect(LoadFailures.isFinal(error))
        }
        try await engine.load(track, startAt: 0, autoplay: true)
        engine.prepareNext(nextTrack)
        #expect(await waitUntil { failed == [nextTrack.id] })
        #expect(await waitUntil { engine.currentTime > 2 })
        // It doesn't try again by itself.
        #expect(resolver.calls == 2 && failed.count == 1 && FlowMarker.shared.mark == nil)
        engine.prepareNext(nextTrack)
        #expect(await waitUntil { failed.count == 2 })
        // Not about one that isn't next any more.
        resolver.delay = 0.3
        engine.prepareNext(Track(providerID: "other", provider: .youtubeMusic, title: "Other"))
        engine.prepareNext(nil)
        try await Task.sleep(for: .seconds(0.6))
        #expect(failed.count == 2)
        engine.stop()
    }

    @Test func crossfadeOverlapsTracks() async throws {
        let a = try AudioFixture.tone(seconds: 4, frequency: 440)
        let b = try AudioFixture.tone(seconds: 4, frequency: 880)
        let resolver = FakeResolver(urls: [a, b])
        let engine = AVPlaybackEngine(resolver: resolver)
        engine.crossfadeDuration = 1.5
        let log = EventLog()
        log.attach(to: engine)
        try await engine.load(track, startAt: 0, autoplay: true)
        engine.prepareNext(nextTrack)
        #expect(await waitUntil { engine.isCrossfading })
        #expect(log.finishedCount == 1)
        try await engine.load(nextTrack, startAt: 0, autoplay: true)
        #expect(engine.isCrossfading) // adopting doesn't cut the fade short
        #expect(await waitUntil { !engine.isCrossfading })
        #expect(resolver.calls == 2)
        #expect(log.lastState == .playing)
        engine.stop()
    }

    /// The next song waits at the place chosen in it. Next pressed then: it starts at its beginning, not there.
    @Test func nextStartsASongThatWaitsAtItsPlaceAtItsBeginning() async throws {
        let url = try AudioFixture.tone(seconds: 12)
        let engine = AVPlaybackEngine(resolver: FakeResolver(urls: [url]))
        let log = EventLog()
        log.attach(to: engine)
        let (transition, wanted) = (AVPlaybackEngine.transition, AVPlaybackEngine.flowWantedCheck)
        defer { (AVPlaybackEngine.transition, AVPlaybackEngine.flowWantedCheck) = (transition, wanted) }
        AVPlaybackEngine.transition = { _, _ in TransitionChoice(style: .fade, beats: 4, outAt: 10_000, inAt: 6000) }
        AVPlaybackEngine.flowWantedCheck = { true }
        try await engine.load(track, startAt: 4, autoplay: true)
        engine.prepareNext(nextTrack)
        #expect(await waitUntil(timeout: 5) { engine.standbyTime.map { abs($0 - 6) < 0.1 } ?? false })
        #expect(log.finishedCount == 0)
        try await engine.load(nextTrack, startAt: 0, autoplay: true)
        #expect(engine.activeTrack?.id == nextTrack.id && engine.currentTime < 1)
        #expect(await waitUntil { engine.currentTime > 0.3 })
        #expect(engine.currentTime < 3)
        engine.stop()
    }

    /// In a pause no tick plans: a change of Flow is shown all the same, and starts nothing.
    @Test func aChangeOfFlowInAPauseIsShownAtOnce() async throws {
        let url = try AudioFixture.tone(seconds: 12)
        let engine = AVPlaybackEngine(resolver: FakeResolver(urls: [url]))
        // Near its end a song is planned without its beat: nothing is measured here.
        try await engine.load(track, startAt: 6, autoplay: false)
        engine.prepareNext(nextTrack)
        #expect(await waitUntil { engine.standbyTrackID == nextTrack.id })
        let (transition, wanted) = (AVPlaybackEngine.transition, AVPlaybackEngine.flowWantedCheck)
        defer { (AVPlaybackEngine.transition, AVPlaybackEngine.flowWantedCheck) = (transition, wanted) }
        AVPlaybackEngine.transition = { _, _ in TransitionChoice() }
        AVPlaybackEngine.flowWantedCheck = { true }
        // Shown once the next song is open.
        engine.flowChanged()
        #expect(await waitUntil { FlowMarker.shared.mark != nil })
        let mark = FlowMarker.shared.mark
        #expect(mark?.trackID == track.id && mark?.nextID == nextTrack.id && mark?.begun == false)
        // Moved past it: planned from there, or none, never left behind the place.
        engine.seek(to: 11)
        #expect(await waitUntil { FlowMarker.shared.mark.map { $0.start > 10.7 } ?? true })
        AVPlaybackEngine.flowWantedCheck = { false }
        engine.flowChanged()
        #expect(FlowMarker.shared.mark == nil)
        #expect(!engine.isTimeObserverAttached && engine.activePlayer.rate == 0)
        engine.stop()
    }

    @Test func loudnessGain() {
        #expect(AVPlaybackEngine.gain(forLoudnessDB: nil) == 1)
        #expect(AVPlaybackEngine.gain(forLoudnessDB: 0) == 1)
        #expect(abs(AVPlaybackEngine.gain(forLoudnessDB: 6) - 0.501) < 0.001)
        #expect(abs(AVPlaybackEngine.gain(forLoudnessDB: 40) - 0.251) < 0.001) // clamped at -12 dB
        #expect(abs(AVPlaybackEngine.gain(forLoudnessDB: -40) - 1.995) < 0.001) // clamped at +6 dB
        #expect(AVPlaybackEngine.gain(forLoudnessDB: .nan) == 1)
    }

    @Test func normalizationAppliesStreamLoudness() async throws {
        let url = try AudioFixture.tone(seconds: 3)
        let engine = AVPlaybackEngine(resolver: FakeResolver([.success(PlayableStream(url: url, loudnessDB: 6))]))
        try await engine.load(track, startAt: 0, autoplay: false)
        #expect(abs(engine.activeGain - 0.501) < 0.001)
        engine.stop()
    }

    /// A player can't go past full volume: what a quiet song gets on top is applied to the sound itself.
    @Test func aQuietSongIsTurnedUpInItsSound() async throws {
        let url = try AudioFixture.tone(seconds: 3)
        let engine = AVPlaybackEngine(resolver: FakeResolver([.success(PlayableStream(url: url, loudnessDB: -4))]))
        try await engine.load(track, startAt: 0, autoplay: true)
        #expect(abs(engine.activeGain - 1.585) < 0.001)
        #expect(await waitUntil { engine.activeTapGain.map { abs($0 - 1.585) < 0.001 } == true })
        // Turned down to half, the player has room for it.
        engine.volume = 0.5
        #expect(await waitUntil { engine.activeTapGain.map { abs($0 - 1) < 0.001 } ?? true })
        #expect(await waitUntil { engine.currentTime > 0.5 })
        engine.stop()
    }

    /// The player tries a song again that the connection stopped, and skips one that can't play: the engine says which.
    @Test func saysWhenTheConnectionFailed() async throws {
        let url = try AudioFixture.tone(seconds: 3)
        for connection in [true, false] {
            let engine = AVPlaybackEngine(resolver: FakeResolver(urls: [url]))
            engine.maxRecoveryAttempts = 0
            let log = EventLog()
            log.attach(to: engine)
            try await engine.load(track, startAt: 0, autoplay: true)
            engine.simulateStreamFailure("The operation could not be completed", connection: connection)
            #expect(log.failures.count == 1)
            #expect(engine.failedForConnection == connection)
            engine.stop()
        }
    }

    /// The player tells the old place until a seek lands: passed on, it sent the lyrics there, back and there again.
    @Test func aSeekNeverTellsTheOldPlaceAgain() async throws {
        let url = try AudioFixture.tone(seconds: 60)
        let engine = AVPlaybackEngine(resolver: FakeResolver(urls: [url]))
        let log = EventLog()
        log.attach(to: engine)
        try await engine.load(track, startAt: 0, autoplay: true)
        #expect(await waitUntil { engine.currentTime > 0.6 })
        log.clear()
        // Several in quick order: the last one counts.
        engine.seek(to: 20)
        engine.seek(to: 30)
        engine.seek(to: 50)
        #expect(await waitUntil { log.places.last.map { $0 > 50.6 } == true })
        #expect(log.places.allSatisfy { $0 >= 49.9 })
        log.clear()
        engine.seek(to: 5)
        #expect(await waitUntil { log.places.last.map { $0 > 5.6 && $0 < 10 } == true })
        #expect(log.places.allSatisfy { $0 < 10 })
        engine.stop()
    }

    @Test func aSeekWhileTheSongLoadsIsKept() async throws {
        let url = try AudioFixture.tone(seconds: 6)
        let resolver = FakeResolver(urls: [url])
        resolver.delay = 0.3
        let engine = AVPlaybackEngine(resolver: resolver)
        let track = track
        let loading = Task { try await engine.load(track, startAt: 0, autoplay: false) }
        #expect(await waitUntil { resolver.calls == 1 })
        engine.seek(to: 4)
        try await loading.value
        #expect(abs(engine.currentTime - 4) < 0.1)
        #expect(engine.restart() == 0)
        engine.stop()
    }
}

/// End-to-end through `PlayerController` with the real engine.
@MainActor
@Suite(.serialized)
struct ControllerWithAVEngineTests {
    @Test func controllerAdvancesAcrossRealTracks() async throws {
        let a = try AudioFixture.tone(seconds: 2, frequency: 440)
        let b = try AudioFixture.tone(seconds: 3, frequency: 550)
        let resolver = FakeResolver(urls: [a, b])
        let engine = AVPlaybackEngine(resolver: resolver)
        let player = PlayerController(scheduler: ManualScheduler())
        player.register(EngineProvider(engine: engine))
        player.autoplay = false
        let tracks = makeTracks(2, duration: 2)
        player.play(tracks)
        #expect(await waitUntil { player.state == .playing })
        #expect(await waitUntil(timeout: 8) { player.current?.id == tracks[1].id && player.currentTime > 0.3 })
        #expect(player.state == .playing)
        #expect(resolver.calls == 2)
        #expect(await waitUntil(timeout: 8) { player.state == .ended })
        player.clearQueue()
    }
}
