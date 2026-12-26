import Foundation
import Testing
@testable import SonglessHubKit

/// A transport whose sockets the test drives: it sees what the client sends and plays the hub's part.
final class FakeHubTransport: HubTransport, @unchecked Sendable {
    final class Socket: HubSocket, @unchecked Sendable {
        let continuation: AsyncStream<HubSocketEvent>.Continuation
        private let lock = NSLock()
        private var _sent: [String] = []
        private var _closedWith: Int?

        init(_ continuation: AsyncStream<HubSocketEvent>.Continuation) { self.continuation = continuation }

        var sent: [String] { lock.withLock { _sent } }
        var closedWith: Int? { lock.withLock { _closedWith } }
        func sent(_ type: String) -> [HubEnvelope] { sent.compactMap { try? HubEnvelope.parse($0) }.filter { $0.type == type } }

        func send(_ text: String) { lock.withLock { _sent.append(text) } }
        func close(code: Int) {
            lock.withLock { _closedWith = code }
            hubCloses(code: code, reason: "closed by client")
        }
        func open() { continuation.yield(.opened) }
        func hubSends(_ text: String) { continuation.yield(.message(text)) }
        func hubCloses(code: Int?, reason: String? = nil) {
            continuation.yield(.closed(code: code, reason: reason))
            continuation.finish()
        }
    }

    private let lock = NSLock()
    private var _sockets: [Socket] = []
    private var _urls: [URL] = []
    private var _pins: [String?] = []
    var sockets: [Socket] { lock.withLock { _sockets } }
    var urls: [URL] { lock.withLock { _urls } }
    var pins: [String?] { lock.withLock { _pins } }

    func connect(to url: URL, pin: String?) -> (socket: any HubSocket, events: AsyncStream<HubSocketEvent>) {
        let (stream, continuation) = AsyncStream.makeStream(of: HubSocketEvent.self)
        let socket = Socket(continuation)
        lock.withLock {
            _sockets.append(socket)
            _urls.append(url)
            _pins.append(pin)
        }
        return (socket, stream)
    }
}

@MainActor
func eventually(_ timeout: TimeInterval = 3, _ condition: @MainActor () -> Bool) async -> Bool {
    let deadline = Date().addingTimeInterval(timeout)
    while Date() < deadline {
        if condition() { return true }
        try? await Task.sleep(nanoseconds: 5_000_000)
    }
    return condition()
}

