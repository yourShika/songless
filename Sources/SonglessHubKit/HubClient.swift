import Foundation
import Observation

/// A device's connection to its hub (sections 5 to 11): one WebSocket kept open with reconnects and backoff, hello and
/// welcome, heartbeats and the hub clock, the hub's picture (devices, their playback, the active device), this device's
/// state published again after every welcome, commands from other devices run through `commandHandler`, and requests
/// (commands, transfers, rename, remove, pairing codes) that wait for their reply.
///
/// Everything runs on the main actor; the socket itself is the transport's.
@MainActor
@Observable
public final class HubClient {
    public enum ConnectionState: Sendable, Equatable {
        /// Not connected; a reconnect is scheduled, or the client is suspended (`suspend()`), or not started.
        case disconnected
        case connecting
        /// Welcomed: the snapshot is loaded and messages flow.
        case connected
        /// Stopped for good: `stop()`, or the hub refused this device (`stopCode`).
        case stopped
    }

    public struct Options: Sendable {
        public var minReconnectDelay: TimeInterval = 0.5
        public var maxReconnectDelay: TimeInterval = 30
        /// From opening the socket to the welcome.
        public var connectTimeout: TimeInterval = 10
        public var requestTimeout: TimeInterval = 30
        /// Commands and transfers wait for the target device; the hub gives up after 20 s per step.
        public var transferTimeout: TimeInterval = 60
        /// A connection that stayed up this long resets the backoff.
        public var stableAfter: TimeInterval = 30
        /// Failed connections in a row before the hub is looked for on the local network (`locate`), and again after
        /// this many more. Sooner when an address didn't answer at all within `connectTimeout`: after the first one.
        public var locateAfter = 3
        public var locateEvery = 5
        /// While the hub's internet address is known, how long the others may take to connect: away from home nobody answers
        /// there, and the internet address shouldn't wait for that.
        var nearConnectTimeout: TimeInterval = 3
        /// Through the internet address: the first look for the hub at home, and the ones after it (`lookForHome`).
        var homeLookAfter: TimeInterval = 10
        var homeLookEvery: TimeInterval = 300
        /// Tests: how many times faster than real the line and the heartbeat run, for `LinePace`.
        var paceSpeed = 1.0
        /// Asks a hub for its info, without a token; nil when it doesn't answer in time.
        var askInfo: @Sendable (URL, String?) async -> HubInfoResponse? = { await HubSignIn.info($0, pin: $1, limit: 2) }
        public init() {}
    }

    /// The addresses change with every welcome that says something new, and when the hub was found somewhere else
    /// (`onAddressChanged`).
    public private(set) var credentials: HubCredentials
    /// The address the last connection used (or the next one will).
    public private(set) var address: URL
    public var deviceId: String { credentials.deviceId }

    public private(set) var connectionState: ConnectionState = .disconnected
    /// Why the client stopped for good: 4401 (unknown token), 4403 (removed), 4409 (replaced), 4426 (protocol).
    public private(set) var stopCode: Int?
    public private(set) var stopReason: String?
    /// The hub, from the last welcome.
    public private(set) var hub: HubInfo?
    /// Every paired device, this one included, in pairing order.
    public private(set) var devices: [HubDeviceView] = []
    /// Published playback per device, this one excluded (the app knows its own).
    public private(set) var states: [String: HubPlaybackState] = [:]
    /// Where playback "is" (section 9). May be this device.
    public private(set) var activeDeviceId: String?
    /// This connection only syncs the shared records (`HubAccess.library` in the last welcome): the hub shows no other device
    /// online, takes no playback and passes nothing on. False before the first welcome.
    public private(set) var isLibraryOnly = false
    /// The last welcome came through the hub's internet port, also when it allows more than syncing.
    public private(set) var isFromInternet = false
    /// Moves when the hub clock estimate changes, so views showing live positions refresh.
    public private(set) var clockRevision = 0

    /// Sent in every hello: kind, model, app version.
    @ObservationIgnored public var device: HubDeviceInfo
    /// Runs commands from other devices. Without one they fail with `unsupported`.
    @ObservationIgnored public var commandHandler: (@MainActor (HubIncomingCommand) async -> HubCommandResult)?
    /// This device was removed or its token is unknown: forget the credentials, pair again.
    @ObservationIgnored public var onRevoked: (@MainActor (String) -> Void)?
    /// After every welcome (the snapshot is in place and the own state went out again).
    @ObservationIgnored public var onWelcome: (@MainActor (HubWelcome) -> Void)?
    /// Another device's playback changed (nil: it has nothing loaded any more).
    @ObservationIgnored public var onStateChanged: (@MainActor (String, HubPlaybackState?) -> Void)?
    /// Another device came or went, or another one plays now.
    @ObservationIgnored public var onDevicesChanged: (@MainActor () -> Void)?
    /// Transport failures and hub errors without a request, for logs.
    @ObservationIgnored public var onDiagnostic: (@MainActor (String) -> Void)?
    /// Looks for the hub with these credentials' id on the local network and returns its address, checked against the
    /// pinned key (`HubLocator.find`). Asked after several failed connections, only for a hub with a pinned key: anyone
    /// can announce any hub id, and the token must not go to a stranger.
    @ObservationIgnored public var locate: (@MainActor (HubCredentials) async -> URL?)?
    /// The hub's addresses changed: save the credentials.
    @ObservationIgnored public var onAddressChanged: (@MainActor (HubCredentials) -> Void)?
    /// Another device changed shared records (section 7a).
    @ObservationIgnored public var onLibraryChanged: (@MainActor (HubLibraryChanged) -> Void)?
    /// Whether the connected hub keeps shared records.
    public private(set) var hasLibrary = false
    /// What the connected hub can do beyond the core (`HubFeature`).
    public private(set) var features: Set<String> = []
    /// The party of this device on the hub (section 7b, HubParty.swift).
    @ObservationIgnored public var onParty: (@MainActor (HubPartyEvent) -> Void)?
    /// Who plays in sync now (section 7c, HubSync.swift); nil: nobody.
    public internal(set) var sync: HubSyncState?
    @ObservationIgnored public var onSync: (@MainActor (HubSyncState?) -> Void)?
    /// Gives a part of a downloaded song to another device (section 7d). Without one the asking device gets `off`.
    @ObservationIgnored public var songHandler: (@MainActor (SongAsked) async -> SongPart)?
    /// Whether the connected hub passes song files on.
    public var hasSongFiles: Bool { features.contains(HubFeature.songFiles) }

