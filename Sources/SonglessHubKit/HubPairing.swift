import Foundation
#if canImport(FoundationNetworking)
import FoundationNetworking
#endif

/// What a paired or signed-in device keeps: where the hub is, its own id and token, and the certificate pin when the hub uses
/// its own certificate. The token is a secret (iOS: the Keychain).
public struct HubCredentials: Codable, Sendable, Hashable, CustomStringConvertible {
    public var hubURL: URL
    public var deviceId: String
    public var token: String
    /// Base64 SHA-256 of the hub certificate's public key. nil: normal certificate validation (or plain http).
    public var fingerprint: String?
    public var hubId: String
    public var hubName: String
    /// Where the hub was found on the local network since, when `hubURL` stopped answering (its address changed). Both
    /// are tried.
    public var foundURL: URL?
    /// Where the hub answers away from home (`HubWelcome.awayUrls`), such as its Tailscale address, as it said when this
    /// device last connected. Tried after the others.
    public var awayURL: URL?
    /// The hub's address on the internet (`HubWelcome.internetUrl`), tried last. The system checks its certificate, never the
    /// pin, and it never counts as the own network, whatever its name.
    public var internetURL: URL?
    /// The name this device signed in with (`HubSignIn`); nil: paired with a code.
    public var account: String?

    public init(hubURL: URL, deviceId: String, token: String, fingerprint: String?, hubId: String, hubName: String) {
        self.hubURL = hubURL
        self.deviceId = deviceId
        self.token = token
        self.fingerprint = fingerprint
        self.hubId = hubId
        self.hubName = hubName
    }

    public var description: String { "HubCredentials(\(hubURL.absoluteString), device \(deviceId), token <redacted>)" }
}

/// Where the hub is and whom to trust there. The same rules as `HubCredentials` in Songless.Hub.Client; the cases are shared
/// (server-sign-in.json).
extension HubCredentials {
    public func isInternet(_ address: URL) -> Bool { internetURL.map { HubAddress.same($0, address) } ?? false }

    /// The pin the certificate at `address` must have; nil: the system's verdict counts.
    public func pin(for address: URL) -> String? { isInternet(address) ? nil : fingerprint }

    /// Where to try the hub, in this order, each once: where it was found, where it was paired, away from home, the internet.
    public var addresses: [URL] {
        var all: [URL] = []
        for url in [foundURL, hubURL, awayURL, internetURL].compactMap({ $0 }) where !all.contains(where: { HubAddress.same($0, url) }) {
            all.append(url)
        }
        return all
    }

    /// What a welcome that came over `address` says about the hub's addresses. The hub repeats them all in every welcome, so
    /// one it no longer names is gone.
    public func applying(_ welcome: HubWelcome, from address: URL) -> HubCredentials {
        var next = self
        next.awayURL = HubAddress.away(welcome.awayUrls)
        // Signed in from outside, with no address at home known: the only one there is stays.
        next.internetURL = HubAddress.https(welcome.internetUrl) ?? (isInternet(hubURL) ? internetURL : nil)
        guard welcome.internet == true, isInternet(address) || next.isInternet(address), let home = welcome.home?.trusted else { return next }
        next.fingerprint = home.pin
        if isInternet(hubURL) || next.isInternet(hubURL) {
            next.hubURL = home.url
        } else {
            // An address that was typed (Tailscale's, say) stays; the one at home is tried before it.
            next.foundURL = HubAddress.same(home.url, hubURL) ? nil : home.url
        }
        return next
    }

    /// Another hub answers at the internet address, which can pass to somebody else (it belongs to the tunnel's provider).
    /// Nothing may be taken from it or sent to it.
    public func isForeign(_ welcome: HubWelcome, from address: URL) -> Bool {
        isInternet(address) && !hubId.isEmpty && welcome.hub.id != hubId
    }

    /// Whether `address` is the own network. Tailscale's names are, but not when one leads in from the internet (Funnel); a hub
    /// that saw this device come in from there (`internet`) knows best.
    func isOwnNetwork(_ address: URL, internet: Bool) -> Bool {
        !internet && !isInternet(address) && address.host.map(HubAddress.isLocal(host:)) == true
    }
}

/// Pairing (section 4) and the hub's info, over HTTP(S) with the pin applied.
public enum HubPairing {
    /// A hub found at an address, ready to pair with.
    public struct Probe: Sendable, Hashable {
        /// The base URL that answered.
        public var url: URL
        public var info: HubInfoResponse
        /// The pin to keep (nil: system trust or plain http).
        public var pin: String?
        /// The pin was read from the connection itself (not from a pairing link): the user should compare
        /// `HubFingerprint.short(pin)` with the hub's console before sending a code.
        public var pinNeedsComparing: Bool
    }

    /// Finds the hub behind what someone typed ("192.168.1.5", "hub.local:7843", "https://hub.example.org"),
    /// trying https before http on the local network.
    public static func probe(_ input: String) async throws -> Probe {
        let candidates = HubAddress.candidates(input)
        guard !candidates.isEmpty else {
            let lower = input.trimmingCharacters(in: .whitespaces).lowercased()
            throw HubError(lower.hasPrefix("http://") ? HubErrorCode.insecureAddress : HubErrorCode.badRequest, "not a hub address")
        }
        var last: any Error = HubError(HubErrorCode.notFound)
        for url in candidates {
            do { return try await probe(url: url, knownPin: nil) } catch { last = error }
        }
        throw last
    }