func welcomeText(serverTime: Int64 = 1_765_396_800_000, active: String? = "pc", pcState: String? = nil, away: String? = nil) -> String {
    let states = pcState.map { #"[{"deviceId":"pc","state":\#($0)}]"# } ?? "[]"
    let activeJSON = active.map { "\"\($0)\"" } ?? "null"
    let awayJSON = away.map { #","awayUrls":["\#($0)"]"# } ?? ""
    return #"""
    {"type":"welcome","re":"hello","data":{"protocol":1,"deviceId":"me","hub":{"id":"h1","name":"Test Hub","version":"0.1.0"},"serverTime":\#(serverTime),"heartbeatSeconds":15,"presenceTimeoutSeconds":45,"snapshot":{"devices":[{"id":"pc","name":"Desktop","kind":"pc","online":true,"lastSeenAt":1,"pairedAt":2},{"id":"me","name":"iPhone","kind":"iphone","online":true,"lastSeenAt":1,"pairedAt":1}],"states":\#(states),"activeDeviceId":\#(activeJSON)}\#(awayJSON)}}
    """#
}

@MainActor
@Suite(.serialized) struct HubClientTests {
    let credentials = HubCredentials(hubURL: URL(string: "http://192.168.1.5:7843")!, deviceId: "me", token: "slh1_secret",
                                     fingerprint: nil, hubId: "h1", hubName: "Test Hub")

    func client(_ transport: FakeHubTransport) -> HubClient {
        var options = HubClient.Options()
        options.minReconnectDelay = 0.01
        options.maxReconnectDelay = 0.05
        options.connectTimeout = 2
        options.requestTimeout = 2
        options.transferTimeout = 2
        return HubClient(credentials: credentials, device: HubDeviceInfo(kind: "iphone", model: "iPhone17,1", appVersion: "1.1.0"),
                         transport: transport, options: options)
    }

    /// Starts a client and welcomes it on the first socket.
    func connected(_ transport: FakeHubTransport, pcState: String? = nil) async throws -> (HubClient, FakeHubTransport.Socket) {
        let client = client(transport)
        client.start()
        #expect(await eventually { transport.sockets.count == 1 })
        let socket = transport.sockets[0]
        socket.open()
        #expect(await eventually { !socket.sent(HubMessageType.hello).isEmpty })
        socket.hubSends(welcomeText(pcState: pcState))
        #expect(await eventually { client.connectionState == .connected })
        return (client, socket)
    }

    @Test func helloThenWelcomeLoadsTheSnapshot() async throws {
        let transport = FakeHubTransport()
        let pc = #"{"track":{"id":"t","provider":"spotify","title":"Get Lucky","artists":[{"name":"Daft Punk"}],"durationMs":369000},"positionMs":1000,"positionAt":1765396800000,"isPlaying":true,"updatedAt":1}"#
        let (client, socket) = try await connected(transport, pcState: pc)
        #expect(transport.urls.first?.absoluteString == "ws://192.168.1.5:7843/v1/ws")
        let hello = try #require(socket.sent(HubMessageType.hello).first)
        #expect(hello.id == "hello")
        #expect(socket.sent[0].contains("\"token\":\"slh1_secret\""))
        #expect(socket.sent[0].contains("\"protocol\":1"))
        #expect(client.hub?.name == "Test Hub")
        // Pairing order.
        #expect(client.devices.map(\.id) == ["me", "pc"])
        #expect(client.me?.name == "iPhone")
        #expect(client.otherDevices.map(\.id) == ["pc"])
        #expect(client.activeDeviceId == "pc")
        #expect(client.states["pc"]?.track?.title == "Get Lucky")
        // The clock follows the hub's.
        #expect(abs(client.hubNow() - 1_765_396_800_000) < 2000)
        client.stop()
    }

    @Test func aDeadConnectionIsNoticedAtOnce() async throws {
        let transport = FakeHubTransport()
        let (client, first) = try await connected(transport)
        // Answered: the connection stays.
        client.checkNow(answer: 1)
        #expect(await eventually { !first.sent(HubMessageType.ping).isEmpty })
        let id = first.sent(HubMessageType.ping)[0].id ?? ""
        first.hubSends(#"{"type":"ok","re":"\#(id)","data":{"serverTime":1765396800000}}"#)
        try await Task.sleep(nanoseconds: 50_000_000)
        #expect(first.closedWith == nil)
        // No answer: a new one.
        client.checkNow(answer: 0.05)
        #expect(await eventually { transport.sockets.count == 2 })
        #expect(first.closedWith == HubCloseCode.goingAway)
        client.stop()
    }

    @Test func stateGoesOutAgainAfterEveryWelcome() async throws {
        let transport = FakeHubTransport()
        let client = client(transport)
        // Published while not connected: remembered.
        client.publish(HubPlaybackState(track: HubTrack(id: "a", provider: "youtubeMusic", title: "A"), positionMs: 5000, isPlaying: false))
        client.start()
        #expect(await eventually { transport.sockets.count == 1 })
        let first = transport.sockets[0]
        first.open()
        first.hubSends(welcomeText())
        #expect(await eventually { first.sent(HubMessageType.statePublish).count == 1 })
        // Connection lost: the next connection publishes it again.
        first.hubCloses(code: 1006)
        #expect(await eventually { transport.sockets.count == 2 })
        let second = transport.sockets[1]
        second.open()
        second.hubSends(welcomeText())
        #expect(await eventually { second.sent(HubMessageType.statePublish).count == 1 })
        // Cleared: the next welcome sends state.clear.
        client.clearState()
        #expect(await eventually { second.sent(HubMessageType.stateClear).count == 1 })
        client.stop()
    }

    // MARK: A hub whose address changed

    private func pinned(_ transport: FakeHubTransport, found: URL? = nil, connectTimeout: TimeInterval = 10, pause: TimeInterval = 0.02) -> HubClient {
        var credentials = HubCredentials(hubURL: URL(string: "https://192.168.1.5:7843")!, deviceId: "me", token: "slh1_secret",
                                         fingerprint: "pin", hubId: "h1", hubName: "Test Hub")
        credentials.foundURL = found
        var options = HubClient.Options()
        options.minReconnectDelay = pause / 2
        options.maxReconnectDelay = pause
        options.connectTimeout = connectTimeout
        return HubClient(credentials: credentials, device: HubDeviceInfo(kind: "iphone"), transport: transport, options: options)
    }

    @Test func looksForTheHubAfterSeveralFailures() async throws {
        let transport = FakeHubTransport()
        let client = pinned(transport)
        var asked = 0, saved: [HubCredentials] = []
        client.locate = { credentials in
            asked += 1
            #expect(credentials.hubId == "h1")
            return URL(string: "https://192.168.1.9:7843")
        }
        client.onAddressChanged = { saved.append($0) }
        client.start()
        for n in 1...3 {
            #expect(await eventually { transport.sockets.count == n })
            #expect(asked == 0)
            transport.sockets[n - 1].hubCloses(code: nil, reason: "unreachable")
        }
        #expect(await eventually { transport.sockets.count == 4 })
        #expect(asked == 1)
        #expect(transport.urls.map { $0.host ?? "" } == ["192.168.1.5", "192.168.1.5", "192.168.1.5", "192.168.1.9"])
        #expect(saved.map(\.foundURL) == [URL(string: "https://192.168.1.9:7843")])
        // The address it was paired with stays.
        #expect(client.credentials.hubURL.host == "192.168.1.5")
        transport.sockets[3].open()
        transport.sockets[3].hubSends(welcomeText())
        #expect(await eventually { client.connectionState == .connected })
        #expect(client.address.host == "192.168.1.9")
        client.stop()
    }

    @Test func keepsTheAwayAddressAndTriesItWhenHomeDoesNotAnswer() async throws {
        let transport = FakeHubTransport()
        let client = pinned(transport)
        var saved: [HubCredentials] = []
        client.locate = { _ in nil }
        client.onAddressChanged = { saved.append($0) }
        client.start()
        #expect(await eventually { transport.sockets.count == 1 })
        transport.sockets[0].open()
        transport.sockets[0].hubSends(welcomeText(away: "https://100.101.102.103:7843"))
        #expect(await eventually { client.connectionState == .connected })
        #expect(saved.map(\.awayURL) == [URL(string: "https://100.101.102.103:7843")])
        // Away from home: the home address doesn't answer any more, the away one is next.
        transport.sockets[0].hubCloses(code: nil, reason: "gone")
        #expect(await eventually { transport.sockets.count == 2 })
        transport.sockets[1].hubCloses(code: nil, reason: "unreachable")
        #expect(await eventually { transport.sockets.count == 3 })
        #expect(transport.urls.map { $0.host ?? "" } == ["192.168.1.5", "192.168.1.5", "100.101.102.103"])
        client.stop()
    }

    /// Songless opened for a moment at a time: what failed before still counts.
    @Test func looksForTheHubAcrossShortVisits() async throws {
        let transport = FakeHubTransport()
        let client = pinned(transport)
        var asked = 0
        client.locate = { _ in asked += 1; return nil }
        client.start()
        for n in 1...2 {
            #expect(await eventually { transport.sockets.count == n })
            transport.sockets[n - 1].hubCloses(code: nil)
        }
        #expect(await eventually { transport.sockets.count == 3 })
        client.suspend()
        #expect(asked == 0)
        client.start()
        #expect(await eventually { transport.sockets.count == 4 })
        transport.sockets[3].hubCloses(code: nil)
        #expect(await eventually { asked == 1 })
        client.stop()
    }

    @Test func anAddressThatDoesNotAnswerIsEnoughToLookForTheHub() async throws {
        let transport = FakeHubTransport()
        let client = pinned(transport, connectTimeout: 0.05)
        var asked = 0
        client.locate = { _ in asked += 1; return URL(string: "https://192.168.1.9:7843") }
        client.start()
        #expect(await eventually { transport.sockets.count == 2 })
        #expect(asked == 1)
        #expect(transport.urls.map { $0.host ?? "" } == ["192.168.1.5", "192.168.1.9"])
        client.stop()
    }

    @Test func aHubFoundAfterDisconnectIsNotKept() async throws {
        let transport = FakeHubTransport()
        let client = pinned(transport, connectTimeout: 0.05)
        var asked = 0, answer = false, saved = 0
        client.locate = { _ in
            asked += 1
            while !answer { await Task.yield() }
            return URL(string: "https://192.168.1.9:7843")
        }
        client.onAddressChanged = { _ in saved += 1 }
        client.start()
        #expect(await eventually { asked == 1 })
        client.stop()
        answer = true
        try await Task.sleep(nanoseconds: 50_000_000)
        #expect(saved == 0)
        #expect(client.credentials.foundURL == nil)
        #expect(transport.sockets.count == 1)
    }

    @Test func backOnANetworkWhileLookingSkipsThePause() async throws {
        let transport = FakeHubTransport()
        let client = pinned(transport, connectTimeout: 0.05, pause: 60)
        var asked = 0, answer = false
        client.locate = { _ in
            asked += 1
            while !answer { await Task.yield() }
            return nil
        }
        client.start()
        #expect(await eventually { asked == 1 })
        client.reconnectNow()
        answer = true
        #expect(await eventually { transport.sockets.count == 2 })
        client.stop()
    }

    @Test func bothAddressesTakeTurns() async throws {
        let transport = FakeHubTransport()
        let client = pinned(transport, found: URL(string: "https://192.168.1.9:7843"))
        client.start()
        for n in 1...4 {
            #expect(await eventually { transport.sockets.count == n })
            transport.sockets[n - 1].hubCloses(code: nil)
        }
        #expect(transport.urls.prefix(4).map { $0.host ?? "" } == ["192.168.1.9", "192.168.1.5", "192.168.1.9", "192.168.1.5"])
        client.stop()
    }

    @Test func aHubWithoutAPinnedKeyIsNotLookedFor() async throws {
        let transport = FakeHubTransport()
        let client = client(transport)
        var asked = 0
        client.locate = { _ in asked += 1; return nil }
        client.start()
        for n in 1...5 {
            #expect(await eventually { transport.sockets.count == n })
            transport.sockets[n - 1].hubCloses(code: nil)
        }
        #expect(await eventually { transport.sockets.count == 6 })
        #expect(asked == 0)
        client.stop()
    }

    @Test func onlyTheHubWithTheSameIdAndKeyCounts() async throws {
        let credentials = HubCredentials(hubURL: URL(string: "https://192.168.1.5:7843")!, deviceId: "me", token: "t", fingerprint: "pin",
                                         hubId: "h1", hubName: "Test Hub")
        func hub(_ id: String, _ url: String) -> DiscoveredHub { DiscoveredHub(id: id, name: id, url: URL(string: url), tls: true, fingerprintHint: nil) }
        let info = try JSONDecoder().decode(HubInfoResponse.self, from: Data(#"{"id":"h1","name":"Test Hub","version":"1","protocols":[1],"tls":true}"#.utf8))
        let answer: @Sendable (URL, String) async throws -> HubInfoResponse = { url, pin in
            // Somebody else announces the id; their key isn't the pinned one.
            guard pin == "pin", url.host != "192.168.1.66" else { throw HubError(HubErrorCode.pinMismatch) }
            return info
        }
        let found = await HubLocator.verified([hub("h2", "https://192.168.1.7:7843"), hub("h1", "https://192.168.1.66:7843"),
                                               hub("h1", "http://192.168.1.8:7843"), hub("h1", "https://192.168.1.9:7843")],
                                              for: credentials, info: answer)
        #expect(found?.host == "192.168.1.9")
        #expect(await HubLocator.verified([hub("h2", "https://192.168.1.7:7843")], for: credentials, info: answer) == nil)
    }

    @Test func commandsRunThroughTheHandlerAndAnswerOnce() async throws {
        let transport = FakeHubTransport()
        let (client, socket) = try await connected(transport)
        var seen: [HubCommand] = []
        client.commandHandler = { incoming in
            seen.append(incoming.command)
            return incoming.command.kind == "seek" ? .success : .failure(HubCommandFailure.providerUnavailable, "Spotify isn't signed in")
        }
        socket.hubSends(#"{"type":"command","data":{"commandId":"c1","from":"pc","command":{"kind":"seek","positionMs":60000},"expiresAt":1}}"#)
        socket.hubSends(#"{"type":"command","data":{"commandId":"c2","from":"pc","command":{"kind":"playTrack","track":{"id":"x","provider":"spotify","title":"T"}},"expiresAt":1}}"#)
        #expect(await eventually { socket.sent(HubMessageType.commandResult).count == 2 })
        let results = socket.sent(HubMessageType.commandResult).compactMap { $0.data(as: HubCommandResult.self) }
        #expect(results.first { $0.commandId == "c1" }?.ok == true)
        let failed = try #require(results.first { $0.commandId == "c2" })
        #expect(!failed.ok)
        #expect(failed.reason == "providerUnavailable")
        #expect(seen.map(\.kind) == ["seek", "playTrack"])
        client.stop()
    }

    @Test func requestsWaitForTheirReply() async throws {
        let transport = FakeHubTransport()
        let (client, socket) = try await connected(transport)
        async let ack = client.send(.pause, to: "pc", commandId: "k1")
        #expect(await eventually { socket.sent(HubMessageType.commandSend).count == 1 })
        let request = try #require(socket.sent(HubMessageType.commandSend).first)
        #expect(socket.sent.last?.contains("\"commandId\":\"k1\"") == true)
        socket.hubSends(#"{"type":"ok","re":"\#(request.id!)","data":{"commandId":"c_9"}}"#)
        #expect(try await ack == "c_9")

        async let transfer = client.transfer(from: "me", to: "pc")
        #expect(await eventually { socket.sent(HubMessageType.transfer).count == 1 })
        let t = try #require(socket.sent(HubMessageType.transfer).first)
        socket.hubSends(#"{"type":"error","re":"\#(t.id!)","data":{"code":"targetOffline","message":"Desktop is offline"}}"#)
        do {
            _ = try await transfer
            Issue.record("expected targetOffline")
        } catch let error as HubError {
            #expect(error.code == HubErrorCode.targetOffline)
        }

        // Not connected: fails at once.
        client.suspend()
        await #expect(throws: HubError.disconnected) { try await client.rename("me", to: "x") }
        client.stop()
    }

    @Test func requestsTimeOut() async throws {
        let transport = FakeHubTransport()
        let (client, _) = try await connected(transport)
        do {
            _ = try await client.createPairingCode()
            Issue.record("expected a timeout")
        } catch let error as HubError {
            #expect(error.code == HubErrorCode.timeout)
        }
        client.stop()
    }

    @Test func liveUpdatesChangeThePicture() async throws {
        let transport = FakeHubTransport()
        let (client, socket) = try await connected(transport)
        var changes: [String] = []
        client.onStateChanged = { id, state in changes.append("\(id):\(state?.track?.title ?? "nil")") }
        socket.hubSends(#"{"type":"device.updated","data":{"device":{"id":"lap","name":"Laptop","kind":"pc","online":true,"lastSeenAt":5,"pairedAt":9}}}"#)
        socket.hubSends(#"{"type":"state.changed","data":{"deviceId":"lap","state":{"track":{"id":"y","provider":"youtubeMusic","title":"Y"},"positionMs":0,"isPlaying":true}}}"#)
        socket.hubSends(#"{"type":"active.changed","data":{"deviceId":"lap"}}"#)
        socket.hubSends(#"{"type":"something.new","data":{"x":1}}"#)
        #expect(await eventually { client.activeDeviceId == "lap" })
        #expect(client.devices.map(\.id) == ["me", "pc", "lap"])
        #expect(client.states["lap"]?.track?.title == "Y")
        socket.hubSends(#"{"type":"state.changed","data":{"deviceId":"lap","state":null}}"#)
        socket.hubSends(#"{"type":"device.removed","data":{"deviceId":"lap"}}"#)
        #expect(await eventually { client.devices.count == 2 })
        #expect(client.states["lap"] == nil)
        #expect(client.activeDeviceId == nil)
        #expect(changes == ["lap:Y", "lap:nil"])
        client.stop()
    }

    @Test func revokedStopsForGood() async throws {
        let transport = FakeHubTransport()
        let (client, socket) = try await connected(transport)
        var revoked: String?
        client.onRevoked = { revoked = $0 }
        socket.hubSends(#"{"type":"revoked","data":{"reason":"removed"}}"#)
        socket.hubCloses(code: 4403, reason: "removed")
        #expect(await eventually { client.connectionState == .stopped })
        #expect(client.stopCode == 4403)
        #expect(revoked == "removed")
        try? await Task.sleep(nanoseconds: 100_000_000)
        #expect(transport.sockets.count == 1)
        client.start()
        #expect(transport.sockets.count == 1)
    }

    @Test func replacedStopsWithoutForgetting() async throws {
        let transport = FakeHubTransport()
        let (client, socket) = try await connected(transport)
        var revoked = false
        client.onRevoked = { _ in revoked = true }
        socket.hubCloses(code: 4409)
        #expect(await eventually { client.connectionState == .stopped })
        #expect(!revoked)
    }

    @Test func noWelcomeMeansReconnect() async throws {
        let transport = FakeHubTransport()
        var options = HubClient.Options()
        options.connectTimeout = 0.1
        options.minReconnectDelay = 0.01
        options.maxReconnectDelay = 0.02
        let client = HubClient(credentials: credentials, device: HubDeviceInfo(), transport: transport, options: options)
        client.start()
        #expect(await eventually { transport.sockets.count == 1 })
        transport.sockets[0].open()
        #expect(await eventually { transport.sockets.count >= 2 })
        #expect(transport.sockets[0].closedWith == HubCloseCode.goingAway)
        client.stop()
    }

    @Test func suspendLetsGoAndStartComesBack() async throws {
        let transport = FakeHubTransport()
        let (client, socket) = try await connected(transport)
        client.suspend()
        #expect(client.connectionState == .disconnected)
        #expect(socket.closedWith == HubCloseCode.normal)
        try? await Task.sleep(nanoseconds: 100_000_000)
        #expect(transport.sockets.count == 1)
        client.start()
        #expect(await eventually { transport.sockets.count == 2 })
        transport.sockets[1].open()
        transport.sockets[1].hubSends(welcomeText())
        #expect(await eventually { client.connectionState == .connected })
        client.stop()
        #expect(client.connectionState == .stopped)
    }

    @Test func startPositionMovesOnWhilePlaying() async throws {
        let transport = FakeHubTransport()
        let (client, _) = try await connected(transport)
        let now = client.hubNow()
        let track = HubTrack(id: "t", provider: "spotify", title: "T", durationMs: 100_000)
        let moving = HubCommand(kind: HubCommandKind.playTrack, positionMs: 10_000, positionAt: now - 3000, track: track)
        #expect(abs(client.startPositionMs(moving) - 13_000) < 500)
        var fast = moving
        fast.rate = 2
        #expect(abs(client.startPositionMs(fast) - 16_000) < 1000)
        var cued = moving
        cued.play = false
        #expect(client.startPositionMs(cued) == 10_000)
        let past = HubCommand(kind: HubCommandKind.playTrack, positionMs: 99_000, positionAt: now - 10_000, track: track)
        #expect(client.startPositionMs(past) == 100_000)
        client.stop()
    }

    @Test func backoffGrowsAndStaysBounded() {
        let client = HubClient(credentials: credentials, device: HubDeviceInfo(), transport: FakeHubTransport())
        #expect((0.25...0.5).contains(client.backoff(0)))
        #expect((0.5...1).contains(client.backoff(1)))
        #expect((15...30).contains(client.backoff(20)))
    }
}