    @ObservationIgnored private let transport: any HubTransport
    @ObservationIgnored private let options: Options
    @ObservationIgnored private var clockOffsetMs: Int64 = 0
    @ObservationIgnored private var bestRttMs: Int64 = .max
    @ObservationIgnored private var ownState: HubPlaybackState?
    @ObservationIgnored private var ownStateCleared = false
    @ObservationIgnored private var pending: [String: CheckedContinuation<HubEnvelope, any Error>] = [:]
    @ObservationIgnored private var nextRequestID = 0
    @ObservationIgnored private var pace = LinePace()
    /// The pages and puts on their way, by request: the bytes of the message and of its reply, and how many that may have when
    /// the hub doesn't say so itself (`coming`).
    @ObservationIgnored private var library: [String: (sent: Int, received: Int, due: Int)] = [:]
    /// The bytes of the message that comes in now, as the hub told (`library.coming`).
    @ObservationIgnored private var coming = 0
    /// When something last came in (`uptime`).
    @ObservationIgnored private var movedAt: TimeInterval = 0
    /// The last ping that was answered, as the number of its request: they go out in that order.
    @ObservationIgnored private var answeredPing = 0
    /// How long the line may be quiet while an answer is due: two heartbeats.
    @ObservationIgnored private var quiet: TimeInterval = 30
    /// Connections in a row whose welcome didn't come in time.
    @ObservationIgnored private var lateWelcomes = 0
    @ObservationIgnored private var socket: (any HubSocket)?
    /// Counts connections, so work from an old one (a command's result, a heartbeat) doesn't touch a newer one.
    @ObservationIgnored private var connection = 0
    /// The last connection whose socket opened (to tell an unreachable hub from a silent one).
    @ObservationIgnored private var openedConnection = 0
    /// The last connection that was welcomed.
    @ObservationIgnored private var welcomedConnection = 0
    @ObservationIgnored private var loop: Task<Void, Never>?
    @ObservationIgnored private var heartbeat: Task<Void, Never>?
    @ObservationIgnored private var nap: Task<Void, Never>?
    @ObservationIgnored private var suspended = false
    /// Failed connections since the last welcome, also across `suspend()`: an app that is only opened for a moment at a
    /// time still gets to look for its hub.
    @ObservationIgnored private var failures = 0
    /// `failures` when the hub was last looked for, since `start()` or `reconnectNow()`.
    @ObservationIgnored private var lookedAt: Int?
    /// The last connection that got no answer in time.
    @ObservationIgnored private var silentConnection = 0
    @ObservationIgnored private var locating = false
    /// `reconnectNow()` came while the hub was looked for: no pause after it.
    @ObservationIgnored private var skipPause = false
    @ObservationIgnored private var checking = false
    /// Failed connections since the hub's addresses were last tried from the start.
    @ObservationIgnored private var tried = 0
    @ObservationIgnored private var homeward: Task<Void, Never>?
    /// Where the hub answered at home; the connection loop goes there next.
    @ObservationIgnored private var home: URL?
    /// The last way home answered, but the connection there may not have worked: no hurry with the next look.
    @ObservationIgnored private var wentHome = false
    @ObservationIgnored private var looking = false
    @ObservationIgnored private var lookAgain = false

    public init(credentials: HubCredentials, device: HubDeviceInfo, transport: any HubTransport = URLSessionHubTransport(),
                options: Options = Options()) {
        self.credentials = credentials
        address = credentials.addresses[0]
        self.device = device
        self.transport = transport
        self.options = options
    }

    // MARK: Clock

    /// The hub's clock (Unix ms), estimated from the welcome and heartbeat round trips.
    public func hubNow() -> Int64 { Self.localNow() + clockOffsetMs }

    static func localNow() -> Int64 { Int64((Date().timeIntervalSince1970 * 1000).rounded()) }

    /// Live position of a published state on the hub's clock.
    public func livePositionMs(_ state: HubPlaybackState) -> Int64 { state.livePositionMs(at: hubNow()) }

