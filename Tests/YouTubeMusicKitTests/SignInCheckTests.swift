import Foundation
import OpenMusicCore
import Testing
@testable import YouTubeMusicKit

/// Answers `/youtubei/` requests with one status and body, everything else with nothing.
final class FixedAnswerProtocol: URLProtocol, @unchecked Sendable {
    private static let lock = NSLock()
    nonisolated(unsafe) private static var status = 200
    nonisolated(unsafe) private static var bodies: [String] = []

    /// The last body stays for every request after it.
    static func answer(_ code: Int, _ texts: String...) { lock.withLock { status = code; bodies = texts } }

    override class func canInit(with request: URLRequest) -> Bool { true }
    override class func canonicalRequest(for request: URLRequest) -> URLRequest { request }

    override func startLoading() {
        guard let url = request.url else { return }
        let isAPI = url.path.hasPrefix("/youtubei/")
        let (code, body) = Self.lock.withLock {
            isAPI ? (Self.status, Self.bodies.count > 1 ? Self.bodies.removeFirst() : Self.bodies.first ?? "") : (200, "")
        }
        let response = HTTPURLResponse(url: url, statusCode: code, httpVersion: "HTTP/1.1", headerFields: ["Content-Type": "application/json"])!
        client?.urlProtocol(self, didReceive: response, cacheStoragePolicy: .notAllowed)
        client?.urlProtocol(self, didLoad: Data(body.utf8))
        client?.urlProtocolDidFinishLoading(self)
    }

    override func stopLoading() {}
}

/// One 403 or an answer that can't be read says nothing about the sign-in; only a clear sign-out does. The same cases
/// as Windows' SignInCheckTests.
@Suite(.serialized) struct SignInCheckTests {
    private static let loggedOut = #"{"responseContext":{"mainAppWebResponseContext":{"loggedOut":true}}}"#

    private func check() async throws -> InnerTubeClient.AccountCheck {
        let config = URLSessionConfiguration.ephemeral
        config.protocolClasses = [FixedAnswerProtocol.self]
        let client = InnerTubeClient(configuration: config)
        // persist false: nothing goes to the Keychain.
        _ = try await client.commit(YTMCredentials(cookies: ["SAPISID": "a", "SID": "a"], datasyncId: "A||s"), persist: false, store: false, epoch: 1)
        return try await client.checkAccount(retryDelay: .zero)
    }

    @Test func aRefusalIsUnclear() async throws {
        FixedAnswerProtocol.answer(403, "{}")
        #expect(try await check() == .unclear("HTTP 403"))
        FixedAnswerProtocol.answer(200, #"{"actions":[{"later":1}]}"#)
        #expect(try await check() == .unclear("no account in the answer"))
        FixedAnswerProtocol.answer(200, "<html>Sorry</html>")
        #expect(try await check() == .unclear("no JSON object"))
    }

    @Test func aClearSignOutIsOne() async throws {
        FixedAnswerProtocol.answer(401, "{}")
        #expect(try await check() == .signedOut)
        FixedAnswerProtocol.answer(200, Self.loggedOut)
        #expect(try await check() == .signedOut)
        // Said once, then something else.
        FixedAnswerProtocol.answer(200, Self.loggedOut, "{}")
        #expect(try await check() == .unclear("no account in the answer"))
    }
}
