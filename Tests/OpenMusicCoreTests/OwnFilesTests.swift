import AVFoundation
import Foundation
import Testing
@testable import OpenMusicCore

private func own(_ id: String) -> Track {
    Track(providerID: id, provider: .local, title: "Testton \(id)", artists: [ArtistRef(name: "Generator")], duration: 60)
}

private let match = Track(providerID: "m1", provider: .youtubeMusic, title: "Testton a", artists: [ArtistRef(name: "Generator")], duration: 60)

/// The listener's own files in the player (C#: `OwnFilesTests`).
@MainActor
struct OwnFilesPlayerTests {
    /// The own files play on YouTube Music's engine, as in the app. `matched`: the ids of the files that have `match`.
    private func make(_ matched: String...) -> (PlayerController, youtube: FakeProvider, spotify: FakeProvider) {
        let player = PlayerController(), youtube = FakeProvider(), spotify = FakeProvider(id: .spotify)
        let files = FakeProvider(id: .local, engine: youtube.engine)
        files.capabilities = .playback
        for provider in [youtube, spotify, files] { player.register(provider) }
        player.autoplay = false
        player.matchOf = { matched.contains($0.id) ? match : nil }
        return (player, youtube, spotify)
    }

    @Test func aFilePlaysOnTheServicesEngine() async {
        let (player, youtube, spotify) = make()
        player.play([own("a"), makeTracks(1, prefix: "s")[0]])
        #expect(await waitUntil { player.state == .playing })
        #expect(youtube.engine.loads.map(\.trackID) == ["local:a"])
        #expect(spotify.engine.loads.isEmpty)
    }

    @Test func aRadioStartsFromTheMatch() async {
        let (player, youtube, spotify) = make("local:a")
        youtube.radioResult = [match] + makeTracks(3, prefix: "r")
        await player.playRadio(seed: own("a"))
        #expect(youtube.radioCalls == ["youtubeMusic:m1"])
        #expect(player.queue.map(\.track.id) == ["local:a", "youtubeMusic:r0", "youtubeMusic:r1", "youtubeMusic:r2"])
        // What other devices get to see is the match's.
        #expect(player.currentContext == .radio(title: "Testton a", seedID: "m1", provider: .youtubeMusic))
        #expect(spotify.radioCalls.isEmpty)
        // Without one the song plays by itself.
        await player.playRadio(seed: own("b"))
        #expect(player.queue.map(\.track.id) == ["local:b"])
        #expect(player.currentContext == nil)
        #expect(youtube.radioCalls.count == 1)
    }

    @Test func autoplayGoesOnFromTheMatchOrTheLastSongOfAService() async {
        let (player, youtube, _) = make("local:a")
        player.onAutoplayWithoutMatch = { _ in Issue.record("there is something to start from") }
        player.autoplay = true
        youtube.radioResult = makeTracks(3, prefix: "r")
        player.play([own("a")])
        #expect(await waitUntil { player.queue.filter(\.isAutoplay).count == 3 })
        #expect(youtube.radioCalls == ["youtubeMusic:m1"])

        player.play([makeTracks(1, prefix: "s")[0], own("b"), own("c")])
        #expect(await waitUntil { player.state == .playing && player.current?.providerID == "s0" })
        player.next()
        #expect(await waitUntil { player.queue.contains(where: \.isAutoplay) })
        #expect(youtube.radioCalls == ["youtubeMusic:m1", "youtubeMusic:s0"])
    }

    @Test func withoutAnyMatchAutoplayEndsAndSaysSoOnce() async {
        let (player, youtube, _) = make()
        var told: [String] = []
        player.onAutoplayWithoutMatch = { told.append($0.id) }
        player.autoplay = true
        player.play([own("a"), own("b")])
        #expect(await waitUntil { player.state == .playing })
        player.next()
        #expect(await waitUntil { player.state == .playing && player.current?.id == "local:b" })
        #expect(told.isEmpty)
        youtube.engine.finish()
        #expect(await waitUntil { !told.isEmpty })
        #expect(told == ["local:b"])
        #expect(youtube.radioCalls.isEmpty)
        // Without Autoplay the end is simply the end.
        told = []
        player.autoplay = false
        player.play([own("a")])
        #expect(await waitUntil { player.state == .playing })
        youtube.engine.finish()
        #expect(await waitUntil { player.state == .ended })
        #expect(told.isEmpty)
    }