    /// Where a `playTrack` should start once this device is ready: its position moved on by the time since the hub sent
    /// it, at the song's tempo (only when it says to play), clamped to the duration.
    public func startPositionMs(_ command: HubCommand) -> Int64 {
        var position = command.positionMs ?? 0
        if command.play != false, let at = command.positionAt { position += HubPlaybackState.moved(hubNow() - at, rate: command.rate) }
        if let duration = command.track?.durationMs, duration > 0 { position = min(position, duration) }
        return max(0, position)
    }

    // MARK: Devices

    public var me: HubDeviceView? { devices.first { $0.id == deviceId } }
    public var otherDevices: [HubDeviceView] { devices.filter { $0.id != deviceId } }
    public func device(_ id: String) -> HubDeviceView? { devices.first { $0.id == id } }

    /// The hub is reached over the own network, Tailscale included: what is too much for somebody else's line may go. Says
    /// nothing about encryption; song files ask for https besides.
    public var isOwnNetwork: Bool { credentials.isOwnNetwork(address, internet: isFromInternet) }

    // MARK: Running

    /// Connects and keeps the connection (reconnecting with backoff) until `stop()`, `suspend()` or a terminal close.
    public func start() {
        guard connectionState != .stopped else { return }
        suspended = false
        guard loop == nil else { return wake() }
        lookedAt = nil
        locating = false
        skipPause = false
        tried = 0
        loop = Task { [weak self] in await self?.run() }
    }

    /// Lets the connection go (iOS: the app is going to be suspended without playing). `start()` comes back.
    public func suspend() {
        guard connectionState != .stopped else { return }
        suspended = true
        loop?.cancel()
        loop = nil
        nap?.cancel()
        socket?.close(code: HubCloseCode.normal)
        socket = nil
        connection += 1
        heartbeat?.cancel()
        homeward?.cancel()
        home = nil
        failPending(.disconnected)
        connectionState = .disconnected
    }

    /// Reconnects at once if a reconnect is waiting (foreground, a new network path).
    public func reconnectNow() {
        guard connectionState != .stopped, !suspended else { return }
        if loop == nil { start() } else {
            // Perhaps on another network now.
            lookedAt = nil
            tried = 0
            wake()
        }
    }

    /// The app is back on screen, or on another network: a connection that looks up may be long dead, and the heartbeat
    /// only tells after most of a minute. Asks the hub, and connects anew when it doesn't answer within `answer` seconds.
    public func checkNow(answer: TimeInterval = 3) {
        reconnectNow()
        guard connectionState == .connected, !checking, let socket else { return }
        checking = true
        let current = connection
        Task { [weak self] in
            defer { self?.checking = false }
            do {
                // On a line known to be slow, the answer waits behind a page or a put that is on its way.
                let busy = self.map { $0.pace.isSlow && $0.isLibraryBusy } ?? false
                _ = try await self?.ping(quiet: busy ? nil : answer)
            } catch {
                guard let self, self.connection == current, !self.suspended, self.connectionState == .connected else { return }
                self.diagnostic("no answer from the hub; reconnecting")
                self.skipPause = true
                socket.close(code: HubCloseCode.goingAway)
            }
        }
    }

    /// While connected through the internet address: looks whether the hub answers at home (or over Tailscale) again, and
    /// connects there if so. Call it when the network changed and when the app comes to the front; the client does it by
    /// itself 10 s after such a connection and every 5 minutes. Does nothing in any other state.
    public func lookForHome() {
        guard connectionState == .connected, isThroughInternet else { return }
        // The network may have changed since the running look asked.
        lookAgain = looking
        guard !looking else { return }
        looking = true
        Task { [weak self] in
            var again = true
            while again {
                await self?.lookOnce()
                guard let self else { return }
                again = self.lookAgain
                self.lookAgain = false
                self.looking = again
            }
        }
    }

    /// The address counts too: a hub behind a proxy of its owner's doesn't know the way in.
    private var isThroughInternet: Bool { isFromInternet || credentials.isInternet(address) }

    private func lookOnce() async {
        guard connectionState == .connected, isThroughInternet, let socket, !credentials.hubId.isEmpty else { return }
        let current = connection, hub = credentials.hubId, ask = options.askInfo
        // All at once, so one that doesn't answer costs no time; the first in order wins.
        let asked = credentials.addresses.filter { !credentials.isInternet($0) && !HubAddress.same($0, address) }.map { url in
            (url: url, answer: Task { [pin = credentials.pin(for: url)] in await ask(url, pin) })
        }
        defer { for one in asked { one.answer.cancel() } }
        for one in asked where await one.answer.value?.id == hub {
            guard connection == current, connectionState == .connected, !suspended else { return }
            home = one.url
            diagnostic("the hub answers at \(one.url.host ?? "?") again; connecting there")
            socket.close(code: HubCloseCode.goingAway)
            return
        }
    }

    /// No network event follows when the hub restarted or the Wi-Fi was gone for a moment, and then the internet address may
    /// answer first: so the client looks by itself.
    private func homeLoop(connection current: Int) async {
        var wait = wentHome ? options.homeLookEvery : options.homeLookAfter
        wentHome = false
        while true {
            try? await Task.sleep(nanoseconds: UInt64(wait * 1_000_000_000))
            guard !Task.isCancelled, connection == current else { return }
            lookForHome()
            wait = options.homeLookEvery
        }
    }

    /// Stops for good.
    public func stop() {
        suspend()
        connectionState = .stopped
    }

