import Foundation
import OpenMusicCore
import Testing
@testable import SoundCloudKit

/// soundcloud.com, its scripts and api-v2 in memory: every request goes to the handler and is kept, so a test can check
/// what was sent. Nothing leaves the process.
final class SoundCloudStub: URLProtocol, @unchecked Sendable {
    struct Sent: Sendable {
        let url: URL
        let authorization: String?

        var host: String { url.host ?? "" }
        var path: String { url.path }

        /// A query parameter, decoded; nil when the URL has none of that name.
        func query(_ name: String) -> String? {
            URLComponents(url: url, resolvingAgainstBaseURL: false)?.queryItems?.first { $0.name == name }?.value
        }
    }

    struct Reply: Sendable {
        var status = 200
        var body = Data()

        static func json(_ text: String) -> Reply { Reply(body: Data(text.utf8)) }
        static func text(_ text: String) -> Reply { Reply(body: Data(text.utf8)) }
        static func fixture(_ name: String) -> Reply { Reply(body: loadFixture(name)) }
        static func status(_ code: Int, _ body: String = "") -> Reply { Reply(status: code, body: Data(body.utf8)) }
    }

    private static let lock = NSLock()
    nonisolated(unsafe) private static var handler: @Sendable (Sent) -> Reply = { _ in .status(404) }
    nonisolated(unsafe) private static var sent: [Sent] = []

    /// Forgets the requests so far and answers the next ones with `handler`.
    static func reset(_ handler: @escaping @Sendable (Sent) -> Reply) {
        lock.withLock {
            self.handler = handler
            sent = []
        }
    }

    /// Answers the next requests with `handler`, keeping the requests so far.
    static func respond(_ handler: @escaping @Sendable (Sent) -> Reply) {
        lock.withLock { self.handler = handler }
    }

    static var requests: [Sent] { lock.withLock { sent } }

    override class func canInit(with request: URLRequest) -> Bool { true }
    override class func canonicalRequest(for request: URLRequest) -> URLRequest { request }

    override func startLoading() {
        guard let url = request.url else { return }
        let entry = Sent(url: url, authorization: request.value(forHTTPHeaderField: "Authorization"))
        let handler = Self.lock.withLock {
            Self.sent.append(entry)
            return Self.handler
        }
        let reply = handler(entry)
        let response = HTTPURLResponse(url: url, statusCode: reply.status, httpVersion: "HTTP/1.1",
                                       headerFields: ["Content-Type": "application/json"])!
        client?.urlProtocol(self, didReceive: response, cacheStoragePolicy: .notAllowed)
        client?.urlProtocol(self, didLoad: reply.body)
        client?.urlProtocolDidFinishLoading(self)
    }

    override func stopLoading() {}
}

/// A saved api-v2 answer from `Fixtures/` (the same files the Windows SoundCloud tests read).
func loadFixture(_ name: String) -> Data {
    guard let url = Bundle.module.url(forResource: name, withExtension: "json", subdirectory: "Fixtures"),
          let data = try? Data(contentsOf: url) else {
        fatalError("missing fixture \(name).json")
    }
    return data
}

/// Counts calls from any thread.
final class Counter: @unchecked Sendable {
    private let lock = NSLock()
    private var count = 0

    func add() { lock.withLock { count += 1 } }
    var value: Int { lock.withLock { count } }
}

/// SoundCloud's api-v2 client against saved answers through `SoundCloudStub`: the client_id it reads from
/// soundcloud.com, a refused sign-in, error mapping. Mirrors the Windows `SoundCloudApiTests`. One suite, run in order:
/// the stub and the defaults suite are shared.
@Suite(.serialized) struct SoundCloudClientTests {
    static let apiHost = "api-v2.soundcloud.com"
    /// The client_id is kept here instead of the app's defaults; emptied before and after each test.
    static let defaultsSuite = "SoundCloudKitTests"

    /// A client whose requests all go to `SoundCloudStub`, with `clientID` saved from an earlier launch.
    private func makeClient(token: String? = nil, clientID: String? = "cid") -> SoundCloudClient {
        let defaults = UserDefaults(suiteName: Self.defaultsSuite)!
        defaults.removePersistentDomain(forName: Self.defaultsSuite)
        if let clientID { defaults.set(clientID, forKey: SoundCloudClient.clientIDKey) }
        let config = URLSessionConfiguration.ephemeral
        config.protocolClasses = [SoundCloudStub.self]
        config.urlCache = nil
        return SoundCloudClient(token: token, defaults: defaults, session: URLSession(configuration: config))
    }

    /// The client_id saved for the next launch.
    private var savedClientID: String? {
        UserDefaults(suiteName: Self.defaultsSuite)?.string(forKey: SoundCloudClient.clientIDKey)
    }

    private func cleanUp() {
        UserDefaults(suiteName: Self.defaultsSuite)?.removePersistentDomain(forName: Self.defaultsSuite)
    }