    /// Reads the hub at `url`. With `knownPin` (a pairing link's) only that key is accepted; without, an https hub that
    /// the system doesn't trust has its pin read for the user to compare.
    public static func probe(url: URL, knownPin: String?) async throws -> Probe {
        guard HubAddress.isAllowed(url) else { throw HubError(HubErrorCode.insecureAddress, "plain http only on the local network") }
        if url.scheme?.lowercased() == "https" {
            if let knownPin {
                return Probe(url: url, info: try await info(url, pin: knownPin), pin: knownPin, pinNeedsComparing: false)
            }
            #if canImport(Security)
            let seen = try await fetchPin(url)
            if seen.systemTrusted {
                return Probe(url: url, info: try await info(url, pin: nil), pin: nil, pinNeedsComparing: false)
            }
            guard let pin = seen.pin else { throw HubError(HubErrorCode.pinMismatch, "the hub's certificate has no P-256 key") }
            return Probe(url: url, info: try await info(url, pin: pin), pin: pin, pinNeedsComparing: true)
            #else
            return Probe(url: url, info: try await info(url, pin: nil), pin: nil, pinNeedsComparing: false)
            #endif
        }
        return Probe(url: url, info: try await info(url, pin: nil), pin: nil, pinNeedsComparing: false)
    }

    /// `GET /v1/info`.
    public static func info(_ hub: URL, pin: String?) async throws -> HubInfoResponse {
        var request = URLRequest(url: HubAddress.endpoint(hub, HubProtocol.infoPath))
        request.timeoutInterval = 10
        let (data, status) = try await send(request, pin: pin)
        guard status == 200 else { throw error(from: data, status: status) }
        do { return try JSONDecoder().decode(HubInfoResponse.self, from: data) } catch {
            throw HubError(HubErrorCode.internal, "this isn't a Songless Hub", status: status)
        }
    }

    /// Exchanges a one-time code for this device's token (`POST /v1/pair`).
    public static func pair(_ hub: URL, code: String, device: HubDeviceInfo, pin: String?) async throws -> HubCredentials {
        guard HubAddress.isAllowed(hub) else { throw HubError(HubErrorCode.insecureAddress, "plain http only on the local network") }
        var request = URLRequest(url: HubAddress.endpoint(hub, HubProtocol.pairPath))
        request.httpMethod = "POST"
        request.timeoutInterval = 15
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        request.httpBody = try JSONEncoder().encode(PairRequest(code: HubPairingCode.normalize(code), device: device))
        let (data, status) = try await send(request, pin: pin)
        guard status == 200 else { throw error(from: data, status: status) }
        let body: PairResponse
        do { body = try JSONDecoder().decode(PairResponse.self, from: data) } catch {
            throw HubError(HubErrorCode.internal, "the hub's answer wasn't readable", status: status)
        }
        return HubCredentials(hubURL: hub, deviceId: body.deviceId, token: body.token, fingerprint: pin,
                              hubId: body.hub.id, hubName: body.hub.name)
    }

    /// Pairs from a `songless://pair?…` link: the pin comes with it.
    public static func pair(_ link: HubPairingLink, device: HubDeviceInfo) async throws -> HubCredentials {
        try await pair(link.hubURL, code: link.code, device: device, pin: link.fingerprint)
    }

    #if canImport(Security)
    /// Connects to an https hub, reads the pin of the certificate it presents and whether the system trusts it, and
    /// sends nothing.
    public static func fetchPin(_ hub: URL) async throws -> (pin: String?, systemTrusted: Bool) {
        let delegate = HubSessionDelegate(.capture)
        let session = URLSession(configuration: .ephemeral, delegate: delegate, delegateQueue: nil)
        defer { session.invalidateAndCancel() }
        var request = URLRequest(url: HubAddress.endpoint(hub, HubProtocol.infoPath))
        request.timeoutInterval = 10
        do { _ = try await session.data(for: request) } catch {
            if let seen = delegate.capture { return seen }
            throw error
        }
        // The challenge never came (no TLS), or the system answered it from a cache.
        if let seen = delegate.capture { return seen }
        return (nil, true)
    }
    #endif

    // MARK: Helpers

    static func send(_ request: URLRequest, pin: String?) async throws -> (Data, Int) {
        let delegate = HubSessionDelegate(.enforce(pin))
        let session = URLSession(configuration: .ephemeral, delegate: delegate, delegateQueue: nil)
        defer { session.finishTasksAndInvalidate() }
        do {
            let (data, response) = try await session.data(for: request)
            return (data, (response as? HTTPURLResponse)?.statusCode ?? 0)
        } catch let error as URLError where error.code == .cancelled && pin != nil {
            throw HubError(HubErrorCode.pinMismatch, "the hub's certificate isn't the one this device paired with")
        }
    }

    static func error(from data: Data, status: Int) -> HubError {
        if let body = try? JSONDecoder().decode(HTTPErrorBody.self, from: data), !body.error.code.isEmpty {
            return HubError(body.error, status: status)
        }
        return HubError(status == 429 ? HubErrorCode.rateLimited : HubErrorCode.internal, "HTTP \(status)", status: status)
    }
}