    private func wake() {
        if locating { skipPause = true }
        nap?.cancel()
    }

    /// Whether it is time to look for the hub on the local network, after a connection that failed.
    private var shouldLocate: Bool {
        if let lookedAt { return failures - lookedAt >= options.locateEvery }
        // An address that doesn't answer: the others first, when there are more. With an internet address known they always
        // come first: away from home it is the last one that answers.
        let addresses = credentials.addresses.count
        return failures >= max(options.locateAfter, credentials.internetURL == nil ? 0 : addresses)
            || (silentConnection == connection && failures >= addresses)
    }

    private func run() async {
        var attempt = 0
        while !Task.isCancelled, !suspended {
            connectionState = .connecting
            let started = Date()
            let (code, reason) = await runConnection()
            // A suspend or stop already failed what waited, and a newer connection may be running.
            guard !Task.isCancelled, !suspended else { return }
            failPending(.disconnected)
            if let code, HubCloseCode.isTerminal(code) {
                stopCode = code
                stopReason = reason
                connectionState = .stopped
                loop = nil
                diagnostic("the hub closed the connection for good: \(code) \(reason ?? "")")
                if code == HubCloseCode.unauthorized || code == HubCloseCode.revoked { onRevoked?(reason ?? "removed") }
                return
            }
            connectionState = .disconnected
            if let home {
                self.home = nil
                wentHome = true
                address = home
                (failures, tried) = (0, 0)
                continue
            }
            if welcomedConnection != connection {
                failures += 1
                tried += 1
                nextAddress()
                // With an internet address known every address gets its turn first, without a pause.
                if credentials.internetURL != nil, tried < credentials.addresses.count { continue }
                if shouldLocate {
                    lookedAt = failures
                    locating = true
                    let found = await findHub()
                    // A newer connection loop may be looking by now.
                    guard !Task.isCancelled, !suspended else { return }
                    locating = false
                    if found {
                        skipPause = false
                        continue
                    }
                }
            }
            if Date().timeIntervalSince(started) > options.stableAfter { attempt = 0 }
            let delay = code == HubCloseCode.presenceTimeout && attempt == 0 ? 0 : backoff(attempt)
            attempt += 1
            if skipPause {
                skipPause = false
                continue
            }
            diagnostic("disconnected (\(code.map(String.init) ?? "-") \(reason ?? "")); reconnecting in \(String(format: "%.1f", delay)) s")
            let sleeper = Task { _ = try? await Task.sleep(nanoseconds: UInt64(delay * 1_000_000_000)) }
            nap = sleeper
            await sleeper.value
            nap = nil
        }
    }

    /// The hub didn't answer: its addresses take turns (at home it answers at its local address, away from home only
    /// through Tailscale or the internet).
    private func nextAddress() {
        let all = credentials.addresses
        address = all[((all.firstIndex { HubAddress.same($0, address) } ?? -1) + 1) % all.count]
    }

    /// Keeps where the hub said it answers.
    private func keepAddresses(_ welcome: HubWelcome) {
        let before = credentials, now = before.applying(welcome, from: address)
        guard now != before else { return }
        credentials = now
        if now.awayURL != before.awayURL {
            diagnostic(now.awayURL.map { "away from home the hub is at \($0.host ?? "?")" } ?? "the hub has no address away from home")
        }
        if now.internetURL != before.internetURL {
            diagnostic(now.internetURL.map { "on the internet the hub is at \($0.host ?? "?")" } ?? "the hub has no address on the internet")
        }
        if now.hubURL != before.hubURL || now.foundURL != before.foundURL {
            diagnostic("at home the hub is at \((now.foundURL ?? now.hubURL).host ?? "?")")
        }
        onAddressChanged?(now)
    }

    /// Looks for the hub on the local network. True when it answers at another address than the last one tried.
    private func findHub() async -> Bool {
        guard let locate, credentials.fingerprint != nil, let url = await locate(credentials), HubAddress.isAllowed(url),
              // Disconnected or suspended meanwhile: the pairing may be forgotten.
              !Task.isCancelled, !suspended else { return false }
        let found = HubAddress.same(url, credentials.hubURL) ? nil : url
        if credentials.foundURL != found {
            credentials.foundURL = found
            diagnostic("the hub is at \(url.host ?? "?") now")
            onAddressChanged?(credentials)
        }
        address = url
        return true
    }

    /// 0.5 s doubling to 30 s, times a random 0.5–1.0.
    func backoff(_ attempt: Int) -> TimeInterval {
        let base = min(options.maxReconnectDelay, options.minReconnectDelay * pow(2, Double(min(attempt, 16))))
        return base * Double.random(in: 0.5...1.0)
    }