    /// soundcloud.com's page lists two app scripts; the last one, read first, has no client_id, the other does.
    private static func website(_ r: SoundCloudStub.Sent, clientID: String) -> SoundCloudStub.Reply {
        if r.host == "soundcloud.com" {
            return .text("""
                <html><head><script crossorigin src="https://a-v2.sndcdn.com/assets/0-aaa.js"></script>
                <script crossorigin src="https://a-v2.sndcdn.com/assets/49-zzz.js"></script></head></html>
                """)
        }
        if r.host == "a-v2.sndcdn.com" {
            return r.path.hasSuffix("0-aaa.js")
                ? .text(#"(function(){var e={client_id:"\#(clientID)",env:"production"};})();"#)
                : .text("(function(){var nothing=1;})();")
        }
        return .status(404)
    }

    // MARK: client_id and sign-in

    @Test func aRetiredClientIDIsReadAgainFromSoundCloudsScripts() async throws {
        defer { cleanUp() }
        let fresh = "AbCdEfGhIjKlMnOpQrStUv12"
        let client = makeClient(clientID: "old")
        SoundCloudStub.reset { r in
            if r.host != Self.apiHost { return Self.website(r, clientID: fresh) }
            return r.query("client_id") == "old" ? .status(401)
                : .json(#"{"kind":"track","id":1,"title":"Song","user":{"id":2,"username":"u"}}"#)
        }

        let track = try await client.track(id: "1")

        #expect(track.title == "Song")
        #expect(savedClientID == fresh)
        #expect(SoundCloudStub.requests.map { $0.host + $0.path } == [
            "api-v2.soundcloud.com/tracks/1", "soundcloud.com/", "a-v2.sndcdn.com/assets/49-zzz.js",
            "a-v2.sndcdn.com/assets/0-aaa.js", "api-v2.soundcloud.com/tracks/1",
        ])
        #expect(SoundCloudStub.requests.last?.query("client_id") == fresh)

        // Refused again within the minute: soundcloud.com isn't read again.
        SoundCloudStub.respond { r in r.host != Self.apiHost ? Self.website(r, clientID: fresh) : .status(403) }
        await #expect(throws: ProviderError.notSignedIn) { try await client.track(id: "1") }
        #expect(SoundCloudStub.requests.count == 6)
    }

