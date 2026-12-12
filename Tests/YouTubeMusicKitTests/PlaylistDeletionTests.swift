import Foundation
import OpenMusicCore
import Testing
@testable import YouTubeMusicKit

/// Answers every request with an empty object and keeps what was asked. Nothing leaves the process.
final class DeletionProtocol: URLProtocol, @unchecked Sendable {
    private static let lock = NSLock()
    nonisolated(unsafe) private static var asked: [(path: String, body: Data)] = []

    static func reset() { lock.withLock { asked = [] } }
    static var requests: [(path: String, body: Data)] { lock.withLock { asked } }

    override class func canInit(with request: URLRequest) -> Bool { true }
    override class func canonicalRequest(for request: URLRequest) -> URLRequest { request }

    override func startLoading() {
        guard let url = request.url else { return }
        var body = request.httpBody ?? Data()
        if let stream = request.httpBodyStream {
            stream.open()
            var buffer = [UInt8](repeating: 0, count: 4096)
            while case let n = stream.read(&buffer, maxLength: buffer.count), n > 0 { body.append(contentsOf: buffer[0..<n]) }
            stream.close()
        }
        Self.lock.withLock { Self.asked.append((path: url.path, body: body)) }
        let response = HTTPURLResponse(url: url, statusCode: 200, httpVersion: "HTTP/1.1", headerFields: ["Content-Type": "application/json"])!
        client?.urlProtocol(self, didReceive: response, cacheStoragePolicy: .notAllowed)
        client?.urlProtocol(self, didLoad: Data("{}".utf8))
        client?.urlProtocolDidFinishLoading(self)
    }

    override func stopLoading() {}
}

/// Convert Playlist: an unfinished playlist can be deleted again.
@Suite(.serialized) struct PlaylistDeletionTests {
    @Test func deletesByThePlaylistsOwnID() async throws {
        DeletionProtocol.reset()
        let config = URLSessionConfiguration.ephemeral
        config.protocolClasses = [DeletionProtocol.self]
        let client = InnerTubeClient(configuration: config)
        // Signed out nothing is sent.
        await #expect(throws: ProviderError.self) { try await client.deletePlaylist("VLPLabc") }
        #expect(DeletionProtocol.requests.allSatisfy { !$0.path.hasSuffix("playlist/delete") })
        _ = try await client.commit(YTMCredentials(cookies: ["SAPISID": "a", "SID": "a"], datasyncId: "A||s"), persist: false, store: false, epoch: 1)
        try await client.deletePlaylist("VLPLabc")
        let sent = try #require(DeletionProtocol.requests.last { $0.path.hasSuffix("playlist/delete") })
        let json = try #require(try JSONSerialization.jsonObject(with: sent.body) as? [String: Any])
        #expect(json["playlistId"] as? String == "PLabc")
    }
}