    /// One connection, from opening to close. Returns the close code and reason.
    private func runConnection() async -> (Int?, String?) {
        guard let url = HubAddress.webSocketURL(for: address), HubAddress.isAllowed(address) else {
            return (HubCloseCode.unsupportedProtocol, "the hub's address isn't allowed")
        }
        connection += 1
        let current = connection
        let (socket, events) = transport.connect(to: url, pin: credentials.pin(for: address))
        self.socket = socket
        var welcomed = false
        let near = credentials.internetURL != nil && !credentials.isInternet(address)
        let opens = near ? min(options.nearConnectTimeout, options.connectTimeout) : options.connectTimeout
        // The welcome may be long and the line slow: after one that didn't come in time the next gets longer.
        let welcomes = options.connectTimeout * pow(2, Double(min(lateWelcomes, 3)))
        let started = Self.uptime
        let watchdog = Task { [weak self] in
            try? await Task.sleep(nanoseconds: UInt64(opens * 1_000_000_000))
            // Connected in time: the welcome has the rest.
            if !Task.isCancelled, self?.openedConnection == current, opens < welcomes {
                try? await Task.sleep(nanoseconds: UInt64((welcomes - opens) * 1_000_000_000))
            }
            guard !Task.isCancelled, let self, self.connection == current, self.connectionState != .connected else { return }
            if self.openedConnection != current { self.silentConnection = current } else { self.lateWelcomes += 1 }
            // Not even connected: the hub is off or out of reach (another network). Connected: it didn't answer.
            self.diagnostic(self.openedConnection == current
                ? "connected, but no welcome in time"
                : "hub not reachable at \(url.host ?? "?") (no connection within \(Int(opens)) s)")
            socket.close(code: HubCloseCode.goingAway)
        }
        defer {
            watchdog.cancel()
            if connection == current {
                heartbeat?.cancel()
                heartbeat = nil
                homeward?.cancel()
                homeward = nil
                self.socket = nil
            }
        }
        var result: (Int?, String?) = (nil, "connection ended")
        events: for await event in events {
            switch event {
            case .opened:
                openedConnection = current
                send(helloText(), on: socket)
            case .message(let text):
                if connection == current { movedAt = Self.uptime }
                guard let envelope = try? HubEnvelope.parse(text) else {
                    diagnostic("unreadable message from the hub")
                    continue
                }
                if !welcomed, envelope.type == HubMessageType.welcome, let welcome = envelope.data(as: HubWelcome.self) {
                    if credentials.isForeign(welcome, from: address) {
                        diagnostic("another hub answers at \(address.host ?? "?"); nothing was taken from it or sent to it")
                        socket.close(code: HubCloseCode.goingAway)
                        result = (nil, "another hub")
                        break events
                    }
                    welcomed = true
                    welcomedConnection = current
                    if Self.uptime - started <= options.connectTimeout { lateWelcomes = 0 }
                    watchdog.cancel()
                    takeWelcome(welcome, socket: socket)
                } else if !welcomed, envelope.type == HubMessageType.error, envelope.re == "hello" {
                    let error = envelope.data(as: ErrorData.self)
                    diagnostic("the hub refused the hello: \(error?.code ?? "?") \(error?.message ?? "")")
                } else if welcomed {
                    // Before its welcome nobody knows whose hub it is.
                    dispatch(envelope, bytes: text.utf8.count, connection: current)
                }
            case .closed(let code, let reason):
                result = (code, reason)
            }
        }
        if connection == current, connectionState == .connected { connectionState = .disconnected }
        return result
    }

    private func helloText() -> String {
        (try? HubEnvelope.encode(HubMessageType.hello, id: "hello",
                                 data: HelloData(token: credentials.token, protocol: HubProtocol.version, device: device))) ?? ""
    }

    private func send(_ text: String, on socket: (any HubSocket)? = nil) {
        guard !text.isEmpty, let socket = socket ?? self.socket else { return }
        socket.send(text)
    }

    private func takeWelcome(_ welcome: HubWelcome, socket: any HubSocket) {
        // First, so whoever hears of the welcome already sees whether this is the own network.
        keepAddresses(welcome)
        isFromInternet = welcome.internet == true
        isLibraryOnly = welcome.access == HubAccess.library
        clockOffsetMs = welcome.serverTime - Self.localNow()
        bestRttMs = .max
        clockRevision += 1
        coming = 0
        hub = welcome.hub
        devices = welcome.snapshot.devices.sorted { ($0.pairedAt, $0.id) < ($1.pairedAt, $1.id) }
        var states: [String: HubPlaybackState] = [:]
        for entry in welcome.snapshot.states where entry.deviceId != deviceId {
            if let state = entry.state { states[entry.deviceId] = state }
        }
        self.states = states
        activeDeviceId = welcome.snapshot.activeDeviceId
        hasLibrary = welcome.features?.contains(HubFeature.library) == true
        features = Set(welcome.features ?? [])
        // When somebody plays together, the hub says so next.
        sync = nil
        connectionState = .connected
        failures = 0
        tried = 0
        lookedAt = nil
        // After every welcome the client publishes its full state again (or clears it).
        if isLibraryOnly {
            // It would be thrown away; it waits for the next welcome that takes it.
        } else if var state = ownState {
            let now = hubNow()
            if state.positionAt != nil { state.positionMs = state.livePositionMs(at: now) }
            state.positionAt = now
            ownState = state
            send((try? HubEnvelope.encode(HubMessageType.statePublish, data: StatePublishData(state: state))) ?? "", on: socket)
        } else if ownStateCleared {
            send(HubEnvelope.encode(HubMessageType.stateClear), on: socket)
        }
        let interval = TimeInterval(max(1, welcome.heartbeatSeconds))
        let current = connection
        heartbeat?.cancel()
        heartbeat = Task { [weak self] in await self?.heartbeatLoop(interval: interval, connection: current, socket: socket) }
        homeward?.cancel()
        homeward = nil
        if isThroughInternet {
            homeward = Task { [weak self] in await self?.homeLoop(connection: current) }
        } else {
            wentHome = false
        }
        onWelcome?(welcome)
    }