    @Test func withoutASavedClientIDTheFirstRequestReadsOne() async throws {
        defer { cleanUp() }
        let id = "ZyXwVuTsRqPoNmLkJiHgFe98"
        let client = makeClient(clientID: nil)
        SoundCloudStub.reset { r in r.host != Self.apiHost ? Self.website(r, clientID: id) : .json(#"{"collection":[]}"#) }

        _ = try await client.searchTracks("x", limit: 20)
        _ = try await client.searchTracks("y", limit: 20)

        #expect(savedClientID == id)
        #expect(SoundCloudStub.requests.filter { $0.host == "soundcloud.com" }.count == 1)
        let searches = SoundCloudStub.requests.filter { $0.path == "/search/tracks" }
        #expect(searches.count == 2)
        #expect(searches.allSatisfy { $0.query("client_id") == id })
    }

    @Test func aRefusedSignInIsDroppedForPublicReads() async throws {
        defer { cleanUp() }
        let current = "cid000000000000000000000"
        let client = makeClient(token: "tok", clientID: current)
        let refused = Counter()
        await client.setTokenRefusedHandler { refused.add() }
        // SoundCloud's scripts still name the same client_id: the sign-in is what it refuses.
        SoundCloudStub.reset { r in
            if r.host != Self.apiHost { return Self.website(r, clientID: current) }
            return r.authorization != nil ? .status(401) : .fixture("search-tracks")
        }

        let page = try await client.searchTracks("rain", limit: 5)

        #expect(page.items.count == 3)
        #expect(refused.value == 1)
        #expect(SoundCloudStub.requests.first?.authorization == "OAuth tok")
        #expect(SoundCloudStub.requests.last?.authorization == nil)
    }

    @Test func aRefusedSignInStillReadsSignedOutWhenSoundCloudComIsDown() async throws {
        defer { cleanUp() }
        let old = "cid000000000000000000000"
        let client = makeClient(token: "tok", clientID: old)
        let refused = Counter()
        await client.setTokenRefusedHandler { refused.add() }
        // The sign-in is refused and soundcloud.com can't be read for a new client_id: the old one still works signed out.
        SoundCloudStub.reset { r in
            if r.host != Self.apiHost { return .status(500) }
            if r.authorization != nil { return .status(401) }
            return r.query("client_id") == old ? .fixture("search-tracks") : .status(401)
        }

        let page = try await client.searchTracks("rain", limit: 5)

        #expect(page.items.count == 3)
        #expect(refused.value == 1)
        #expect(SoundCloudStub.requests.filter { $0.host == "soundcloud.com" }.count == 1)
        let api = SoundCloudStub.requests.filter { $0.host == Self.apiHost }
        #expect(api.count == 2)
        #expect(api.allSatisfy { $0.query("client_id") == old })
        #expect(api.last?.authorization == nil)
    }

    @Test func signedInOnlyRequestsNeedTheSignIn() async throws {
        defer { cleanUp() }
        let client = makeClient()
        SoundCloudStub.reset { _ in .json("[]") }
        await #expect(throws: ProviderError.notSignedIn) { try await client.likedTrackIDs() }
        #expect(SoundCloudStub.requests.isEmpty)

        // Signed in but refused: no retry signed out for the listener's own things.
        await client.setToken("tok")
        let refused = Counter()
        await client.setTokenRefusedHandler { refused.add() }
        SoundCloudStub.reset { r in r.host != Self.apiHost ? Self.website(r, clientID: "cid000000000000000000000") : .status(401) }
        await #expect(throws: ProviderError.notSignedIn) { try await client.likedTrackIDs() }
        #expect(refused.value == 0)
        #expect(SoundCloudStub.requests.filter { $0.host == Self.apiHost }.allSatisfy { $0.authorization == "OAuth tok" })
    }

    @Test func errorsMapToWhatTheAppShows() async throws {
        defer { cleanUp() }
        let client = makeClient()
        SoundCloudStub.reset { _ in .status(404) }
        await #expect(throws: ProviderError.notFound) { try await client.track(id: "1") }
        SoundCloudStub.respond { _ in .status(502, "bad gateway") }
        await #expect(throws: ProviderError.server(502, "bad gateway")) { try await client.track(id: "1") }
        SoundCloudStub.respond { _ in .text("<html>not json</html>") }
        let decoding = await #expect(throws: ProviderError.self) { try await client.track(id: "1") }
        if case .decoding? = decoding {} else { Issue.record("expected a decoding error, got \(String(describing: decoding))") }
        // Nothing is repeated.
        #expect(SoundCloudStub.requests.count == 3)
    }

    // MARK: api-v2 answers

    private static func decode<T: Decodable>(_ type: T.Type, _ name: String) throws -> T {
        let decoder = JSONDecoder()
        decoder.keyDecodingStrategy = .convertFromSnakeCase
        return try decoder.decode(T.self, from: loadFixture(name))
    }

    @Test func searchedSongsNameTheArtistFirst() throws {
        let page = try Self.decode(SCCollection<SCTrack>.self, "search-tracks")
        #expect(page.items.count == 3)
        #expect(page.nextHref?.hasPrefix("https://api-v2.soundcloud.com/search/tracks?offset=20") == true)
        // The stub (an id only) is left out.
        let tracks = page.items.compactMap(SCMap.track)
        #expect(tracks.map(\.providerID) == ["101", "102"])
        let rain = tracks[0]
        // The publisher's artist comes first; the uploading label stays, for Go to Artist.
        #expect(rain.artists.map(\.name) == ["Rain Cat", "lofi label"])
        #expect(rain.artists[1].id == "7")
        #expect(rain.duration == 184) // the whole song, not the 30 s preview
        #expect(rain.extra[SCMap.policyKey] == "SNIP")
        #expect(rain.album?.title == "Wet Streets")
        #expect(rain.isExplicit)
        #expect(rain.artwork?.url(minPixels: 300)?.absoluteString == "https://i1.sndcdn.com/artworks-rain-t300x300.jpg")
        // Uploaded by the artist: named once. Blocked here: not playable.
        #expect(tracks[1].artists.map(\.name) == ["Rain Cat"])
        #expect(!tracks[1].isPlayable)
    }

    @Test func searchedAccountsShowTheirFollowers() throws {
        let page = try Self.decode(SCCollection<SCUser>.self, "search-users")
        let artists = page.items.map(SCMap.artist)
        #expect(artists.map(\.providerID) == ["8", "9"])
        #expect(artists[0].name == "Rain Cát")
        #expect(artists[0].subtitle == "15K followers")
        #expect(artists[0].extra[Artist.followersKey] == "15300")
        #expect(artists[1].subtitle == nil)
    }

    @Test func aPlaylistWithStubTracksShowsItsFirstCover() throws {
        let answer = try Self.decode(SCPlaylist.self, "playlist")
        #expect(answer.tracks?.items.map(\.id.value) == ["201", "202", "203", "204"])
        #expect(answer.tracks?.items.filter(\.isStub).count == 2)
        #expect(!SCMap.isAlbum(answer))
        let playlist = SCMap.playlist(answer)
        #expect(playlist.title == "Late Night Loops")
        #expect(playlist.owner == "lofi label")
        #expect(playlist.trackCount == 4)
        #expect(playlist.summary == "loops for late nights")
        // A set without a cover of its own shows its first track's.
        #expect(playlist.artwork?.url(minPixels: 300)?.absoluteString.contains("artworks-third") == true)
    }

    @Test func likedSongsLeaveOutLikedSets() throws {
        let page = try Self.decode(SCCollection<SCLike>.self, "track-likes")
        #expect(page.items.count == 3)
        #expect(page.items.compactMap(\.track).compactMap(SCMap.track).map(\.providerID) == ["301", "302"])
        #expect(page.nextHref?.contains("offset=2026-03-01T08%3A00%3A00.000Z%2C302") == true)
    }
}
