import Foundation
#if canImport(FoundationNetworking)
import FoundationNetworking
#endif

/// Signing in to a hub with its account: find the hub behind what was typed, then send the password there. It ends with the
/// same credentials as pairing. Every failure is a `HubError` (or a `CancellationError` when the caller stopped it). The same
/// as HubSignIn in Songless.Hub.Client; the cases are shared (server-sign-in.json).
public enum HubSignIn {
    /// Where a hub was found.
    public struct Place: Sendable, Hashable {
        public var url: URL
        /// Set when the hub has its own certificate: show `HubFingerprint.short(pin)`, and go on only when the listener
        /// confirmed it.
        public var pin: String?
        /// Nil at the internet address, which says it only after the right password.
        public var hubName: String?
    }

    /// The addresses to try for what was typed, in order. Plain http only for this device itself.
    public static func candidates(_ typed: String) throws -> [URL] {
        var text = typed.trimmingCharacters(in: .whitespacesAndNewlines)[...]
        var scheme: String?
        if let end = text.range(of: "://") {
            scheme = text[..<end.lowerBound].lowercased()
            text = text[end.upperBound...]
        }
        let authority = text.prefix { !"/\\?#".contains($0) }
        guard scheme == nil || scheme == "http" || scheme == "https", !authority.isEmpty,
              !authority.contains(where: { $0 == "@" || $0.isWhitespace }),
              let parsed = URLComponents(string: "\(scheme ?? "https")://\(authority)"), let host = parsed.host?.lowercased(), !host.isEmpty,
              parsed.port.map((1...65535).contains) ?? true else { throw HubError(HubErrorCode.badAddress, "that is no address") }
        let loopback = HubAddress.isLoopback(host: host)
        if scheme == "http", !loopback { throw insecure }

        let ports: [Int] = if let port = parsed.port { [port] }
            else if !HubAddress.isLocal(host: host) { [443] }
            // Tailscale's name for the machine: the hub's own port in the tailnet, or Funnel's.
            else if host.hasSuffix(".ts.net") { [HubProtocol.defaultPort, 443] }
            else { [HubProtocol.defaultPort] }
        let schemes = scheme.map { [$0] } ?? (loopback ? ["https", "http"] : ["https"])
        let urls = schemes.flatMap { scheme in
            ports.compactMap { port in
                var c = URLComponents()
                c.scheme = scheme
                c.host = host
                c.port = scheme == "https" && port == 443 ? nil : port
                return c.url
            }
        }
        guard !urls.isEmpty else { throw HubError(HubErrorCode.badAddress, "that is no address") }
        return urls
    }

    /// Finds the hub behind what was typed. Sends no password; `signIn` goes only to a place found here.
    public static func find(_ typed: String) async throws -> Place { try await find(typed, wire: .live) }

    static func find(_ typed: String, wire: Wire) async throws -> Place {
        for url in try candidates(typed) {
            var pin: String?
            var answer = try await get(url, HubProtocol.infoPath, pin: nil, wire: wire)
            if answer.isUntrusted {
                // At home a hub has its own certificate; anywhere else nobody could tell it from somebody in between.
                guard let host = url.host, HubAddress.isLocal(host: host), let readPin = wire.readPin else { throw untrusted(url) }
                pin = await readPin(url)
                try Task.checkCancellation()
                guard pin != nil else { continue }
                answer = try await get(url, HubProtocol.infoPath, pin: pin, wire: wire)
            }
            if answer.status == 200, let info = answer.read(HubInfoResponse.self), !info.id.isEmpty {
                switch info.signIn {
                case true?: return Place(url: url, pin: pin, hubName: info.name)
                case false?: throw HubError(HubErrorCode.noAccount, "the hub has no account yet")
                case nil: throw HubError(HubErrorCode.signInUnsupported, "the hub is from before accounts")
                }
            }
            // The internet port says nothing about itself but this.
            if answer.status == 404, try await get(url, HubProtocol.loginPath, pin: pin, wire: wire).status == 204 {
                return Place(url: url, pin: pin, hubName: nil)
            }
        }
        throw HubError(HubErrorCode.unreachable, "no hub answers at this address")
    }

    /// Signs this device in. The caller keeps the password nowhere.
    public static func signIn(_ place: Place, name: String, password: String, device: HubDeviceInfo) async throws -> HubCredentials {
        try await signIn(place, name: name, password: password, device: device, wire: .live)
    }

    static func signIn(_ place: Place, name: String, password: String, device: HubDeviceInfo, wire: Wire) async throws -> HubCredentials {
        guard place.url.scheme?.lowercased() == "https" || place.url.host.map(HubAddress.isLoopback(host:)) == true else { throw insecure }
        var request = URLRequest(url: HubAddress.endpoint(place.url, HubProtocol.loginPath))
        request.httpMethod = "POST"
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        request.httpBody = try JSONEncoder().encode(LoginRequest(name: accountName(name), password: password, device: device))
        let answer = try await wire.send(request, place.pin, 20)
        if answer.isUntrusted { throw untrusted(place.url) }
        guard let status = answer.status else { throw HubError(HubErrorCode.unreachable, "the hub didn't answer") }
        guard (200..<300).contains(status) else { throw refused(answer, status) }
        guard let reply = answer.read(HubLoginResponse.self), !reply.deviceId.isEmpty, !reply.token.isEmpty, !reply.hub.id.isEmpty else {
            throw HubError(HubErrorCode.unreachable, "the answer isn't a hub's", status: status)
        }
        return credentials(place: place, name: name, reply: reply)
    }