    private func heartbeatLoop(interval: TimeInterval, connection current: Int, socket: any HubSocket) async {
        quiet = interval * 2
        while !Task.isCancelled {
            try? await Task.sleep(nanoseconds: UInt64(interval * 1_000_000_000))
            guard !Task.isCancelled, connection == current else { return }
            // Also while the answer before still waits behind a long message: the hub wants to hear of this device.
            Task { [weak self] in
                do {
                    _ = try await self?.ping(quiet: nil)
                } catch {
                    guard let self, self.connection == current, self.connectionState == .connected, !self.suspended else { return }
                    self.diagnostic("heartbeat unanswered; reconnecting")
                    socket.close(code: HubCloseCode.goingAway)
                }
            }
        }
    }

    private func dispatch(_ envelope: HubEnvelope, bytes: Int, connection current: Int) {
        // It is always the very next message, and none has more than 1 MiB.
        coming = envelope.type == HubMessageType.libraryComing ? min(max(0, envelope.data(as: LibraryComingData.self)?.bytes ?? 0), 1024 * 1024) : 0
        switch envelope.type {
        case HubMessageType.ok, HubMessageType.error:
            if let re = envelope.re {
                library[re]?.received = bytes
                guard let continuation = pending.removeValue(forKey: re) else { return }
                if envelope.type == HubMessageType.ok {
                    continuation.resume(returning: envelope)
                } else {
                    let data = envelope.data(as: ErrorData.self) ?? ErrorData(code: HubErrorCode.internal)
                    continuation.resume(throwing: HubError(data))
                }
            } else if envelope.type == HubMessageType.error {
                let data = envelope.data(as: ErrorData.self)
                diagnostic("hub error: \(data?.code ?? "?") \(data?.message ?? "")")
            }
        case HubMessageType.deviceUpdated:
            guard let device = envelope.data(as: DeviceUpdatedData.self)?.device else { return }
            if let i = devices.firstIndex(where: { $0.id == device.id }) { devices[i] = device } else {
                devices.append(device)
                devices.sort { ($0.pairedAt, $0.id) < ($1.pairedAt, $1.id) }
            }
            onDevicesChanged?()
        case HubMessageType.deviceRemoved:
            guard let id = envelope.data(as: DeviceIDData.self)?.deviceId else { return }
            devices.removeAll { $0.id == id }
            states[id] = nil
            if activeDeviceId == id { activeDeviceId = nil }
            onDevicesChanged?()
        case HubMessageType.stateChanged:
            guard let changed = envelope.data(as: StateChangedData.self), changed.deviceId != deviceId else { return }
            states[changed.deviceId] = changed.state
            onStateChanged?(changed.deviceId, changed.state)
        case HubMessageType.activeChanged:
            activeDeviceId = envelope.data(as: DeviceIDData.self)?.deviceId
            onDevicesChanged?()
        case HubMessageType.command:
            guard let command = envelope.data(as: HubIncomingCommand.self) else { return }
            Task { [weak self] in await self?.run(command, connection: current) }
        case HubMessageType.libraryChanged:
            guard let changed = envelope.data(as: HubLibraryChanged.self) else { return }
            onLibraryChanged?(changed)
        case HubMessageType.songAsked:
            guard let asked = envelope.data(as: SongAsked.self) else { return }
            Task { [weak self] in await self?.give(asked, connection: current) }
        case HubMessageType.revoked:
            diagnostic("this device was removed from the hub: \(envelope.data(as: RevokedData.self)?.reason ?? "")")
        default:
            // Newer hubs may send types this client doesn't know.
            if !dispatchSync(envelope) { dispatchParty(envelope) }
        }
    }

    private func run(_ command: HubIncomingCommand, connection current: Int) async {
        var result: HubCommandResult
        if let commandHandler {
            result = await commandHandler(command)
        } else {
            result = .failure(HubCommandFailure.unsupported, "this device doesn't take commands")
        }
        result.commandId = command.commandId
        // A result for a connection that closed meanwhile is moot: the hub failed the command already.
        guard connection == current, connectionState == .connected else { return }
        send((try? HubEnvelope.encode(HubMessageType.commandResult, data: result)) ?? "")
    }

    private func give(_ asked: SongAsked, connection current: Int) async {
        var part = await songHandler?(asked) ?? SongPart(reason: SongFileReason.off)
        part.askId = asked.askId
        let answer = part
        // Half a megabyte of text: not on the main actor.
        let text = await Task.detached { (try? HubEnvelope.encode(HubMessageType.songPart, data: answer)) ?? "" }.value
        guard connection == current, connectionState == .connected else { return }
        send(text)
    }

    private func diagnostic(_ message: String) { onDiagnostic?(message) }

    // MARK: Requests

    /// Publishes this device's playback; remembered and sent again after every reconnect. On a connection that only syncs
    /// (`isLibraryOnly`) it goes out with the next welcome that takes it. Returns at once.
    public func publish(_ state: HubPlaybackState) {
        var state = state
        if state.positionAt == nil { state.positionAt = hubNow() }
        state.updatedAt = nil
        ownState = state
        ownStateCleared = false
        guard connectionState == .connected, !isLibraryOnly else { return }
        send((try? HubEnvelope.encode(HubMessageType.statePublish, data: StatePublishData(state: state))) ?? "")
    }

