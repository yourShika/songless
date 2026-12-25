import Foundation
import OpenMusicCore
import Testing
@testable import YouTubeMusicKit

/// YouTube Music in memory: every search is kept and answered by the handler. Nothing leaves the process.
final class SearchStub: URLProtocol, @unchecked Sendable {
    struct Asked: Sendable, Equatable {
        var text: String
        var isForVideos: Bool
    }

    private static let lock = NSLock()
    nonisolated(unsafe) private static var handler: @Sendable (Asked) -> (Int, String) = { _ in (200, SearchStub.nothing) }
    nonisolated(unsafe) private static var asked: [Asked] = []

    static func reset(_ handler: @escaping @Sendable (Asked) -> (Int, String)) {
        lock.withLock {
            self.handler = handler
            asked = []
        }
    }

    static var searches: [Asked] { lock.withLock { asked } }
    static let nothing = #"{"contents":{"sectionListRenderer":{"contents":[{"itemSectionRenderer":{"contents":[{"messageRenderer":{"text":{"runs":[{"text":"No results"}]}}}]}}]}}}"#

    /// A results page with these songs, as YouTube Music lists them: id, title, artist, length, kind.
    static func page(_ songs: [(id: String, title: String, artist: String, length: String, kind: String)]) -> String {
        let items = songs.map { song in
            #"""
            {"musicResponsiveListItemRenderer":{"flexColumns":[
            {"musicResponsiveListItemFlexColumnRenderer":{"text":{"runs":[{"text":"\#(song.title)","navigationEndpoint":{"watchEndpoint":{"videoId":"\#(song.id)","watchEndpointMusicSupportedConfigs":{"watchEndpointMusicConfig":{"musicVideoType":"MUSIC_VIDEO_TYPE_\#(song.kind)"}}}}}]}}},
            {"musicResponsiveListItemFlexColumnRenderer":{"text":{"runs":[{"text":"\#(song.artist)","navigationEndpoint":{"browseEndpoint":{"browseId":"UC\#(song.id)","browseEndpointContextSupportedConfigs":{"browseEndpointContextMusicConfig":{"pageType":"MUSIC_PAGE_TYPE_ARTIST"}}}}},{"text":" \u2022 "},{"text":"\#(song.length)"}]}}}],
            "playlistItemData":{"videoId":"\#(song.id)"}}}
            """#
        }
        return #"{"contents":{"tabbedSearchResultsRenderer":{"tabs":[{"tabRenderer":{"content":{"sectionListRenderer":{"contents":[{"musicShelfRenderer":{"contents":["#
            + items.joined(separator: ",") + "]}}]}}}}]}}}"
    }

    override class func canInit(with request: URLRequest) -> Bool { true }
    override class func canonicalRequest(for request: URLRequest) -> URLRequest { request }

    override func startLoading() {
        guard let url = request.url else { return }
        var (code, text) = (200, "")
        if url.path.hasSuffix("/search") {
            let body = request.httpBody ?? request.httpBodyStream.map(Self.read) ?? Data()
            let json = (try? JSONSerialization.jsonObject(with: body)) as? [String: Any]
            let asked = Asked(text: json?["query"] as? String ?? "", isForVideos: (json?["params"] as? String)?.hasPrefix("EgWKAQIQ") == true)
            let handler = Self.lock.withLock {
                Self.asked.append(asked)
                return Self.handler
            }
            (code, text) = handler(asked)
        }
        let response = HTTPURLResponse(url: url, statusCode: code, httpVersion: "HTTP/1.1", headerFields: ["Content-Type": "application/json"])!
        client?.urlProtocol(self, didReceive: response, cacheStoragePolicy: .notAllowed)
        client?.urlProtocol(self, didLoad: Data(text.utf8))
        client?.urlProtocolDidFinishLoading(self)
    }

    private static func read(_ stream: InputStream) -> Data {
        stream.open()
        defer { stream.close() }
        var data = Data(), buffer = [UInt8](repeating: 0, count: 4096)
        while case let count = stream.read(&buffer, maxLength: buffer.count), count > 0 { data.append(contentsOf: buffer[0..<count]) }
        return data
    }

    override func stopLoading() {}
}

private extension InnerTubeClient {
    func keepPlayerAnswer(_ info: PlayerInfo, videoId: String, profile: InnerTubeProfile) {
        playerAnswers["\(profile.clientName)|\(videoId)"] = (Date(), info)
    }
}

/// How a copy is looked for on YouTube Music: which searches, how many at most, and what counts as no answer.
@MainActor
@Suite(.serialized) struct StandInSearchTests {
    private func provider() -> YouTubeMusicProvider {
        let config = URLSessionConfiguration.ephemeral
        config.protocolClasses = [SearchStub.self]
        return YouTubeMusicProvider(client: InnerTubeClient(configuration: config), validateAccount: { _ in AccountInfo(name: "A") })
    }

    private func song(_ id: String, _ title: String = "Lena Fuchs - Quiet Harbour", artist: String = "harbourtapes") -> Track {
        Track(providerID: "search-" + id, provider: .soundcloud, title: title, artists: [ArtistRef(name: artist)], duration: 200)
    }

    @Test func threeSearchesAtMostAndNoneAgain() async throws {
        let provider = provider(), song = song("a", "Quiet Harbour")
        SearchStub.reset { _ in (200, SearchStub.nothing) }
        #expect(try await provider.findSong(song) == nil)
        let first = SearchStub.searches
        #expect(first == [.init(text: "harbourtapes Quiet Harbour", isForVideos: false), .init(text: "Quiet Harbour", isForVideos: false),
                          .init(text: "harbourtapes Quiet Harbour", isForVideos: true)])
        // That there is none is kept for a while, until the listener taps the song.
        #expect(try await provider.findSong(song) == nil)
        #expect(SearchStub.searches.count == 3)
        StandInMemory.forget(song.id)
        #expect(try await self.provider().findSong(song) == nil)
        #expect(SearchStub.searches.count == 6)
    }

    @Test func theFirstSearchThatFindsItIsTheLast() async throws {
        SearchStub.reset { _ in (200, SearchStub.page([("aaaaaaaaaaa", "Quiet Harbour (8D Audio)", "Lena Fuchs", "3:20", "UGC"),
                                                       ("bbbbbbbbbbb", "Quiet Harbour", "Lena Fuchs", "3:20", "ATV")])) }
        let copy = try #require(try await provider().findSong(song("b")))
        #expect(copy.providerID == "bbbbbbbbbbb")
        #expect(copy.extra["substituteFor"] == song("b").id && copy.extra["substituteTitle"] == "Quiet Harbour")
        #expect(SearchStub.searches.count == 1)
    }

    @Test func anotherRecordingIsNoCopy() async throws {
        SearchStub.reset { _ in (200, SearchStub.page([("aaaaaaaaaaa", "Quiet Harbour (8D Audio)", "Lena Fuchs", "3:20", "UGC"),
                                                       ("ccccccccccc", "Quiet Harbour (Sped Up)", "Lena Fuchs", "3:18", "UGC")])) }
        #expect(try await provider().findSong(song("c")) == nil)
        // It is one for the song that is such a recording itself.
        let spedUp = Track(providerID: "search-c2", provider: .soundcloud, title: "Quiet Harbour (Sped Up)", artists: [ArtistRef(name: "Lena Fuchs")], duration: 198)
        #expect(try await provider().findSong(spedUp)?.providerID == "ccccccccccc")
    }

    @Test func aCopyThatDidntPlayIsLeftOut() async throws {
        SearchStub.reset { _ in (200, SearchStub.page([("ddddddddddd", "Quiet Harbour", "Lena Fuchs", "3:20", "ATV"),
                                                       ("eeeeeeeeeee", "Quiet Harbour", "Lena Fuchs", "3:20", "OMV")])) }
        let song = song("d")
        StandInMemory.noteBroken("youtubeMusic:ddddddddddd", for: song.id)
        #expect(try await provider().findSong(song)?.providerID == "eeeeeeeeeee")
    }

    @Test func aSearchThatFailedIsNoAnswer() async throws {
        let song = song("e")
        SearchStub.reset { $0.isForVideos ? (200, SearchStub.nothing) : (503, "{}") }
        await #expect(throws: ProviderError.self) { try await provider().findSong(song) }
        #expect(!StandInMemory.hasNone(song.id, on: .youtubeMusic))
    }

    @Test func aChosenCopyNeedsNoSearch() async throws {
        let song = song("f")
        StandInChoices.set(Track(providerID: "fffffffffff", provider: .youtubeMusic, title: "Quiet Harbour (8D Audio)", duration: 200), for: song.id)
        defer { StandInChoices.set(nil, for: song.id) }
        SearchStub.reset { _ in (200, SearchStub.nothing) }
        #expect(try await provider().findSong(song)?.providerID == "fffffffffff")
        #expect(SearchStub.searches.isEmpty)
    }

    @Test func theListenersOwnSearchTakesTwoAtMostAndShowsEveryRecording() async throws {
        SearchStub.reset { asked in
            asked.isForVideos ? (200, SearchStub.page([("ggggggggggg", "Lena Fuchs - Quiet Harbour (8D Audio)", "uploads", "3:20", "UGC")]))
                : (200, SearchStub.page([("hhhhhhhhhhh", "Quiet Harbour", "Lena Fuchs", "3:20", "ATV")]))
        }
        // The song itself, skipped: nothing stands in for it yet.
        let found = try await provider().standInVersions(for: song("g"))
        #expect(found.map(\.providerID) == ["hhhhhhhhhhh", "ggggggggggg"])
        #expect(SearchStub.searches.count == 2)
    }

    // MARK: The Canvas of one of the listener's files

    @MainActor private final class Asked {
        var hook: [String] = [], devices: [String] = []
    }

    /// `answers`: what the hook says, one after the other, then no.
    private func canvasOfAFile(_ id: String, answers: [Bool]) async -> (clip: CanvasClip?, asked: Asked) {
        let asked = Asked(), wait = YouTubeMusicProvider.canvasAfter
        YouTubeMusicProvider.canvasAfter = 0.01
        YouTubeMusicProvider.canvasElsewhere = { song, _ in
            await MainActor.run { asked.devices.append(song) }
            return nil
        }
        YouTubeMusicProvider.canvasMayAsk = { song in
            asked.hook.append(song)
            return asked.hook.count <= answers.count && answers[asked.hook.count - 1]
        }
        defer {
            YouTubeMusicProvider.canvasAfter = wait
            YouTubeMusicProvider.canvasElsewhere = nil
            YouTubeMusicProvider.canvasMayAsk = nil
        }
        SearchStub.reset { _ in (200, SearchStub.nothing) }
        let file = Track(providerID: id, provider: .local, title: "Quiet Harbour", artists: [ArtistRef(name: "Lena Fuchs")], duration: 200)
        return (await provider().canvasClip(for: file), asked)
    }

    @Test func aCanvasIsntLookedForOnceNobodyMayBeAsked() async {
        // From the start: not the other devices either.
        var (clip, asked) = await canvasOfAFile("canvas-a", answers: [])
        #expect(clip == nil && asked.devices.isEmpty && SearchStub.searches.isEmpty)
        #expect(asked.hook.allSatisfy { $0 == "local:canvas-a" } && !asked.hook.isEmpty)
        // A Private Session begins during the wait: before the devices and before the wait it was fine.
        (clip, asked) = await canvasOfAFile("canvas-b", answers: [true, true])
        #expect(clip == nil && asked.devices == ["local:canvas-b"] && SearchStub.searches.isEmpty)
        // Neither is a miss: it is looked for again afterwards.
        #expect(!CanvasMisses.isResting("local:canvas-a") && !CanvasMisses.isResting("local:canvas-b"))
    }

    /// Cutting fails (there is no such file), and a Private Session begins before the third attempt.
    @MainActor @Test func aClipIsntTriedAgainOnceNobodyMayBeAsked() async {
        let asked = Asked()
        YouTubeMusicProvider.canvasMayAsk = { song in
            asked.hook.append(song)
            return asked.hook.count < 2
        }
        defer { YouTubeMusicProvider.canvasMayAsk = nil }
        let gone = FileManager.default.temporaryDirectory.appendingPathComponent("no-such-clip-\(UUID().uuidString).mp4")
        let format = PlayerInfo.Format(itag: 137, mimeType: "video/mp4", bitrate: 1, url: gone, isCiphered: false, contentLength: nil, loudnessDb: nil,
                                       audioTrackDefault: false, initRange: 0...9, indexRange: 10...19)
        await #expect(throws: (any Error).self) {
            try await YouTubeMusicProvider.saveClip(format: format, url: gone, userAgent: "test", start: 0, length: 8,
                                                    to: gone.appendingPathExtension("part"), song: "local:canvas-c", pause: 0.01)
        }
        // Before the second attempt and before the third.
        #expect(asked.hook == ["local:canvas-c", "local:canvas-c"])
    }

    // MARK: The text under an upload

    private func resolver(description: String) async throws -> YouTubeStreamResolver {
        let client = InnerTubeClient()
        let answer: JSONObject = ["playabilityStatus": ["status": "OK"],
                                  "videoDetails": ["videoId": "iiiiiiiiiii", "title": "Quiet Harbour", "lengthSeconds": "200", "shortDescription": description]]
        await client.keepPlayerAnswer(PlayerInfo(answer), videoId: "iiiiiiiiiii", profile: .visionOS)
        return YouTubeStreamResolver(client: client) { videoId in
            .init(stream: PlayableStream(url: URL(string: "https://example.invalid/\(videoId)")!, expiresAt: Date().addingTimeInterval(6 * 3600)), client: "TEST", itag: 140)
        }
    }

    private func upload(for song: Track?, kind: String = "MUSIC_VIDEO_TYPE_UGC") -> Track {
        var copy = Track(providerID: "iiiiiiiiiii", provider: .youtubeMusic, title: "Quiet Harbour", artists: [ArtistRef(name: "Lena Fuchs")], duration: 200)
        copy.extra["musicVideoType"] = kind
        copy.extra["substituteTitle"] = "Quiet Harbour"
        copy.extra["substituteFor"] = song?.id
        return copy
    }

    @Test func anUploadThatSaysItIsAnotherRecordingIsNoCopy() async throws {
        let resolver = try await resolver(description: "Quiet Harbour 8D Audio\nUse headphones"), song = song("i")
        do {
            _ = try await resolver.resolveStream(for: upload(for: song))
            Issue.record("it played")
        } catch {
            #expect(LoadFailures.isFinal(error))
        }
        // Not asked of a song that stands in for none, an official one, the match of one of the listener's files, and the one
        // the listener chose.
        _ = try await resolver.resolveStream(for: upload(for: Track(providerID: "0a", provider: .local, title: "Quiet Harbour")))
        _ = try await resolver.resolveStream(for: upload(for: nil))
        _ = try await resolver.resolveStream(for: upload(for: song, kind: "MUSIC_VIDEO_TYPE_ATV"))
        StandInChoices.set(upload(for: song), for: song.id)
        defer { StandInChoices.set(nil, for: song.id) }
        _ = try await resolver.resolveStream(for: upload(for: song))
    }

    @Test func anUploadThatSaysNothingPlays() async throws {
        let resolver = try await resolver(description: "Thanks for listening\nhttps://example.invalid/8d-audio")
        _ = try await resolver.resolveStream(for: upload(for: song("j")))
    }

    // MARK: When no answer came

    @Test func aSongIsntGoneBecauseYouTubeDidntAnswer() async throws {
        let config = URLSessionConfiguration.ephemeral
        config.protocolClasses = [FailingPlayer.self]
        let resolver = YouTubeStreamResolver(client: InnerTubeClient(configuration: config))
        do {
            _ = try await resolver.resolveStream(for: Track(providerID: "kkkkkkkkkkk", provider: .youtubeMusic, title: "Quiet Harbour"))
            Issue.record("it played")
        } catch {
            #expect(!LoadFailures.isFinal(error), "\(error)")
        }
    }

    /// A YouTube that has trouble.
    final class FailingPlayer: URLProtocol, @unchecked Sendable {
        override class func canInit(with request: URLRequest) -> Bool { true }
        override class func canonicalRequest(for request: URLRequest) -> URLRequest { request }
        override func startLoading() {
            let response = HTTPURLResponse(url: request.url!, statusCode: 503, httpVersion: "HTTP/1.1", headerFields: nil)!
            client?.urlProtocol(self, didReceive: response, cacheStoragePolicy: .notAllowed)
            client?.urlProtocol(self, didLoad: Data("{}".utf8))
            client?.urlProtocolDidFinishLoading(self)
        }
        override func stopLoading() {}
    }
}