    /// What a device keeps after signing in at `place`. Through the internet port the hub names its address at home, which
    /// becomes the first one.
    public static func credentials(place: Place, name: String, reply: HubLoginResponse) -> HubCredentials {
        let outside = reply.internet == true
        let home = outside ? reply.home?.trusted : nil
        var credentials = HubCredentials(hubURL: home?.url ?? place.url, deviceId: reply.deviceId, token: reply.token,
                                         fingerprint: outside ? home?.pin : place.pin, hubId: reply.hub.id, hubName: reply.hub.name)
        credentials.internetURL = outside ? place.url : HubAddress.https(reply.internetUrl)
        credentials.awayURL = HubAddress.away(reply.awayUrls)
        credentials.account = accountName(name)
        return credentials
    }

    /// For `HubDeviceInfo.installId`: made once per installation, never part of a backup.
    public static func newInstallId() -> String {
        (0..<16).map { _ in String(format: "%02x", UInt8.random(in: 0...255)) }.joined()
    }

    /// `GET /v1/info` without a token; nil when nobody answers in time, or no hub does.
    static func info(_ url: URL, pin: String?, limit: TimeInterval) async -> HubInfoResponse? {
        guard let answer = try? await get(url, HubProtocol.infoPath, pin: pin, limit: limit, wire: .live), answer.status == 200 else { return nil }
        return answer.read(HubInfoResponse.self)
    }

    // MARK: Asking

    struct Answer: Sendable {
        /// Nil: nobody answered.
        var status: Int?
        var body = Data()
        /// The `Retry-After` header, in seconds.
        var retryAfter: Double?
        /// Nobody answered because of the certificate.
        var isUntrusted = false

        func read<T: Decodable>(_ type: T.Type) -> T? { try? JSONDecoder().decode(type, from: body) }
    }

    /// The way to the network; tests bring their own.
    struct Wire: Sendable {
        /// One request within so many seconds, with the pin the certificate must have (nil: the system decides). Throws only a
        /// `CancellationError`.
        var send: @Sendable (URLRequest, String?, TimeInterval) async throws -> Answer
        /// The pin of the certificate at an address; nil where nothing can read one.
        var readPin: (@Sendable (URL) async -> String?)?

        static let live = Wire(send: { try await HubSignIn.send($0, pin: $1, limit: $2) }, readPin: liveReadPin)

        #if canImport(Security)
        private static let liveReadPin: (@Sendable (URL) async -> String?)? = { try? await HubPairing.fetchPin($0).pin }
        #else
        private static let liveReadPin: (@Sendable (URL) async -> String?)? = nil
        #endif
    }

    private static func get(_ url: URL, _ path: String, pin: String?, limit: TimeInterval = 8, wire: Wire) async throws -> Answer {
        try await wire.send(URLRequest(url: HubAddress.endpoint(url, path)), pin, limit)
    }

    private static let certificateErrors: Set<URLError.Code> = [.serverCertificateUntrusted, .serverCertificateHasUnknownRoot,
                                                                .serverCertificateHasBadDate, .serverCertificateNotYetValid]

    private static func send(_ request: URLRequest, pin: String?, limit: TimeInterval) async throws -> Answer {
        let delegate = HubSignInDelegate(.judge(pin))
        let configuration = URLSessionConfiguration.ephemeral
        configuration.timeoutIntervalForRequest = limit
        configuration.timeoutIntervalForResource = limit
        let session = URLSession(configuration: configuration, delegate: delegate, delegateQueue: nil)
        defer { session.invalidateAndCancel() }
        var request = request
        request.timeoutInterval = limit
        do {
            let (data, response) = try await session.data(for: request, delegate: delegate)
            let http = response as? HTTPURLResponse
            return Answer(status: http?.statusCode, body: data, retryAfter: http?.value(forHTTPHeaderField: "Retry-After").flatMap(Double.init))
        } catch {
            try Task.checkCancellation()
            return Answer(isUntrusted: delegate.refused || (error as? URLError).map { certificateErrors.contains($0.code) } == true)
        }
    }

    private static func refused(_ answer: Answer, _ status: Int) -> HubError {
        let error = answer.read(HTTPErrorBody.self)?.error
        // A proxy in front answers 5xx for a hub that is off.
        if status >= 500 { return HubError(HubErrorCode.unreachable, "HTTP \(status)", status: status) }
        let wait = error?.retryAfterMs ?? answer.retryAfter.map { Int64(min(86_400, max(0, $0)) * 1000) }
        if let error, !error.code.isEmpty {
            return HubError(error.code, error.message, reason: error.reason, retryAfterMs: wait, status: status)
        }
        let code = switch status {
        case 429: HubErrorCode.rateLimited
        case 413: HubErrorCode.badRequest
        default: HubErrorCode.unreachable
        }
        return HubError(code, "HTTP \(status)", retryAfterMs: wait, status: status)
    }

    private static func accountName(_ name: String) -> String { name.trimmingCharacters(in: .whitespacesAndNewlines).lowercased() }

    private static var insecure: HubError { HubError(HubErrorCode.insecureAddress, "a password only goes over https") }
    private static func untrusted(_ url: URL) -> HubError {
        HubError(HubErrorCode.untrustedCertificate, "the certificate of \(url.host ?? "?") isn't trusted")
    }
}

/// Follows no redirect: it would carry the password on to somewhere nobody checked.
private final class HubSignInDelegate: HubSessionDelegate, URLSessionTaskDelegate, @unchecked Sendable {
    func urlSession(_ session: URLSession, task: URLSessionTask, willPerformHTTPRedirection response: HTTPURLResponse,
                    newRequest request: URLRequest, completionHandler: @escaping @Sendable (URLRequest?) -> Void) {
        completionHandler(nil)
    }
}