    /// This device has nothing loaded any more.
    public func clearState() {
        guard ownState != nil || !ownStateCleared else { return }
        ownState = nil
        ownStateCleared = true
        guard connectionState == .connected, !isLibraryOnly else { return }
        send(HubEnvelope.encode(HubMessageType.stateClear))
    }

    /// What this device last published (nil after `clearState`).
    public var publishedState: HubPlaybackState? { ownState }

    /// Sends a command and waits until the target ran it. Throws `HubError`: `targetOffline`, `notFound`,
    /// `commandFailed` (with the target's `reason`), `timeout`, `disconnected`. Returns the hub's command id.
    @discardableResult
    public func send(_ command: HubCommand, to target: String, commandId: String = UUID().uuidString) async throws -> String {
        let reply = try await request(HubMessageType.commandSend,
                                      data: CommandSendData(target: target, command: command, commandId: commandId),
                                      timeout: options.transferTimeout)
        return reply.data(as: CommandAckData.self)?.commandId ?? commandId
    }

    /// Moves playback from one device to another (section 9): the target starts the source's track and queue at its
    /// live position; only then does the hub pause the source.
    public func transfer(from: String, to: String, positionMs: Int64? = nil, play: Bool? = nil) async throws -> HubTransferResult {
        let reply = try await request(HubMessageType.transfer, data: TransferData(from: from, to: to, positionMs: positionMs, play: play),
                                      timeout: options.transferTimeout)
        guard let result = reply.data(as: HubTransferResult.self) else { throw HubError(HubErrorCode.internal, "empty transfer result") }
        return result
    }

    public func rename(_ deviceId: String, to name: String) async throws {
        _ = try await request(HubMessageType.deviceRename, data: DeviceRenameData(deviceId: deviceId, name: name),
                              timeout: options.requestTimeout)
    }

    /// Removes a device and revokes its token (this one too: then the hub closes with 4403 and the client stops).
    public func remove(_ deviceId: String) async throws {
        _ = try await request(HubMessageType.deviceRemove, data: DeviceRemoveData(deviceId: deviceId), timeout: options.requestTimeout)
    }

    /// Shared records changed after `since` (one page, as large as the line carries; ask again from its `revision` while `more`).
    public func librarySync(since: Int64, limit: Int? = nil) async throws -> HubLibraryPage {
        let byBytes = features.contains(HubFeature.pages), ask = pace.ask(byBytes: byBytes)
        let limit = limit ?? ask.limit
        let (reply, sizes, ms) = try await libraryRequest(HubMessageType.librarySync,
                                                          data: LibrarySyncData(since: since, limit: limit, maxBytes: ask.maxBytes),
                                                          // One at a time already, from a hub that doesn't tell: perhaps the largest.
                                                          due: !byBytes && limit == 1 ? Self.largestRecord : 0) {
            $0.pageFailed(ms: $1)
        }
        guard let page = reply.data(as: HubLibraryPage.self) else { throw HubError(HubErrorCode.internal, "empty library page") }
        pace.pageCame(bytes: sizes.received, records: page.records.count, ms: ms)
        return page
    }

    /// How many bytes of records the next `libraryPut` should have at most, by what the line carried so far. One record alone may
    /// be bigger.
    public var putBytes: Int { pace.put }

    /// Stores records on the hub (at most 500, under the message limit); the newest change of each wins.
    @discardableResult
    public func libraryPut(_ records: [HubLibraryRecord]) async throws -> HubLibraryPutResult {
        let (reply, sizes, ms) = try await libraryRequest(HubMessageType.libraryPut, data: LibraryPutData(records: records)) { $0.putFailed(ms: $1) }
        guard let result = reply.data(as: HubLibraryPutResult.self) else { throw HubError(HubErrorCode.internal, "empty put result") }
        pace.putCame(bytes: sizes.sent, ms: ms)
        return result
    }

    /// A page or a put. It has no time limit of its own while the line is slow. The hub answers in order: while no later ping is
    /// answered either, it is still on its way, and whether the line is dead is the heartbeat's to say.
    private func libraryRequest<T: Encodable>(_ type: String, data: T, due: Int = 0, failed: (inout LinePace, Int) -> Void) async throws
        -> (reply: HubEnvelope, sizes: (sent: Int, received: Int, due: Int), ms: Int) {
        let id = newRequestID(), number = nextRequestID, started = Self.uptime, timeout = options.requestTimeout
        func ms() -> Int { Int((Self.uptime - started) * options.paceSpeed * 1000) }
        library[id] = (0, 0, due)
        defer { library[id] = nil }
        do {
            let reply = try await request(type, data: data, id: id) { client, sent in
                let left = timeout - (Self.uptime - sent)
                return left > 0 ? left : client.answeredPing > number ? 0 : timeout
            }
            return (reply, library[id] ?? (0, 0, 0), ms())
        } catch let error as HubError where error.code == HubErrorCode.disconnected || error.code == HubErrorCode.timeout {
            // Let go by this device, it says nothing about the line.
            if !suspended, connectionState != .stopped { failed(&pace, ms()) }
            throw error
        }
    }