    @Test func thePlayersProviderCanDoNothingElse() async {
        let engine = AVPlaybackEngine(resolver: FakeResolver([.failure(.notFound)]))
        let files = OwnFilesProvider(engine: engine)
        #expect(files.id == .local)
        #expect(files.capabilities == .playback)
        #expect(files.playbackEngine as AnyObject === engine)
        await #expect(throws: ProviderError.self) { try await files.search("x", scope: .songs) }
        await #expect(throws: ProviderError.self) { try await files.radio(seed: own("a")) }
        await #expect(throws: ProviderError.self) { try await files.lyrics(for: own("a")) }
        await #expect(throws: ProviderError.self) { try await files.setLiked(own("a"), liked: true) }
        await #expect(throws: ProviderError.self) { try await files.album(id: "a") }
    }

    @Test func aFileIsLocal() {
        #expect(PlayableStream(url: URL(fileURLWithPath: "/Test/1.mp3")).isLocal)
        #expect(!PlayableStream(url: URL(string: "https://example.com/1.mp3")!).isLocal)
    }
}

/// Own files in the engine and what it measures. Serialized: they share `OwnFileStreams.shared`, and some run on the clock.
@MainActor
@Suite(.serialized)
struct OwnFilesEngineTests {
    private let folder = FileManager.default.temporaryDirectory.appending(path: "openmusic-tests/own-\(UUID().uuidString)", directoryHint: .isDirectory)

    /// A service that would have a stream for every song: nobody may ask it for one of the listener's files.
    private let service = FakeResolver(urls: [URL(string: "https://example.invalid/1.m4a")!])

    /// `loud` seconds of a tone after `quiet` ones, as WAV.
    private func file(_ path: String, quiet: Double, loud: Double, rate: Double = 8000, volume: Float = 0.2) throws -> URL {
        let url = folder.appending(path: path)
        try FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
        let file = try AVAudioFile(forWriting: url, settings: [AVFormatIDKey: kAudioFormatLinearPCM, AVSampleRateKey: rate, AVNumberOfChannelsKey: 1, AVLinearPCMBitDepthKey: 16])
        let frames = AVAudioFrameCount((quiet + loud) * rate)
        let buffer = try #require(AVAudioPCMBuffer(pcmFormat: file.processingFormat, frameCapacity: frames))
        buffer.frameLength = frames
        let samples = try #require(buffer.floatChannelData)[0]
        for i in 0..<Int(frames) { samples[i] = Double(i) < quiet * rate ? 0 : volume * Float(sin(2 * .pi * 440 * Double(i) / rate)) }
        try file.write(from: buffer)
        return url
    }

    /// Runs `body` while `files` (by song id) are the listener's.
    private func having(_ files: [String: (url: URL, seconds: Double, loudness: Double?)], _ body: () async throws -> Void) async throws {
        let shared = OwnFileStreams.shared, (locate, measured) = (shared.locate, shared.measured)
        shared.locate = { files[$0.id] }
        defer {
            (shared.locate, shared.measured) = (locate, measured)
            try? FileManager.default.removeItem(at: folder)
        }
        try await body()
    }

    @Test func theStreamIsTheSongsOwn() async throws {
        let url = try file("a/01.wav", quiet: 0, loud: 2)
        try await having(["local:a": (url, 2, -3), "local:gone": (folder.appending(path: "gone.wav"), 2, nil)]) {
            let stream = try #require(AVPlaybackEngine.localStream(for: own("a")))
            #expect(stream.url == url)
            #expect(stream.audioID == "local:a")
            #expect(stream.duration == 2)
            #expect(stream.loudnessDB == -3)
            #expect(stream.isOwnFile)
            #expect(AVPlaybackEngine.localStream(for: own("gone")) == nil)
            #expect(AVPlaybackEngine.localStream(for: own("unknown")) == nil)
            // A download is none, whatever its file is called.
            #expect(!PlayableStream(url: url, audioID: "youtubeMusic:a").isOwnFile)
        }
    }

    @Test func aFilePlaysAndIsOpenedAgainOnce() async throws {
        let url = try file("a/01.wav", quiet: 0, loud: 8), before = try Data(contentsOf: url)
        try await having(["local:a": (url, 8, 0)]) {
            let engine = AVPlaybackEngine(resolver: service), log = EventLog()
            engine.volume = 0
            log.attach(to: engine)
            try await engine.load(own("a"), startAt: 0, autoplay: true)
            #expect(await waitUntil { log.lastState == .playing && engine.currentTime > 0.5 })
            engine.simulateStreamFailure()
            #expect(await waitUntil { log.lastState == .playing && engine.recoveryCount == 1 })
            engine.simulateStreamFailure()
            #expect(await waitUntil { !log.failures.isEmpty })
            #expect(log.failures == [OwnFileError.damaged.localizedDescription])
            #expect(engine.recoveryCount == 1)
            engine.stop()
            #expect(service.calls == 0)
            #expect(try Data(contentsOf: url) == before)
        }
    }

