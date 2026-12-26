import Foundation
import SonglessLogic
import Testing
@testable import SonglessHubKit
#if canImport(FoundationNetworking)
import FoundationNetworking
#endif

private func url(_ text: String) -> URL { URL(string: text)! }

private let phone = HubDeviceInfo(name: "Phone", kind: "iphone", installId: "0123456789abcdef0123456789abcdef")

/// Signing in, and what the client does with the hub's internet address. The rules' cases are shared with the C# client
/// (SignInClientTests.cs); both read server-sign-in.json.
@Suite struct HubSignInTests {
    // MARK: The shared cases

    private static let fixture: [String: HubJSON] = {
        let file = URL(fileURLWithPath: #filePath).deletingLastPathComponent().deletingLastPathComponent()
            .appendingPathComponent("SonglessLogicTests/Fixtures/server-sign-in.json")
        return try! JSONDecoder().decode([String: HubJSON].self, from: Data(contentsOf: file))
    }()

    private static func cases<T: Decodable>(_ name: String, _ type: T.Type) throws -> [T] {
        let all = try #require(fixture[name]).decode([T].self)
        #expect(!all.isEmpty)
        return all
    }

    private static func same(_ a: URL?, _ b: URL?) -> Bool {
        guard let a, let b else { return a == nil && b == nil }
        return HubAddress.same(a, b)
    }

    /// A welcome with these fields and nothing else in it.
    private static func welcome(_ fields: HubJSON, hub: String = "hub-1") throws -> HubWelcome {
        guard case .object(var all) = fields else { throw CancellationError() }
        for (name, value) in ["protocol": 1, "serverTime": 1, "heartbeatSeconds": 15, "presenceTimeoutSeconds": 45] { all[name] = .number(Double(value)) }
        all["deviceId"] = .string("d")
        all["hub"] = .object(["id": .string(hub)])
        all["snapshot"] = .object([:])
        return try HubJSON.object(all).decode(HubWelcome.self)
    }

    @Test func whatWasTypedLeadsToTheseAddresses() throws {
        struct Case: Decodable { var typed: String; var urls: [URL]?; var error: String? }
        for c in try Self.cases("candidates", Case.self) {
            do {
                let urls = try HubSignIn.candidates(c.typed)
                #expect(c.error == nil, "\(c.typed)")
                #expect(urls.count == c.urls?.count && zip(urls, c.urls ?? []).allSatisfy(HubAddress.same), "\(c.typed): \(urls)")
            } catch let error as HubError {
                #expect(error.code == c.error, "\(c.typed)")
            }
        }
    }

    @Test func otherThingsThatAreNoAddress() {
        for typed in ["https://", "/v1", "host:99999", "host:abc", "songless.example.org\tx"] {
            #expect(throws: HubError.self, "\(typed)") { try HubSignIn.candidates(typed) }
        }
    }

    @Test func theAnswerBecomesCredentials() throws {
        struct Place: Decodable { var url: URL; var pin: String? }
        struct Case: Decodable { var name: String; var place: Place; var reply: HubJSON; var hub: URL; var fingerprint: String?; var away: URL?; var internet: URL? }
        for c in try Self.cases("credentials", Case.self) {
            guard case .object(var reply) = c.reply else { continue }
            reply["deviceId"] = .string("d")
            reply["token"] = .string("slh1_t")
            reply["hub"] = .object(["id": .string("hub-1"), "name": .string("Hub")])
            let made = HubSignIn.credentials(place: HubSignIn.Place(url: c.place.url, pin: c.place.pin), name: " Anna ",
                                             reply: try HubJSON.object(reply).decode(HubLoginResponse.self))
            #expect(Self.same(made.hubURL, c.hub) && Self.same(made.awayURL, c.away) && Self.same(made.internetURL, c.internet), "\(c.name): \(made)")
            #expect(made.foundURL == nil)
            #expect(made.fingerprint == c.fingerprint, "\(c.name)")
            #expect([made.account, made.deviceId, made.token, made.hubId, made.hubName] == ["anna", "d", "slh1_t", "hub-1", "Hub"])
        }
    }

    @Test func aWelcomeChangesTheAddresses() throws {
        struct Addresses: Decodable { var hub: URL; var found: URL?; var away: URL?; var internet: URL?; var fingerprint: String? }
        struct Case: Decodable { var name: String; var before: Addresses; var from: URL?; var welcome: HubJSON; var after: Addresses }
        for c in try Self.cases("welcome", Case.self) {
            var before = HubCredentials(hubURL: c.before.hub, deviceId: "d", token: "slh1_t", fingerprint: c.before.fingerprint, hubId: "hub-1", hubName: "Hub")
            before.foundURL = c.before.found
            before.awayURL = c.before.away
            before.internetURL = c.before.internet
            before.account = "anna"
            let welcome = try Self.welcome(c.welcome)
            let after = before.applying(welcome, from: c.from ?? (welcome.internet == true ? c.before.internet! : c.before.hub))
            #expect(Self.same(after.hubURL, c.after.hub), "\(c.name): \(after.hubURL)")
            #expect(Self.same(after.foundURL, c.after.found), "\(c.name)")
            #expect(Self.same(after.awayURL, c.after.away), "\(c.name)")
            #expect(Self.same(after.internetURL, c.after.internet), "\(c.name)")
            #expect(after.fingerprint == c.after.fingerprint, "\(c.name)")
            #expect([after.deviceId, after.token, after.hubId, after.account] == ["d", "slh1_t", "hub-1", "anna"])
        }
    }

    private static func credentials(hub: String = "https://192.168.1.10:7843", away: String? = nil, internet: String?) -> HubCredentials {
        var credentials = HubCredentials(hubURL: url(hub), deviceId: "d", token: "slh1_t", fingerprint: "PIN", hubId: "hub-1", hubName: "Hub")
        credentials.awayURL = away.map(url)
        credentials.internetURL = internet.map(url)
        return credentials
    }

    @Test func anotherHubCountsAsForeignOnlyAtTheInternetAddress() throws {
        struct Case: Decodable { var stored: String; var welcome: String; var address: URL; var foreign: Bool }
        for c in try Self.cases("foreign", Case.self) {
            var credentials = Self.credentials(internet: "https://songless.example.org")
            credentials.hubId = c.stored
            #expect(credentials.isForeign(try Self.welcome(.object([:]), hub: c.welcome), from: c.address) == c.foreign, "\(c)")
        }
    }

    @Test func thePinIsForEveryAddressButTheInternetOne() throws {
        struct Case: Decodable { var address: URL; var pin: String? }
        let credentials = Self.credentials(away: "https://100.101.102.103:7843", internet: "https://songless.example.org")
        for c in try Self.cases("pins", Case.self) { #expect(credentials.pin(for: c.address) == c.pin, "\(c)") }
    }

    @Test func theInternetAddressIsNeverTheOwnNetwork() throws {
        struct Case: Decodable { var address: URL; var internet: String?; var welcomeInternet: Bool?; var own: Bool }
        for c in try Self.cases("ownNetwork", Case.self) {
            #expect(Self.credentials(internet: c.internet).isOwnNetwork(c.address, internet: c.welcomeInternet == true) == c.own, "\(c)")
        }
    }

    @Test func theFirstSyncWithAHub() throws {
        struct Case: Decodable { var revision: Int64; var library: String?; var begins: Bool }
        for c in try Self.cases("firstSync", Case.self) {
            #expect(HubRestart.begins(revision: c.revision, library: c.library) == c.begins, "\(c)")
        }
    }

    // MARK: What is kept, and what is shown

    @Test func addressesAreTriedInOrderEachOnce() {
        var credentials = Self.credentials(hub: "https://hub.example.org/", away: "https://192.168.1.20:7843/", internet: "https://HUB.example.org:443")
        credentials.foundURL = url("https://192.168.1.20:7843")
        #expect(credentials.addresses.map(\.absoluteString) == ["https://192.168.1.20:7843", "https://hub.example.org/"])
    }

    @Test func credentialsFromBeforeStillOpenAndNewOnesComeBackWhole() throws {
        // As the app saved them until now.
        let old = try JSONDecoder().decode(HubCredentials.self, from: Data(#"{"hubURL":"https://192.168.1.10:7843","deviceId":"d","token":"slh1_t","fingerprint":"PIN","hubId":"hub-1","hubName":"Hub","awayURL":"https://100.101.102.103:7843"}"#.utf8))
        #expect(old.account == nil && old.internetURL == nil && old.pin(for: old.hubURL) == "PIN")
        var signedIn = old
        signedIn.account = "anna"
        signedIn.internetURL = url("https://songless.example.org")
        #expect(try JSONDecoder().decode(HubCredentials.self, from: JSONEncoder().encode(signedIn)) == signedIn)
    }

    @Test func passwordsAndTokensStayOutOfTexts() throws {
        let secret = "correct horse battery"
        let request = LoginRequest(name: secret, password: secret, device: phone)
        let reply = HubLoginResponse(deviceId: "d", token: secret, hub: HubInfo(id: "h", name: "", version: ""))
        var dumped = ""
        dump(request, to: &dumped)
        for text in ["\(request)", String(reflecting: request), dumped, "\(reply)", String(reflecting: reply)] { #expect(!text.contains(secret)) }
    }

    @Test func aNewInstallId() {
        let id = HubSignIn.newInstallId()
        #expect(id.count == 32 && id.allSatisfy { "0123456789abcdef".contains($0) })
        #expect(id != HubSignIn.newInstallId())
    }

    // MARK: Finding the hub

    /// Answers by address and path, and notes what was asked (with the pin).
    private final class FakeWire: @unchecked Sendable {
        private let lock = NSLock()
        private var _asked: [String] = []
        var asked: [String] { lock.withLock { _asked } }
        let answers: @Sendable (_ address: String, _ path: String, _ pin: String?) -> HubSignIn.Answer
        var pin: String? = "PIN"

        init(_ answers: @escaping @Sendable (String, String, String?) -> HubSignIn.Answer) { self.answers = answers }

        var wire: HubSignIn.Wire {
            HubSignIn.Wire(send: { [self] request, pin, _ in
                try Task.checkCancellation()
                let path = request.url!.path
                let address = String(request.url!.absoluteString.dropLast(path.count))
                lock.withLock { _asked.append("\(request.httpMethod ?? "GET") \(address) \(path)\(pin.map { " \($0)" } ?? "")") }
                return answers(address, path, pin)
            }, readPin: { [self] _ in pin })
        }
    }

    private static func info(_ signIn: String, id: String = "hub-1") -> HubSignIn.Answer {
        HubSignIn.Answer(status: 200, body: Data(#"{"id":"\#(id)","name":"Songless Server","version":"1","protocols":[1],"tls":true\#(signIn)}"#.utf8))
    }

    private static func code(_ body: () async throws -> Void) async -> String? {
        do { try await body() } catch { return (error as? HubError)?.code ?? "\(type(of: error))" }
        return nil
    }

    @Test func aHubAtHomeIsFoundWithItsPin() async throws {
        let fake = FakeWire { _, _, pin in pin == "PIN" ? Self.info(#","signIn":true"#) : HubSignIn.Answer(isUntrusted: true) }
        let place = try await HubSignIn.find("192.168.1.10", wire: fake.wire)
        #expect(place == HubSignIn.Place(url: url("https://192.168.1.10:7843"), pin: "PIN", hubName: "Songless Server"))
        #expect(fake.asked == ["GET https://192.168.1.10:7843 /v1/info", "GET https://192.168.1.10:7843 /v1/info PIN"])
        fake.pin = nil
        #expect(await Self.code { _ = try await HubSignIn.find("192.168.1.10", wire: fake.wire) } == HubErrorCode.unreachable)
        // Where nothing can read a certificate.
        let blind = HubSignIn.Wire(send: fake.wire.send, readPin: nil)
        #expect(await Self.code { _ = try await HubSignIn.find("192.168.1.10", wire: blind) } == HubErrorCode.untrustedCertificate)
    }

    @Test func theInternetPortIsKnownByItsEmptyAnswer() async throws {
        let fake = FakeWire { address, path, _ in
            // The tailnet's name: nobody at the hub's own port, Funnel at 443.
            guard address == "https://box.tail1234.ts.net" else { return HubSignIn.Answer() }
            return HubSignIn.Answer(status: path == HubProtocol.loginPath ? 204 : 404)
        }
        let place = try await HubSignIn.find("box.tail1234.ts.net", wire: fake.wire)
        #expect(place == HubSignIn.Place(url: url("https://box.tail1234.ts.net"), pin: nil, hubName: nil))
        #expect(fake.asked.map { String($0.split(separator: " ")[2]) } == ["/v1/info", "/v1/info", "/v1/login"])
    }

    @Test func aStrangerWithItsOwnCertificateIsNoPlaceForAPassword() async {
        let fake = FakeWire { _, _, _ in HubSignIn.Answer(isUntrusted: true) }
        #expect(await Self.code { _ = try await HubSignIn.find("songless.example.org", wire: fake.wire) } == HubErrorCode.untrustedCertificate)
        #expect(fake.asked == ["GET https://songless.example.org /v1/info"])
    }

    @Test func hubsWithoutAnAccountAndThingsThatAreNoHubSaySo() async {
        func find(_ answer: HubSignIn.Answer) async -> String? {
            await Self.code { _ = try await HubSignIn.find("songless.example.org", wire: FakeWire { _, _, _ in answer }.wire) }
        }
        #expect(await find(Self.info("")) == HubErrorCode.signInUnsupported)
        #expect(await find(Self.info(#","signIn":false"#)) == HubErrorCode.noAccount)
        #expect(await find(Self.info(#","signIn":true"#, id: "")) == HubErrorCode.unreachable)
        #expect(await find(HubSignIn.Answer(status: 200, body: Data("<html>".utf8))) == HubErrorCode.unreachable)
        #expect(await find(HubSignIn.Answer(status: 404)) == HubErrorCode.unreachable)
        #expect(await find(HubSignIn.Answer()) == HubErrorCode.unreachable)
    }

    // MARK: Sending the password

    private static let place = HubSignIn.Place(url: url("https://192.168.1.10:7843"), pin: "PIN")

    private static func signIn(_ answer: HubSignIn.Answer, at place: HubSignIn.Place = place) async throws -> (HubCredentials, [String]) {
        let fake = FakeWire { _, _, _ in answer }
        return (try await HubSignIn.signIn(place, name: " Anna", password: "made-up password", device: phone, wire: fake.wire), fake.asked)
    }

    private static func refused(_ status: Int?, _ body: String = "", retryAfter: Double? = nil, untrusted: Bool = false) async -> HubError? {
        do {
            _ = try await signIn(HubSignIn.Answer(status: status, body: Data(body.utf8), retryAfter: retryAfter, isUntrusted: untrusted))
            return nil
        } catch { return error as? HubError }
    }

    @Test func refusalsComeWithTheirCodeAndTheWait() async {
        #expect(await Self.refused(403, #"{"error":{"code":"invalidCredentials","message":"wrong name or password"}}"#)?.code == HubErrorCode.invalidCredentials)
        #expect(await Self.refused(409, #"{"error":{"code":"tooManyDevices"}}"#)?.code == HubErrorCode.tooManyDevices)
        let limited = await Self.refused(429, #"{"error":{"code":"rateLimited","retryAfterMs":30000}}"#, retryAfter: 30)
        #expect(limited?.code == HubErrorCode.rateLimited && limited?.retryAfterMs == 30_000)
        let bare = await Self.refused(429, retryAfter: 7)
        #expect(bare?.code == HubErrorCode.rateLimited && bare?.retryAfterMs == 7_000)
        #expect(await Self.refused(429, retryAfter: .infinity)?.retryAfterMs == 86_400_000)
        #expect(await Self.refused(413)?.code == HubErrorCode.badRequest)
        #expect(await Self.refused(502, #"{"error":{"code":"internal"}}"#)?.code == HubErrorCode.unreachable)
        #expect(await Self.refused(307)?.code == HubErrorCode.unreachable)
        #expect(await Self.refused(200, "<html>")?.code == HubErrorCode.unreachable)
        #expect(await Self.refused(200, #"{"deviceId":"d","token":"","hub":{"id":"h"}}"#)?.code == HubErrorCode.unreachable)
        #expect(await Self.refused(nil)?.code == HubErrorCode.unreachable)
        #expect(await Self.refused(nil, untrusted: true)?.code == HubErrorCode.untrustedCertificate)
    }

    @Test func aRightPasswordGoesOnlyToTheConfirmedPlace() async throws {
        let answer = HubSignIn.Answer(status: 200, body: Data(#"{"deviceId":"d1","token":"slh1_new","hub":{"id":"hub-1","name":"Songless Server"},"internetUrl":"https://songless.example.org"}"#.utf8))
        let (credentials, asked) = try await Self.signIn(answer)
        #expect(asked == ["POST https://192.168.1.10:7843 /v1/login PIN"])
        #expect(credentials.account == "anna" && credentials.token == "slh1_new" && credentials.fingerprint == "PIN")
        #expect(credentials.internetURL == url("https://songless.example.org"))
        // Plain http to anything but this device: nothing is sent.
        for address in ["http://192.168.1.10:7843", "http://songless.example.org", "http://127.0.0.1.example.org"] {
            let code = await Self.code { _ = try await Self.signIn(answer, at: HubSignIn.Place(url: url(address))) }
            #expect(code == HubErrorCode.insecureAddress, "\(address)")
        }
    }

    @Test func stoppingIsNoFailure() async {
        let task = Task { () -> String? in
            while !Task.isCancelled { await Task.yield() }
            return await Self.code { _ = try await HubSignIn.find("http://127.0.0.1:9") }
        }
        task.cancel()
        #expect(await task.value == "CancellationError")
    }
}

#if canImport(Glibc) || canImport(Darwin)
/// Over a real connection on this machine: what is sent, and that a redirect isn't followed.
@Suite(.serialized) struct HubSignInWireTests {
    private static func answer(_ status: String, _ body: String = "", header: String = "") -> String {
        "HTTP/1.1 \(status)\r\n\(header)Content-Length: \(body.utf8.count)\r\nConnection: close\r\n\r\n\(body)"
    }

    @Test func signsInOverARealConnection() async throws {
        let hub = try LoopbackServer { request in
            if request.hasPrefix("GET /v1/info ") {
                return Self.answer("200 OK", #"{"id":"hub-1","name":"Songless Server","version":"1","protocols":[1],"tls":false,"signIn":true}"#)
            }
            if request.hasPrefix("POST /v1/login ") {
                return Self.answer("200 OK", #"{"deviceId":"d1","token":"slh1_new","hub":{"id":"hub-1","name":"Songless Server","version":"1"}}"#)
            }
            return Self.answer("404 Not Found")
        }
        defer { hub.stop() }
        let place = try await HubSignIn.find("http://127.0.0.1:\(hub.port)")
        #expect(place.pin == nil && place.hubName == "Songless Server")
        let credentials = try await HubSignIn.signIn(place, name: "Anna ", password: "made-up \"password\"", device: phone)
        #expect(credentials.token == "slh1_new" && credentials.account == "anna")
        let sent = try #require(hub.requests.last)
        #expect(sent.lowercased().contains("content-type: application/json"))
        let body = try JSONDecoder().decode(HubJSON.self, from: Data(try #require(sent.range(of: "\r\n\r\n").map { sent[$0.upperBound...] }).utf8))
        #expect(body == .object(["name": .string("anna"), "password": .string("made-up \"password\""), "device": .object([
            "name": .string("Phone"), "kind": .string("iphone"), "installId": .string("0123456789abcdef0123456789abcdef"),
        ])]))
    }

    @Test func aRedirectIsNotFollowed() async throws {
        let elsewhere = try LoopbackServer { _ in Self.answer("200 OK", "{}") }
        defer { elsewhere.stop() }
        let target = "Location: http://127.0.0.1:\(elsewhere.port)/v1/login\r\n"
        let hub = try LoopbackServer { _ in Self.answer("307 Temporary Redirect", header: target) }
        defer { hub.stop() }
        await #expect(throws: HubError.self) {
            try await HubSignIn.signIn(HubSignIn.Place(url: url("http://127.0.0.1:\(hub.port)")), name: "anna", password: "made-up", device: phone)
        }
        await #expect(throws: HubError.self) { try await HubSignIn.find("http://127.0.0.1:\(hub.port)") }
        #expect(hub.requests.count == 2)
        #expect(elsewhere.requests.isEmpty)
    }

    @Test func aPlaceThatSaysNothingIsGivenUp() async throws {
        let silent = try LoopbackServer { _ in nil }
        defer { silent.stop() }
        let started = Date()
        #expect(await HubSignIn.info(url("http://127.0.0.1:\(silent.port)"), pin: nil, limit: 1) == nil)
        #expect(Date().timeIntervalSince(started) < 5)
    }
}

/// A tiny HTTP server on 127.0.0.1, one request per connection. Nil answers nothing and keeps the connection open.
private final class LoopbackServer: @unchecked Sendable {
    let port: UInt16
    private let listener: Int32
    private let lock = NSLock()
    private var _requests: [String] = []
    private var open: [Int32] = []
    private var stopped = false
    var requests: [String] { lock.withLock { _requests } }

    init(answer: @escaping @Sendable (String) -> String?) throws {
        #if canImport(Glibc)
        let stream = Int32(SOCK_STREAM.rawValue)
        #else
        let stream = SOCK_STREAM
        #endif
        let listener = socket(AF_INET, stream, 0)
        var address = sockaddr_in()
        address.sin_family = sa_family_t(AF_INET)
        address.sin_addr.s_addr = UInt32(0x7f00_0001).bigEndian
        var length = socklen_t(MemoryLayout<sockaddr_in>.size)
        let bound = withUnsafeMutablePointer(to: &address) {
            $0.withMemoryRebound(to: sockaddr.self, capacity: 1) { bind(listener, $0, length) == 0 && listen(listener, 8) == 0 && getsockname(listener, $0, &length) == 0 }
        }
        guard listener >= 0, bound else { throw CancellationError() }
        self.listener = listener
        port = UInt16(bigEndian: address.sin_port)
        Thread.detachNewThread { [self] in
            while true {
                let client = accept(listener, nil, nil)
                guard client >= 0 else { return }
                serve(client, answer)
            }
        }
    }

    private func serve(_ client: Int32, _ answer: (String) -> String?) {
        var data = Data(), buffer = [UInt8](repeating: 0, count: 4096)
        while !Self.isWhole(data) {
            let count = recv(client, &buffer, buffer.count, 0)
            if count <= 0 { break }
            data.append(contentsOf: buffer[..<count])
        }
        let request = String(decoding: data, as: UTF8.self)
        if !request.isEmpty { lock.withLock { _requests.append(request) } }
        guard !request.isEmpty, let text = answer(request) else {
            return lock.withLock { open.append(client) }
        }
        let bytes = Array(text.utf8)
        _ = send(client, bytes, bytes.count, 0)
        close(client)
    }

    private static func isWhole(_ data: Data) -> Bool {
        let text = String(decoding: data, as: UTF8.self)
        guard let head = text.range(of: "\r\n\r\n") else { return false }
        let length = text[..<head.lowerBound].lowercased().split(separator: "\r\n").first { $0.hasPrefix("content-length:") }
            .flatMap { Int($0.dropFirst(15).trimmingCharacters(in: .whitespaces)) } ?? 0
        return text[head.upperBound...].utf8.count >= length
    }

    func stop() {
        lock.withLock {
            guard !stopped else { return }
            stopped = true
            shutdown(listener, Int32(2))
            close(listener)
            for client in open { close(client) }
        }
    }
}
#endif

// MARK: - The connection

@MainActor
@Suite(.serialized) struct HubInternetTests {
    static let internet = url("https://songless.example.org")

    /// What a hub says in its welcome.
    struct Greeting {
        var hub = "h1"
        /// Came in through the internet port, only to sync.
        var outside = false
        var control = false
        var internetURL: String? = "https://songless.example.org"
        var away: String?
        var home: String?

        var text: String {
            var data = #""protocol":1,"deviceId":"me","hub":{"id":"\#(hub)","name":"Songless Server","version":"0.2.0"},"serverTime":1765396800000,"heartbeatSeconds":15,"presenceTimeoutSeconds":45"#
            data += #","snapshot":{"devices":[{"id":"me","name":"Phone","kind":"iphone","online":false,"syncing":true,"lastSeenAt":1,"pairedAt":1}],"states":[]},"features":["library"]"#
            if outside { data += #","internet":true"# + (control ? "" : #","access":"library""#) }
            if let internetURL { data += #","internetUrl":"\#(internetURL)""# }
            if let away { data += #","awayUrls":["\#(away)"]"# }
            if let home { data += #","home":{"url":"\#(home)","fingerprint":"NEW"}"# }
            return #"{"type":"welcome","re":"hello","data":{\#(data)}}"#
        }
    }

    /// Which addresses answer `/v1/info`, and who was asked with which pin.
    final class Infos: @unchecked Sendable {
        private let lock = NSLock()
        private var _asked: [String] = []
        private var _answering: [String: String] = [:]
        var asked: [String] { lock.withLock { _asked } }
        func answers(_ host: String, as hub: String = "h1") { lock.withLock { _answering[host] = hub } }
        func ask(_ url: URL, _ pin: String?) -> HubInfoResponse? {
            let id = lock.withLock {
                _asked.append("\(url.host ?? "") \(pin ?? "-")")
                return _answering[url.host ?? ""]
            }
            return id.flatMap { try? JSONDecoder().decode(HubInfoResponse.self, from: Data(#"{"id":"\#($0)"}"#.utf8)) }
        }
    }

    /// A client whose pauses would outlast the test: what it does in time, it does without one.
    func client(_ transport: FakeHubTransport, _ infos: Infos = Infos(), away: String? = nil, knowsInternet: Bool = true, near: TimeInterval = 60,
                lookAfter: TimeInterval = 600, lookEvery: TimeInterval = 600, pause: TimeInterval = 600) -> HubClient {
        var credentials = HubCredentials(hubURL: url("https://192.168.1.5:7843"), deviceId: "me", token: "slh1_secret", fingerprint: "PIN",
                                         hubId: "h1", hubName: "Songless Server")
        credentials.awayURL = away.map(url)
        credentials.internetURL = knowsInternet ? Self.internet : nil
        credentials.account = "anna"
        var options = HubClient.Options()
        options.minReconnectDelay = pause
        options.maxReconnectDelay = pause
        options.connectTimeout = 120
        options.nearConnectTimeout = near
        options.homeLookAfter = lookAfter
        options.homeLookEvery = lookEvery
        options.askInfo = { infos.ask($0, $1) }
        return HubClient(credentials: credentials, device: phone, transport: transport, options: options)
    }

    func hosts(_ transport: FakeHubTransport) -> [String] { transport.urls.map { $0.host ?? "" } }

    /// Nobody at home: the client syncs through the internet address, on the second socket.
    func outside(_ client: HubClient, _ transport: FakeHubTransport, _ greeting: Greeting = Greeting(outside: true)) async -> FakeHubTransport.Socket {
        client.start()
        #expect(await eventually { transport.sockets.count == 1 })
        transport.sockets[0].hubCloses(code: nil, reason: "unreachable")
        #expect(await eventually { transport.sockets.count == 2 })
        return await welcomed(client, transport, greeting)
    }

    @discardableResult
    func welcomed(_ client: HubClient, _ transport: FakeHubTransport, _ greeting: Greeting) async -> FakeHubTransport.Socket {
        let socket = transport.sockets[transport.sockets.count - 1]
        socket.open()
        socket.hubSends(greeting.text)
        #expect(await eventually { client.connectionState == .connected })
        return socket
    }

    @Test func everyAddressGetsItsTurnWithItsPinAndWithoutAPause() async throws {
        let transport = FakeHubTransport()
        let client = client(transport, away: "https://100.101.102.103:7843")
        var looked = 0
        client.locate = { _ in looked += 1; return nil }
        client.start()
        for n in 1...3 {
            #expect(await eventually { transport.sockets.count == n })
            #expect(looked == 0)
            transport.sockets[n - 1].hubCloses(code: nil, reason: "unreachable")
        }
        #expect(hosts(transport) == ["192.168.1.5", "100.101.102.103", "songless.example.org"])
        #expect(transport.pins == ["PIN", "PIN", nil])
        // Only now it looks around, and rests.
        #expect(await eventually { looked == 1 })
        try await Task.sleep(nanoseconds: 100_000_000)
        #expect(transport.sockets.count == 3)
        // On another network all of them again.
        client.reconnectNow()
        for n in 4...6 {
            #expect(await eventually { transport.sockets.count == n })
            transport.sockets[n - 1].hubCloses(code: nil)
        }
        client.stop()
    }

    @Test func aPlaceThatNeverAnswersHoldsNobodyUp() async throws {
        let transport = FakeHubTransport()
        let client = client(transport, near: 0.05)
        client.start()
        #expect(await eventually { transport.sockets.count == 2 })
        #expect(transport.sockets[0].closedWith == HubCloseCode.goingAway)
        // The internet address has the usual time, and so has one that connected.
        try await Task.sleep(nanoseconds: 200_000_000)
        #expect(transport.sockets[1].closedWith == nil)
        client.stop()

        let slow = FakeHubTransport(), second = self.client(slow, near: 0.05)
        second.start()
        #expect(await eventually { slow.sockets.count == 1 })
        slow.sockets[0].open()
        try await Task.sleep(nanoseconds: 200_000_000)
        #expect(slow.sockets[0].closedWith == nil)
        second.stop()
    }

    @Test func helloNamesTheInstallation() async throws {
        let transport = FakeHubTransport()
        let client = client(transport)
        client.start()
        #expect(await eventually { transport.sockets.count == 1 })
        transport.sockets[0].open()
        #expect(await eventually { transport.sockets[0].sent.first?.contains(#""installId":"0123456789abcdef0123456789abcdef""#) == true })
        client.stop()
    }

    @Test func awayFromHomeItOnlySyncsAndTellsEverythingOnceBack() async throws {
        let transport = FakeHubTransport(), infos = Infos()
        let client = client(transport, infos)
        client.publish(HubPlaybackState(track: HubTrack(id: "a", provider: "youtubeMusic", title: "A"), positionMs: 5000, isPlaying: false))
        let socket = await outside(client, transport)
        #expect(client.isLibraryOnly && client.isFromInternet && !client.isOwnNetwork)
        #expect(client.me?.syncing == true)
        client.publish(HubPlaybackState(track: HubTrack(id: "b", provider: "youtubeMusic", title: "B"), positionMs: 7000, isPlaying: false))
        client.clearState()
        client.publish(HubPlaybackState(track: HubTrack(id: "c", provider: "youtubeMusic", title: "C"), positionMs: 9000, isPlaying: false))
        try await Task.sleep(nanoseconds: 50_000_000)
        #expect(Set(socket.sent.compactMap { try? HubEnvelope.parse($0).type }) == [HubMessageType.hello])

        infos.answers("192.168.1.5")
        client.lookForHome()
        #expect(await eventually { transport.sockets.count == 3 })
        #expect(infos.asked == ["192.168.1.5 PIN"])
        #expect(socket.closedWith == HubCloseCode.goingAway)
        let home = await welcomed(client, transport, Greeting())
        #expect(hosts(transport).last == "192.168.1.5")
        #expect(!client.isLibraryOnly && !client.isFromInternet && client.isOwnNetwork)
        #expect(await eventually { home.sent(HubMessageType.statePublish).count == 1 })
        #expect(home.sent.contains { $0.contains(#""id":"c""#) })
        client.stop()
    }

    @Test func aClearedStateIsToldOnceBackToo() async throws {
        let transport = FakeHubTransport(), infos = Infos()
        let client = client(transport, infos)
        let socket = await outside(client, transport)
        client.clearState()
        infos.answers("192.168.1.5")
        client.lookForHome()
        #expect(await eventually { transport.sockets.count == 3 })
        let home = await welcomed(client, transport, Greeting())
        #expect(await eventually { home.sent(HubMessageType.stateClear).count == 1 })
        #expect(socket.sent(HubMessageType.stateClear).isEmpty)
        client.stop()
    }

    @Test func withRemoteControlAllowedItPublishesButIsNotAtHome() async throws {
        let transport = FakeHubTransport()
        let client = client(transport)
        client.publish(HubPlaybackState(track: HubTrack(id: "a", provider: "youtubeMusic", title: "A"), positionMs: 0, isPlaying: false))
        let socket = await outside(client, transport, Greeting(outside: true, control: true))
        #expect(!client.isLibraryOnly && client.isFromInternet && !client.isOwnNetwork)
        #expect(await eventually { socket.sent(HubMessageType.statePublish).count == 1 })
        client.stop()
    }

    @Test func itComesHomeByItself() async throws {
        let transport = FakeHubTransport(), infos = Infos()
        let client = client(transport, infos, lookAfter: 0.05, lookEvery: 0.1)
        _ = await outside(client, transport)
        // The first look finds nobody; the hub comes back later. No event, no call.
        #expect(await eventually { infos.asked.count >= 1 })
        #expect(transport.sockets.count == 2)
        infos.answers("192.168.1.5")
        #expect(await eventually { transport.sockets.count == 3 })
        await welcomed(client, transport, Greeting())
        #expect(client.address.host == "192.168.1.5")
        let asked = infos.asked.count
        try await Task.sleep(nanoseconds: 300_000_000)
        #expect(infos.asked.count == asked)
        client.stop()
    }

    @Test func theUsualTimes() {
        let options = HubClient.Options()
        #expect(options.nearConnectTimeout == 3 && options.homeLookAfter == 10 && options.homeLookEvery == 300)
    }

    @Test func theAwayAddressCountsAndAnotherHubThereDoesNot() async throws {
        let transport = FakeHubTransport(), infos = Infos()
        let client = client(transport, infos)
        _ = await outside(client, transport, Greeting(outside: true, away: "https://100.101.102.103:7843"))
        #expect(client.credentials.awayURL?.host == "100.101.102.103")
        infos.answers("192.168.1.5", as: "h2")
        client.lookForHome()
        #expect(await eventually { infos.asked.count == 2 })
        try await Task.sleep(nanoseconds: 50_000_000)
        #expect(transport.sockets.count == 2)
        // Tailscale was turned on.
        infos.answers("100.101.102.103")
        client.lookForHome()
        #expect(await eventually { transport.sockets.count == 3 })
        #expect(hosts(transport).last == "100.101.102.103")
        #expect(transport.pins.last == "PIN")
        client.stop()
    }

    @Test func homeThatAnswersButTakesNoConnectionDoesNotSendItBackAndForth() async throws {
        let transport = FakeHubTransport(), infos = Infos()
        infos.answers("192.168.1.5")
        let client = client(transport, infos, lookAfter: 0.05)
        _ = await outside(client, transport)
        #expect(await eventually { transport.sockets.count == 3 })
        transport.sockets[2].hubCloses(code: nil, reason: "refused")
        // Back at once, and there it stays.
        #expect(await eventually { transport.sockets.count == 4 })
        await welcomed(client, transport, Greeting(outside: true))
        #expect(client.address == Self.internet)
        try await Task.sleep(nanoseconds: 300_000_000)
        #expect(infos.asked.count == 1)
        #expect(transport.sockets.count == 4)
        client.stop()
    }

    @Test func anotherHubAtTheInternetAddressGetsNothingAndChangesNothing() async throws {
        let transport = FakeHubTransport()
        let client = client(transport)
        var heard: [String] = []
        client.onWelcome = { _ in heard.append("welcome") }
        client.onAddressChanged = { _ in heard.append("address") }
        client.onLibraryChanged = { _ in heard.append("library") }
        client.onRevoked = { _ in heard.append("revoked") }
        client.publish(HubPlaybackState(track: HubTrack(id: "a", provider: "youtubeMusic", title: "A"), positionMs: 0, isPlaying: false))
        let before = client.credentials
        client.start()
        #expect(await eventually { transport.sockets.count == 1 })
        transport.sockets[0].hubCloses(code: nil)
        #expect(await eventually { transport.sockets.count == 2 })
        let stranger = transport.sockets[1]
        stranger.open()
        let change = #"{"type":"library.changed","data":{"records":[],"revision":9}}"#
        stranger.hubSends(change)
        stranger.hubSends(Greeting(hub: "h2", outside: true, away: "https://203.0.113.9", home: "https://203.0.113.9:7843").text)
        stranger.hubSends(change)
        #expect(await eventually { stranger.closedWith != nil && client.connectionState == .disconnected })
        try await Task.sleep(nanoseconds: 50_000_000)
        #expect(heard.isEmpty)
        #expect(client.credentials == before)
        #expect(!client.isLibraryOnly && client.hub == nil)
        #expect(stranger.sent.count == 1)
        client.stop()
    }

    @Test func atHomeItLearnsTheInternetAddressAndForgetsItAgain() async throws {
        let transport = FakeHubTransport()
        let client = client(transport, knowsInternet: false, pause: 0.01)
        var saved: [URL?] = []
        client.onAddressChanged = { saved.append($0.internetURL) }
        client.start()
        #expect(await eventually { transport.sockets.count == 1 })
        await welcomed(client, transport, Greeting())
        #expect(client.credentials.internetURL == Self.internet && client.isOwnNetwork)
        transport.sockets[0].hubCloses(code: nil)
        #expect(await eventually { transport.sockets.count == 2 })
        await welcomed(client, transport, Greeting(internetURL: nil))
        #expect(saved == [Self.internet, nil])
        client.stop()
    }

    @Test func fromOutsideItLearnsWhereHomeIsNow() async throws {
        let transport = FakeHubTransport()
        let client = client(transport)
        var saved: HubCredentials?
        client.onAddressChanged = { saved = $0 }
        _ = await outside(client, transport, Greeting(outside: true, home: "https://192.168.1.9:7843"))
        #expect(saved?.foundURL?.host == "192.168.1.9" && saved?.hubURL.host == "192.168.1.5" && saved?.fingerprint == "NEW")
        #expect(client.address == Self.internet)
        client.stop()
    }

    /// Only a hub that says so ends it: not one that can't be reached, wherever.
    @Test func onlyAVoidTokenEndsIt() async throws {
        let transport = FakeHubTransport()
        let client = client(transport)
        var revoked = 0
        client.onRevoked = { _ in revoked += 1 }
        client.start()
        for n in 1...2 {
            #expect(await eventually { transport.sockets.count == n })
            transport.sockets[n - 1].hubCloses(code: n == 1 ? nil : 1011, reason: "bad gateway")
        }
        #expect(await eventually { client.connectionState == .disconnected })
        #expect(revoked == 0)
        client.reconnectNow()
        #expect(await eventually { transport.sockets.count == 3 })
        transport.sockets[2].open()
        transport.sockets[2].hubCloses(code: HubCloseCode.unauthorized, reason: "unknown token")
        #expect(await eventually { client.connectionState == .stopped })
        #expect(revoked == 1)
    }

    @Test func lookingForHomeDoesNoHarmInAnyState() async throws {
        let transport = FakeHubTransport(), infos = Infos()
        infos.answers("192.168.1.5")
        let client = client(transport, infos)
        client.lookForHome()
        client.start()
        client.lookForHome()
        #expect(await eventually { transport.sockets.count == 1 })
        await welcomed(client, transport, Greeting())
        client.lookForHome()
        client.stop()
        client.lookForHome()
        try await Task.sleep(nanoseconds: 50_000_000)
        #expect(infos.asked.isEmpty)
        #expect(transport.sockets.count == 1)
        #expect(client.connectionState == .stopped)
    }

    /// Songless left while it looked: nothing connects afterwards.
    @Test func aLookThatEndsAfterLeavingChangesNothing() async throws {
        let transport = FakeHubTransport(), infos = Infos()
        let client = client(transport, infos)
        _ = await outside(client, transport)
        infos.answers("192.168.1.5")
        client.lookForHome()
        client.suspend()
        try await Task.sleep(nanoseconds: 100_000_000)
        #expect(transport.sockets.count == 2)
        client.start()
        #expect(await eventually { transport.sockets.count == 3 })
        #expect(hosts(transport).last == "songless.example.org")
        client.stop()
    }

    // MARK: Leaving

    @Test func leavingWaitsForASyncButNotForever() {
        func stays(_ seconds: TimeInterval, _ state: HubClient.ConnectionState, syncing: Bool = false, unsent: Bool = false) -> Bool {
            HubLeaving.staysConnected(after: seconds, state, isSyncing: syncing, hasUnsent: unsent)
        }
        for state in [HubClient.ConnectionState.connected, .connecting, .disconnected] { #expect(stays(7.9, state)) }
        #expect(!stays(8, .connected) && !stays(8, .connected, unsent: true))
        #expect(stays(8, .connected, syncing: true) && stays(24.9, .connected, syncing: true) && !stays(25, .connected, syncing: true))
        #expect(!stays(8, .connecting))
        #expect(stays(8, .connecting, unsent: true) && stays(20, .disconnected, unsent: true) && !stays(25, .connecting, unsent: true))
        #expect(!stays(8, .stopped, syncing: true, unsent: true))
    }
}