    /// One part of a song that is downloaded on another device. Throws `HubError`, with the other device's reason
    /// (`SongFileReason`) when it doesn't give it.
    public func askSong(_ ask: SongAsk) async throws -> SongPart {
        // Cancelled, it doesn't wait for the answer.
        let id = newRequestID()
        let reply = try await withTaskCancellationHandler {
            try await request(HubMessageType.songAsk, data: ask, timeout: options.requestTimeout, id: id)
        } onCancel: {
            Task { @MainActor [weak self] in self?.pending.removeValue(forKey: id)?.resume(throwing: CancellationError()) }
        }
        guard let part = await Task.detached(operation: { reply.data(as: SongPart.self) }).value else {
            throw HubError(HubErrorCode.internal, "empty song part")
        }
        return part
    }

    /// A one-time code (and link) for pairing another device, to show on this one.
    public func createPairingCode() async throws -> HubPairingCodeData {
        let reply = try await request(HubMessageType.pairingCreate, data: nil as String?, timeout: options.requestTimeout)
        guard let code = reply.data(as: HubPairingCodeData.self) else { throw HubError(HubErrorCode.internal, "empty pairing code") }
        return code
    }

    /// One heartbeat; keeps the clock estimate from the fastest round trips. Returns the round trip in ms.
    @discardableResult
    public func ping(timeout: TimeInterval? = nil) async throws -> Int64 {
        let timeout = timeout ?? options.requestTimeout
        return try await ping { _, sent in sent + timeout - Self.uptime }
    }

    /// A ping that takes as long as it needs while something comes in: it fails when nothing did for `quiet` seconds (nil: for two
    /// heartbeats, and longer while a page or put is on its way: `LinePace.quietMs`).
    private func ping(quiet: TimeInterval?) async throws -> Int64 {
        try await ping { client, sent in
            max(sent, client.movedAt) + (quiet ?? client.mostQuiet) - Self.uptime
        }
    }

    /// What a hub takes as one record, with its frame.
    private static let largestRecord = 513 * 1024

    /// A page or a put is on its way, or records another device changed.
    private var isLibraryBusy: Bool { !library.isEmpty || coming > 0 }

    /// How long nothing may come in while an answer is due.
    private var mostQuiet: TimeInterval {
        guard isLibraryBusy else { return quiet }
        let unseen = library.values.reduce(0) { $0 + $1.sent + $1.due } + coming
        return Double(pace.quietMs(usual: Int(quiet * options.paceSpeed * 1000), bytes: unseen)) / 1000 / options.paceSpeed
    }

    private func ping(left: @escaping Left) async throws -> Int64 {
        let sent = Self.localNow()
        let reply = try await request(HubMessageType.ping, data: nil as String?, left: left)
        let received = Self.localNow()
        let rtt = max(0, received - sent)
        if let number = reply.re.flatMap({ Int($0.dropFirst()) }) { answeredPing = max(answeredPing, number) }
        // One that waited behind a long message is worse than the welcome's.
        if let pong = reply.data(as: PongData.self), bestRttMs == .max ? rtt <= 2000 : rtt <= bestRttMs + 50 {
            bestRttMs = min(rtt, bestRttMs)
            let offset = pong.serverTime + rtt / 2 - received
            if abs(offset - clockOffsetMs) > 25 { clockRevision += 1 }
            clockOffsetMs = offset
        }
        return rtt
    }

    func request<T: Encodable>(_ type: String, data: T?) async throws -> HubEnvelope {
        try await request(type, data: data, timeout: options.requestTimeout)
    }

    private func newRequestID() -> String {
        nextRequestID += 1
        return "r\(nextRequestID)"
    }

    /// Seconds on a clock that never jumps.
    private static var uptime: TimeInterval { ProcessInfo.processInfo.systemUptime }

    /// How many seconds a request may still wait, by when it was sent (`uptime`); asked again after them.
    private typealias Left = @MainActor (HubClient, TimeInterval) -> TimeInterval

    private func request<T: Encodable>(_ type: String, data: T?, timeout: TimeInterval, id: String? = nil) async throws -> HubEnvelope {
        try await request(type, data: data, id: id) { _, sent in sent + timeout - Self.uptime }
    }

    private func request<T: Encodable>(_ type: String, data: T?, id: String? = nil, left: @escaping Left) async throws -> HubEnvelope {
        guard connectionState == .connected, let socket else { throw HubError.disconnected }
        let id = id ?? newRequestID()
        let text = try data.map { try HubEnvelope.encode(type, id: id, data: $0) } ?? HubEnvelope.encode(type, id: id)
        library[id]?.sent = text.utf8.count
        let sent = Self.uptime
        let timer = Task { [weak self] in
            while let wait = self.map({ left($0, sent) }), wait > 0 {
                try? await Task.sleep(nanoseconds: UInt64(wait * 1_000_000_000))
                guard !Task.isCancelled else { return }
            }
            self?.pending.removeValue(forKey: id)?.resume(throwing: HubError(HubErrorCode.timeout, "no reply to \(type) in time"))
        }
        defer { timer.cancel() }
        return try await withCheckedThrowingContinuation { continuation in
            pending[id] = continuation
            socket.send(text)
        }
    }

    private func failPending(_ error: HubError) {
        let waiting = pending
        pending = [:]
        for continuation in waiting.values { continuation.resume(throwing: error) }
    }
}