    @Test func aFileThatIsGoneAsksNoService() async throws {
        try await having([:]) {
            let engine = AVPlaybackEngine(resolver: service)
            await #expect(throws: OwnFileError.missing) { try await engine.load(own("a"), startAt: 0, autoplay: false) }
            await #expect(throws: OwnFileError.missing) { _ = try await engine.flowStream(for: own("a")) }
            #expect(service.calls == 0)
        }
    }

    @Test func whyAFileDoesNotPlay() throws {
        let url = try file("a/01.wav", quiet: 0, loud: 1)
        #expect(OwnFileStreams.failure(of: url) == .damaged)
        try FileManager.default.removeItem(at: folder)
        #expect(OwnFileStreams.failure(of: url) == .missing)
    }

    /// Two albums each have a "01.wav".
    @Test func filesOfOneNameAreMeasuredApart() async throws {
        let a = try file("a/01.wav", quiet: 3, loud: 5), b = try file("b/01.wav", quiet: 0, loud: 8)
        try await having(["local:a": (a, 8, 0), "local:b": (b, 8, 0)]) {
            let analyzer = SilenceAnalyzer(file: nil)
            let streams = try ["a", "b"].map { try #require(AVPlaybackEngine.localStream(for: own($0))) }
            #expect(SilenceAnalyzer.key(for: own("a"), stream: streams[0]) == "local:a")
            let first = try #require(await analyzer.info(for: own("a"), stream: streams[0]))
            let second = try #require(await analyzer.info(for: own("b"), stream: streams[1]))
            #expect(abs(first.leading - 3) < 0.2)
            #expect(second.leading < 0.2)
        }
    }

    @Test func loudnessIsMeasuredOnceAndTold() async throws {
        let quiet = try file("a/01.wav", quiet: 0, loud: 6, volume: 0.02), loud = try file("b/01.wav", quiet: 0, loud: 6, volume: 0.5)
        try await having([:]) {
            let streams = OwnFileStreams()
            var told: [String: [Double]] = [:]
            streams.measured = { told[$0, default: []].append($1) }
            streams.locate = { $0.providerID == "a" ? (quiet, 6, nil) : (loud, 6, nil) }
            let a = try #require(streams.stream(for: own("a"))), b = try #require(streams.stream(for: own("b")))
            async let once = streams.measure(a)
            async let again = streams.measure(a)
            let (x, y) = await (once, again)
            let z = await streams.measure(b)
            #expect(x == y)
            #expect(told["local:a"] == x.map { [$0] })
            #expect(told["local:b"]?.count == 1)
            let gap = try #require(z) - #require(x)
            #expect(abs(gap - 20 * log10(25)) < 0.5)
            // Known from now on, before the app has kept it.
            #expect(streams.stream(for: own("a"))?.loudnessDB == x)
        }
    }

    /// A set is measured by its first and last seconds, to the same places as whole.
    @Test func aLongFileIsMeasuredByItsEnds() async throws {
        let length = PlayerController.longSetSeconds + 60
        let url = try file("set.wav", quiet: 4, loud: length - 4, rate: 4000)
        let stream = PlayableStream(url: url, duration: length, audioID: "local:set")
        #expect(stream.isMeasuredByPieces)
        #expect(!PlayableStream(url: url, duration: length, audioID: "youtubeMusic:set").isMeasuredByPieces)
        let quiet = try #require(await SilenceAnalyzer.measureEnds(stream))
        #expect(abs(quiet.leading - 4) < 0.2)
        #expect((quiet.trailing ?? 9) < 0.2)
        #expect(abs((quiet.length ?? 0) - length) < 0.1)
        let flow = try #require(await FlowAnalyzer.measureEnds(stream))
        #expect(abs((flow.length ?? 0) - length) < 0.1)
        #expect(await LoudnessAnalyzer.relativeDB(of: stream) != nil)
        try? FileManager.default.removeItem(at: folder)
    }

    @Test func aLongFilesPiecesLieInsideIt() {
        let length = PlayerController.longSetSeconds, starts = LoudnessAnalyzer.pieces(of: length)
        #expect(starts.count == 8)
        #expect(starts.allSatisfy { $0 >= 0 && $0 + LoudnessAnalyzer.piece <= length })
        #expect(zip(starts, starts.dropFirst()).allSatisfy { $1 - $0 > LoudnessAnalyzer.piece })
    }
}
