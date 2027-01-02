import AVFoundation
import Network
import Observation
import OpenMusicCore
import SonglessHubKit
import SwiftUI
import UIKit

/// This iPhone on the listener's own Songless Hub (Settings › Devices & Hub): its other devices, what they play, and
/// moving playback between them like Spotify Connect.
///
/// - Publishes what plays here (debounced; the position as an anchor in hub time, not every tick) and runs the
///   commands other devices send (play, pause, skip, seek, play this song and queue).
/// - "Remote": when another device is the active one and this iPhone isn't playing, the mini player and Now Playing
///   show that device's song and their controls send commands to it.
/// - The connection is up while Songless is in the foreground or playing (its own engine, or the silent keep-alive
///   beside Spotify, or behind another device's song on the lock screen). In the background without playing it lets go after a few seconds, as iOS would suspend the app
///   anyway; coming back to the foreground or a new network reconnects at once.
/// - The credentials (the device token) live in the Keychain; nothing talks to a hub until the listener paired one.
@MainActor
@Observable
final class HubSession {
    /// In the Keychain family the Mac's Keychain service already serves (`sync.credentials.state.<name>`), so no
    /// allow-list changes; the Mac's old hosted sync never reads this name.
    static let credentialsKey = "sync.credentials.state.hub"
    /// UserDefaults: a device name an earlier build saved (the hosted sync's, before the rename). Read only, for the
    /// name a new pairing suggests; the key must stay so that name is kept.
    static let legacyDeviceNameKey = "MedleySyncDeviceName"

    /// The connection, while this iPhone is paired with a hub.
    private(set) var client: HubClient?
    /// Why the hub let this iPhone go, for Settings (it was removed, or the hub didn't know its token any more).
    private(set) var endedReason: String?
    /// The same for a server this iPhone was signed in to: its page asks to sign in again.
    private(set) var wasSignedOut = false
    /// A password is on its way, and why the last one led nowhere: the page may have been left and opened again meanwhile.
    private(set) var isSigningIn = false
    var signInFailure: String?
    /// The device whose playback the listener moved to, picked in Devices or controlled last: shown as the remote even
    /// while paused, for a while (HubSession+Follow.swift).
    var selectedRemote: String? { didSet { remoteSince = hubNow } }
    /// The device a transfer to is under way, for a spinner in Devices.
    private(set) var busyDevice: String?
    /// The device whose player is open on this iPhone, and whether it has been away too long to keep showing it
    /// (HubRemoteControl.swift).
    var watched: String?
    var watchLost = false
    /// The offer to continue a locked device's music that was declined or taken.
    var answeredOffer: String?
    /// The Devices sheet (Now Playing's speaker button, the remote banner).
    var isDevicesPresented = false
    /// A `songless://pair` link that arrived, for Settings › Devices & Hub to show and pair with once the listener
    /// confirms it (a link can come from anywhere; it never pairs by itself).
    var pendingLink: PendingLink?
    /// This iPhone shares its Songless playlists, plays and transitions with the hub (Settings › Devices & Hub).
    private(set) var sharesLibrary = false
    /// When everything last went both ways with this hub ("Last Synced").
    private(set) var syncedAt: Date?
    /// The names of Songless playlists that are too large for the hub, for a note there.
    private(set) var tooLargeToShare: [String] = []

    struct PendingLink: Identifiable {
        let id = UUID()
        let link: HubPairingLink
    }

    /// Another device's playback, shown and controlled from here.
    struct Remote: Equatable {
        let device: HubDeviceView
        let state: HubPlaybackState
        let track: HubTrack
        /// It plays: it says so, or it loads its next song (until that sounds it says it doesn't, as when somebody paused
        /// it). What it shows and Play/Pause go by this, the time by `state.isPlaying`.
        let plays: Bool

        init(device: HubDeviceView, state: HubPlaybackState, track: HubTrack, plays: Bool? = nil) {
            self.device = device
            self.state = state
            self.track = track
            self.plays = plays ?? state.isPlaying
        }
    }

    /// What the other devices play, also while one loads its next song (`Remote.plays`).
    private(set) var remotePlaying = RemotePlaying()
    /// Counts the loads that are no longer taken for one, and the pauses no longer shown: the time alone changes nothing the
    /// views watch.
    private var loadsEnded = 0
    @ObservationIgnored private var loadEndTask: Task<Void, Never>?
    @ObservationIgnored private var pauseEndTask: Task<Void, Never>?
    /// Songs picked here that start on another device (HubSession+PlayThere.swift).
    @ObservationIgnored private(set) lazy var starts = HubStarts(link: self)

    /// Guests wish for songs (PartySession.swift).
    let party = PartySession()
    /// Several devices play the same song at the same time (SyncSession.swift).
    let sync = SyncSession()
    /// What another device plays, on this iPhone's lock screen (RemoteLockScreen.swift).
    let lockScreen = RemoteLockScreen()

    @ObservationIgnored private(set) weak var model: AppModel?
    @ObservationIgnored private var changeHandler: UUID?
    @ObservationIgnored private var publishTask: Task<Void, Never>?
    @ObservationIgnored private var suspendTask: Task<Void, Never>?
    @ObservationIgnored private var pathMonitor: NWPathMonitor?
    @ObservationIgnored private var pathSatisfied = true
    @ObservationIgnored private var isForeground = true
    @ObservationIgnored private(set) var isInBackground = false
    @ObservationIgnored private var wasPlaying = false
    /// Playback started here before the hub was connected (Siri or a link started Songless): whoever played then pauses
    /// once it is. Not for a connection that only comes back much later.
    @ObservationIgnored private var startedUnconnected: Date?
    private static let unconnectedReach: TimeInterval = 60
    /// Commands from other devices under way: playback they start doesn't pause the others.
    @ObservationIgnored private var runningCommands = 0
    /// The session goes with the listener (HubSession+Follow.swift).
    @ObservationIgnored var clock = HubSessionClock(playedAt: UserDefaults.standard.object(forKey: SessionFollows.playedAtKey) as? Int64)
    @ObservationIgnored var remoteSince: Int64 = 0
    @ObservationIgnored var holdTask: Task<Void, Never>?
    @ObservationIgnored private var leaving: UIBackgroundTaskIdentifier = .invalid
    @ObservationIgnored private var networks: [NWInterface.InterfaceType] = []
    /// Songless playlists, plays and transitions shared with the other devices.
    @ObservationIgnored private var library: HubLibrarySync?
    /// Signing in or out is under way: the hub ending the old connection is part of it, not news (`wasRevoked`).
    @ObservationIgnored private var isChangingHub = false
    @ObservationIgnored private var wasRevoked = false
    /// When each of Flow's transitions changed here, watched from launch on (paired or not), for `library`.
    @ObservationIgnored private var transitions: HubTransitions?

    init(model: AppModel) {
        self.model = model
    }

    // MARK: Lifecycle

    /// At launch: connects if this iPhone is paired, and follows the player from now on.
    func start() {
        guard let model, changeHandler == nil else { return }
        wasPlaying = model.player.isPlaying
        // Songs can play before this: what Siri or a link asked for.
        if wasPlaying { startedUnconnected = Date() }
        // Siri can start Songless without a window, and then no scene says so.
        isForeground = UIApplication.shared.applicationState != .background
        isInBackground = UIApplication.shared.applicationState == .background
        changeHandler = model.player.addChangeHandler { [weak self] change in self?.playerChanged(change) }
        routeStarts(of: model.player)
        model.extensions.urlHandlers.insert({ [weak self] url in self?.handle(url) ?? false }, at: 0)
        let monitor = NWPathMonitor()
        monitor.pathUpdateHandler = { [weak self] path in
            let ok = path.status == .satisfied
            let networks = path.availableInterfaces.map(\.type)
            Task { @MainActor in self?.pathChanged(ok, networks) }
        }
        monitor.start(queue: .main)
        pathMonitor = monitor
        let transitions = HubTransitions(settings: model.playback.settings)
        transitions.onLocalChange = { [weak self] in self?.library?.localChange(self?.client) }
        transitions.start()
        AVPlaybackEngine.settlesTransition = { [weak transitions] a, b, old, placed in transitions?.settle(placed, from: a, to: b, was: old) }
        self.transitions = transitions
        model.sharedRecords.onLocalChange = { [weak self] in self?.library?.localChange(self?.client) }
        if let credentials = Keychain.codable(HubCredentials.self, for: Self.credentialsKey) {
            attach(credentials)
        }
        lockScreen.start(self, model: model)
    }

    var isPaired: Bool { client != nil }

    /// iOS lets Songless run on: it is on screen (also behind Control Center), plays, or
    /// has another device's song on the lock screen.
    var keepsRunning: Bool { !isInBackground || model?.player.isPlaying == true || lockScreen.keepsAwake }

    /// The scene became active, inactive or went to the background.
    func setForeground(_ active: Bool, inBackground: Bool) {
        isForeground = active
        isInBackground = inBackground
        if active, let client, client.connectionState == .stopped, client.stopCode == HubCloseCode.replaced {
            // Another connection with this iPhone's token took over (an older one that iOS kept, a restored backup).
            // Brought to the front, this one takes it back.
            let credentials = client.credentials
            client.stop()
            self.client = nil
            attach(credentials)
        }
        updateConnection()
        if active {
            // iOS may have put the app to sleep with the connection up: it looks fine, and the hub gave it up long ago.
            client?.checkNow()
            // Away it only syncs: home may be back.
            client?.lookForHome()
            followSession()
            lockScreen.cameToFront()
        }
    }

    private func pathChanged(_ satisfied: Bool, _ networks: [NWInterface.InterfaceType]) {
        defer { (pathSatisfied, self.networks) = (satisfied, networks) }
        if satisfied, !pathSatisfied || networks != self.networks {
            client?.checkNow()
            client?.lookForHome()
        }
    }

    /// Up while in the foreground, playing or on the lock screen for another device; otherwise let go after a moment, a running
    /// sync first (`HubLeaving`).
    func updateConnection() {
        guard let client, client.connectionState != .stopped, let model else { return }
        if isForeground || model.player.isPlaying || lockScreen.keepsAwake {
            suspendTask?.cancel()
            suspendTask = nil
            stayAwake(false)
            client.start()
            return
        }
        if isInBackground { model.downloads.devicesOutOfReach() }
        if suspendTask == nil {
            // Until the connection is closed: the other devices then know at once.
            stayAwake(true)
            let left = ContinuousClock.now
            suspendTask = Task { [weak self] in
                try? await Task.sleep(for: .seconds(HubLeaving.moment))
                while !Task.isCancelled, let self, let client = self.client,
                      HubLeaving.staysConnected(after: Double((ContinuousClock.now - left).components.seconds), client.connectionState,
                                                isSyncing: self.library?.isSyncing == true, hasUnsent: self.library?.hasUnsent == true) {
                    try? await Task.sleep(for: .milliseconds(500))
                }
                guard !Task.isCancelled, let self else { return }
                self.suspendTask = nil
                guard !self.isForeground, !(self.model?.player.isPlaying ?? false), !self.lockScreen.keepsAwake else { return }
                self.model?.downloads.devicesOutOfReach()
                self.client?.suspend()
                try? await Task.sleep(for: .milliseconds(500))
                if !Task.isCancelled, self.suspendTask == nil { self.stayAwake(false) }
            }
        }
    }

    private func stayAwake(_ on: Bool) {
        if on, leaving == .invalid {
            leaving = UIApplication.shared.beginBackgroundTask(withName: "Songless hub") { [weak self] in
                MainActor.assumeIsolated { self?.stayAwake(false) }
            }
        } else if !on, leaving != .invalid {
            UIApplication.shared.endBackgroundTask(leaving)
            leaving = .invalid
        }
    }

    private func attach(_ credentials: HubCredentials) {
        starts.forget()
        // The hub keeps the name; hello only tells it what this device is.
        let client = HubClient(credentials: credentials,
                               device: HubDeviceInfo(kind: HubDeviceKind.iPhone, model: ThisDevice.model, appVersion: ThisDevice.appVersion,
                                                     commands: HubCommandKind.announced + [SongFiles.gives, SongPack.gives],
                                                     installId: Self.installId))
        giveSongs(client)
        model?.downloads.hub = self
        client.commandHandler = { [weak self] incoming in
            guard let self else { return .failure(HubCommandFailure.failed) }
            return await self.run(incoming)
        }
        client.onRevoked = { [weak self, weak client] _ in
            // Not from a connection that was replaced.
            guard let self, let client, self.client === client else { return }
            if isChangingHub { wasRevoked = true } else { revoked() }
        }
        // A mixes.json that couldn't be opened at launch is left alone this run, and so is the hub's library.
        let library: HubLibrarySync? = model.flatMap { model in
            model.mixes.loadProblem?.savesBlocked == true ? nil : HubLibrarySync(model: model, hubID: credentials.hubId, transitions: transitions)
        }
        self.library = library
        sharesLibrary = library?.isSharing ?? false
        syncedAt = HubLibrarySync.syncedAt(hubID: credentials.hubId)
        library?.onSynced = { [weak self, weak library] at in
            if let self, self.library === library { syncedAt = at }
        }
        client.onWelcome = { [weak self, weak client] _ in
            self?.seeStates()
            self?.publishNow()
            self?.takeOver()
            if let client { library?.connected(client) }
            self?.party.connected()
            self?.sync.connected()
            self?.model?.downloads.devicesChanged()
            self?.followSession()
        }
        client.onStateChanged = { [weak self] _, _ in
            self?.seeStates()
            self?.followSession()
        }
        client.onDevicesChanged = { [weak self] in self?.followSession() }
        client.onLibraryChanged = { [weak client] change in
            if let client { library?.changed(change, client) }
        }
        tooLargeToShare = []
        library?.onLeftOut = { [weak self] names in
            if self?.tooLargeToShare != names { self?.tooLargeToShare = names }
        }
        model?.mixes.onChange = { [weak self] in self?.library?.localChange(self?.client) }
        model?.playLog.onChange = { [weak self] in self?.library?.localChange(self?.client) }
        client.onDiagnostic = { message in diag("hub", message) }
        // The hub's address changed: it is looked for by its id, and its new address kept.
        client.locate = { await HubLocator.find($0) }
        client.onAddressChanged = { [weak self, weak client] credentials in
            // Not after Disconnect: the pairing is forgotten.
            guard let client, self?.client === client else { return }
            try? Keychain.storeCodable(credentials, for: Self.credentialsKey)
        }
        self.client = client
        if let model {
            party.attach(client, model: model)
            sync.attach(client, model: model)
        }
        endedReason = nil
        wasSignedOut = false
        publishNow()
        updateConnection()
    }

    /// The hub this iPhone is paired with now, by name ("Songless Hub" when it has none): a new pairing replaces it.
    var pairedHubName: String? {
        client.map { client in
            let name = client.hub?.name ?? client.credentials.hubName
            return name.isEmpty ? String(localized: "Songless Hub", bundle: .app) : name
        }
    }

    /// Paired (after the listener confirmed it): keeps the credentials and connects. `sharesLibrary` is the listener's
    /// answer to sharing the playlists, plays and transitions with this hub; nothing is shared without it.
    func paired(_ credentials: HubCredentials, sharesLibrary: Bool) throws {
        try Keychain.storeCodable(credentials, for: Self.credentialsKey)
        HubLibrarySync.setSharing(sharesLibrary, hubID: credentials.hubId)
        client?.stop()
        client = nil
        selectedRemote = nil
        attach(credentials)
    }

    // MARK: Songless Server

    /// This iPhone signed in to its hub with an account, instead of pairing with a code.
    var isSignedIn: Bool { account != nil }
    var account: String? { client?.credentials.account }

    /// Made once per device. Signing in again then finds this iPhone's entry on the hub instead of adding another.
    private static let installId: String = {
        if let saved = Keychain.data(for: Keychain.hubInstallAccount).map({ String(decoding: $0, as: UTF8.self) }), saved.count == 32 { return saved }
        let new = HubSignIn.newInstallId()
        Keychain.set(Data(new.utf8), for: Keychain.hubInstallAccount)
        return new
    }()

    /// Signs in at a place `HubSignIn.find` found, shares the library with that hub and connects. A pairing there was stays
    /// until the hub took the password. Runs to its end even when the caller is gone: the hub has this iPhone by then.
    func signIn(at place: HubSignIn.Place, name: String, password: String) async throws {
        guard !isChangingHub else { throw CancellationError() }
        (isChangingHub, isSigningIn, wasRevoked, signInFailure) = (true, true, false, nil)
        defer { (isChangingHub, isSigningIn) = (false, false) }
        let device = HubDeviceInfo(name: HubPairingSheet.defaultName, kind: HubDeviceKind.iPhone, model: ThisDevice.model,
                                   appVersion: ThisDevice.appVersion, installId: Self.installId)
        do {
            try await Task {
                let credentials = try await HubSignIn.signIn(place, name: name, password: password, device: device)
                try paired(credentials, sharesLibrary: true)
            }.value
        } catch {
            // The hub ended the old connection meanwhile, and nothing came in its place.
            if wasRevoked { revoked() }
            signInFailure = Self.message(for: error)
            throw error
        }
    }

    // MARK: Sharing and leaving

    /// Turns sharing the playlists, plays and transitions with the paired hub on or off. On catches up at once when
    /// connected.
    func setSharesLibrary(_ on: Bool) {
        guard let library else { return }
        library.isSharing = on
        sharesLibrary = on
        if !on { tooLargeToShare = [] }
        if on, let client, client.connectionState == .connected { library.connected(client) }
    }

    /// Disconnect or Sign Out: forgets the hub on this iPhone; everything else here stays. With `removeFromHub`, asks the hub
    /// to forget this iPhone first.
    func forget(removeFromHub: Bool) async {
        guard !isChangingHub else { return }
        isChangingHub = true
        defer { isChangingHub = false }
        if removeFromHub, let client, client.connectionState == .connected {
            try? await client.remove(client.deviceId)
        }
        client?.stop()
        client = nil
        starts.forget()
        party.detach()
        sync.detach()
        selectedRemote = nil
        Keychain.set(nil, for: Self.credentialsKey)
    }

    private func revoked() {
        let name = client?.credentials.hubName ?? "", signedIn = isSignedIn
        client = nil
        starts.forget()
        party.detach()
        sync.detach()
        selectedRemote = nil
        Keychain.set(nil, for: Self.credentialsKey)
        if signedIn {
            wasSignedOut = true
            model?.show(AppModel.Toast(text: String(localized: "Your server signed this device out. Sign in again to keep syncing.", bundle: .app),
                                       symbol: "server.rack"), seconds: 5)
            return
        }
        endedReason = String(localized: "\(name) removed this iPhone. Pair again to use it.", bundle: .app)
        model?.show(AppModel.Toast(text: String(localized: "Removed from \(name)", bundle: .app), symbol: "hifispeaker.2"), seconds: 3)
    }

    /// `songless://pair?…` (and `openmusic://pair?…`): opens Settings › Devices & Hub with it, where the listener sees
    /// the hub's address and pairs only by tapping Pair. During the first run, its last step shows it instead.
    private func handle(_ url: URL) -> Bool {
        guard url.host() == "pair", let link = HubPairingLink(url.absoluteString) else { return false }
        guard let model else { return false }
        pendingLink = PendingLink(link: link)
        if let flow = model.firstRun { flow.showDevices() } else { model.openSettings([.hub]) }
        return true
    }

    // MARK: Devices

    var connectionState: HubClient.ConnectionState { client?.connectionState ?? .disconnected }
    var isConnected: Bool { connectionState == .connected }

    /// The other devices, online ones first.
    var otherDevices: [HubDeviceView] {
        (client?.otherDevices ?? []).sorted { a, b in a.online != b.online ? a.online : a.pairedAt < b.pairedAt }
    }

    func state(of id: String) -> HubPlaybackState? { client?.states[id] }

    /// Whether the device plays: it says so, or it loads a song to play (`RemotePlaying`). The device lists go by this, as
    /// on Windows and Android.
    func plays(_ id: String) -> Bool {
        // Read, so a load that is over is shown as such.
        _ = loadsEnded
        guard let state = client?.states[id] else { return false }
        return remotePlaying.plays(id, says: state.isPlaying, now: Date())
    }

    func name(of id: String) -> String { client?.device(id)?.name ?? String(localized: "The other device", bundle: .app) }

    /// The device shown and controlled from here: the active one while it plays, the one picked in Devices, or the one
    /// whose player is open; also one paused a moment ago on the device itself (`pausedThere`). Nil while this iPhone plays
    /// itself.
    var remote: Remote? {
        // In sync this iPhone plays the same: the player is its own.
        guard let model, !model.player.isPlaying, !sync.isActive else { return nil }
        return remoteCandidate
    }

    var remoteCandidate: Remote? { controlled ?? pausedThere }

    /// The device that played last and was paused there a moment ago, while what it played hasn't gone on here
    /// (`followSession`): "Continue on Every Device" is off, or this iPhone can't play the song. One that offers its music has
    /// `offer`.
    private var pausedThere: Remote? {
        _ = loadsEnded
        guard let client, client.connectionState == .connected, let id = client.activeDeviceId, id != client.deviceId,
              let device = client.device(id), device.online, let state = client.states[id], let track = state.track,
              state.offered != true, let playedAt = state.playedAt, playedAt > clock.playedAt ?? 0,
              HubSessionFollow.holds(state, since: 0, now: hubNow) else { return nil }
        return Remote(device: device, state: state, track: track, plays: false)
    }

    /// The device that plays, or that is controlled from here.
    var controlled: Remote? {
        guard let client else { return nil }
        let connected = client.connectionState == .connected
        // Read, so a load that is over is shown as such.
        _ = loadsEnded
        for id in [client.activeDeviceId, selectedRemote, watched].compactMap({ $0 }) where id != client.deviceId {
            // An open player stays while its device pauses, and through a short break in the connection.
            let held = id == watched && !watchLost
            guard connected || held, let device = client.device(id), device.online || held,
                  let state = client.states[id], let track = state.track else { continue }
            let plays = remotePlaying.plays(id, says: state.isPlaying, now: Date())
            if plays || id == selectedRemote || held { return Remote(device: device, state: state, track: track, plays: plays) }
        }
        return nil
    }

    /// What the devices say now; told again once a load seen is no longer taken for one.
    private func seeStates() {
        guard let client else { return }
        let now = Date()
        var seen = remotePlaying
        for (id, state) in client.states {
            seen.see(id, plays: state.isPlaying, song: state.track.map { $0.extra?["substituteFor"] ?? "\($0.provider):\($0.id)" },
                     loading: state.loading, now: now)
        }
        if seen != remotePlaying { remotePlaying = seen }
        pauseEndTask?.cancel()
        pauseEndTask = nil
        if let playedAt = pausedThere?.state.playedAt {
            let left = playedAt + HubSessionFollow.holdsMs - hubNow
            pauseEndTask = Task { [weak self] in
                try? await Task.sleep(for: .milliseconds(max(0, left) + 500))
                if !Task.isCancelled { self?.loadsEnded += 1 }
            }
        }
        loadEndTask?.cancel()
        loadEndTask = nil
        guard let end = remotePlaying.nextEnd(now: now) else { return }
        loadEndTask = Task { [weak self] in
            try? await Task.sleep(for: .milliseconds(Int(end.timeIntervalSince(now) * 1000) + 100))
            guard !Task.isCancelled, let self else { return }
            loadsEnded += 1
            seeStates()
        }
    }

    /// The remote's position now, in seconds.
    func livePosition(_ remote: Remote) -> TimeInterval {
        Double(client?.livePositionMs(remote.state) ?? remote.state.positionMs) / 1000
    }

    /// A transport control for the remote (play, pause, skip, seek, volume).
    func sendToRemote(_ command: HubCommand) {
        guard let target = remote?.device.id else { return }
        // Paused from here, it stays the one Play means.
        selectedRemote = target
        Task { await ask(target, command) }
    }

    /// Sends a command and waits until the device ran it; false when it didn't (the listener was told why).
    @discardableResult
    func ask(_ target: String, _ command: HubCommand) async -> Bool {
        guard let client else { return false }
        // What it says next is a pause, whatever song it stands at.
        if command.kind == HubCommandKind.pause { remotePlaying.pause(target) }
        if [HubCommandKind.pause, HubCommandKind.next, HubCommandKind.previous, HubCommandKind.playIndex].contains(command.kind) { starts.moved() }
        do {
            try await client.send(command, to: target)
            return true
        } catch {
            report(error, device: target)
            return false
        }
    }

    /// Plays on `target`: moves what plays here (or on the remote) there, or brings the remote's playback here; with
    /// `device`, that device's. True when it plays there now; a failure was told.
    @discardableResult
    func play(on target: String, from device: String? = nil) async -> Bool {
        guard let client, let model, busyDevice == nil else { return false }
        let me = client.deviceId
        let source: String
        if let device {
            source = device
        } else if target == me {
            guard let remote = remoteCandidate else { selectedRemote = nil; return false }
            source = remote.device.id
        } else if let remote {
            source = remote.device.id
        } else if model.player.current != nil {
            // The hub moves what it knows: the position as of now.
            publishNow(force: true)
            source = me
        } else if let candidate = remoteCandidate {
            source = candidate.device.id
        } else {
            model.show(AppModel.Toast(text: String(localized: "Nothing is playing", bundle: .app), symbol: "music.note"), seconds: 2)
            return false
        }
        guard source != target else {
            // Already playing there: just control it from here.
            selectedRemote = target == me ? nil : target
            return true
        }
        busyDevice = target
        defer { busyDevice = nil }
        starts.moved()
        if let done = await sync.insteadOfTransfer(from: source, to: target) { return done }
        do {
            _ = try await client.transfer(from: source, to: target)
            selectedRemote = target == me ? nil : target
            if target == me { watched = nil }
            if target != me {
                model.show(AppModel.Toast(text: String(localized: "Playing on \(name(of: target))", bundle: .app), symbol: "hifispeaker.fill"), seconds: 2)
            }
            return true
        } catch {
            report(error, device: target)
            return false
        }
    }

    func rename(_ id: String, to name: String) async {
        let trimmed = name.trimmingCharacters(in: .whitespacesAndNewlines)
        guard let client, !trimmed.isEmpty else { return }
        do { try await client.rename(id, to: String(trimmed.prefix(64))) } catch { report(error, device: id) }
    }

    func remove(_ id: String) async {
        guard let client else { return }
        do { try await client.remove(id) } catch { report(error, device: id) }
    }

    func report(_ error: any Error, device: String? = nil) {
        guard !(error is CancellationError) else { return }
        model?.show(AppModel.Toast(text: Self.message(for: error, device: device.map(name(of:))), symbol: "exclamationmark.triangle.fill"), seconds: 3)
    }

    /// What went wrong, for the listener.
    static func message(for error: any Error, device: String? = nil) -> String {
        guard let error = error as? HubError else { return error.localizedDescription }
        let device = device ?? String(localized: "The other device", bundle: .app)
        switch error.code {
        case HubErrorCode.targetOffline: return String(localized: "\(device) is offline.", bundle: .app)
        case HubErrorCode.timeout: return String(localized: "\(device) didn't answer.", bundle: .app)
        case HubErrorCode.commandFailed:
            switch error.reason {
            case HubCommandFailure.nothingToPlay: return String(localized: "\(device) has nothing to play.", bundle: .app)
            case HubCommandFailure.unsupported: return String(localized: "\(device) can't do that.", bundle: .app)
            case HubCommandFailure.notInQueue: return String(localized: "That song isn't in the queue on \(device) any more.", bundle: .app)
            default:
                if let message = error.message, !message.isEmpty { return message }
                return String(localized: "\(device) couldn't play it.", bundle: .app)
            }
        case HubErrorCode.disconnected: return String(localized: "Not connected to your hub.", bundle: .app)
        case HubErrorCode.pinMismatch:
            return String(localized: "This hub isn't the one this iPhone was paired with. If you set the hub up again, pair again.", bundle: .app)
        case HubErrorCode.insecureAddress: return String(localized: "Outside your local network the hub needs https.", bundle: .app)
        case HubErrorCode.invalidCode: return String(localized: "That code is wrong or has expired.", bundle: .app)
        case HubErrorCode.rateLimited where (error.retryAfterMs ?? 0) >= 10_000:
            return String(localized: "Too many wrong tries. Try again in a few minutes.", bundle: .app)
        case HubErrorCode.rateLimited: return String(localized: "Too many tries. Wait a moment and try again.", bundle: .app)
        case HubErrorCode.tooManyDevices: return String(localized: "The hub has as many devices as it takes. Remove one first.", bundle: .app)
        case HubErrorCode.nothingPlaying: return String(localized: "Nothing is playing there.", bundle: .app)
        case HubErrorCode.invalidCredentials: return String(localized: "Wrong username or password.", bundle: .app)
        case HubErrorCode.unreachable, HubErrorCode.badAddress: return String(localized: "No Songless Server answers at this address.", bundle: .app)
        case HubErrorCode.untrustedCertificate:
            return String(localized: "This address has no valid certificate. Your password wasn't sent.", bundle: .app)
        case HubErrorCode.noAccount: return String(localized: "This server has no account yet. Create one on the server first.", bundle: .app)
        case HubErrorCode.signInUnsupported: return String(localized: "This hub can't do it yet. Update it to the latest version.", bundle: .app)
        case HubErrorCode.libraryOnly, HubErrorCode.homeOnly:
            return String(localized: "Away from home, your server only syncs. At home you can play on your other devices again.", bundle: .app)
        case HubErrorCode.notFound: return String(localized: "The hub doesn't know that device any more.", bundle: .app)
        default: return error.message.flatMap { $0.isEmpty ? nil : $0 } ?? String(localized: "The hub couldn't do that.", bundle: .app)
        }
    }

    // MARK: Publishing

    private func playerChanged(_ change: PlayerChange) {
        guard let model else { return }
        if change == .state {
            let playing = model.player.isPlaying
            if playing, !wasPlaying { startedPlaying() }
            if !playing { startedUnconnected = nil }
            wasPlaying = playing
            updateConnection()
            if !playing { followSession() }
        }
        party.playerChanged(change)
        schedulePublish()
    }

    /// Playback started here: only one device plays, so the remote that was playing pauses (not when a command or a
    /// transfer started it, where the hub pauses the source itself).
    private func startedPlaying() {
        selectedRemote = nil
        guard runningCommands == 0, !sync.isActive, let client else { return }
        guard client.connectionState == .connected else { return startedUnconnected = Date() }
        guard let candidate = remoteCandidate, candidate.plays else { return }
        let target = candidate.device.id
        remotePlaying.pause(target)
        starts.moved()
        Task { try? await client.send(.pause, to: target) }
    }

    /// Connected: what started here shortly before counts now.
    private func takeOver() {
        guard let started = startedUnconnected else { return }
        startedUnconnected = nil
        if Date().timeIntervalSince(started) < Self.unconnectedReach, model?.player.isPlaying == true { startedPlaying() }
    }

    func schedulePublish() {
        guard client != nil else { return }
        publishTask?.cancel()
        publishTask = Task { [weak self] in
            try? await Task.sleep(for: .milliseconds(300))
            guard !Task.isCancelled else { return }
            self?.publishNow()
        }
    }

    /// Publishes this iPhone's playback, unless the hub already has the same (with the position where the anchor puts it).
    func publishNow(force: Bool = false) {
        publishTask?.cancel()
        publishTask = nil
        guard let client, let model else { return }
        noteUse()
        let player = model.player
        guard let index = player.currentIndex, let entry = player.currentEntry else { return client.clearState() }
        let playing = player.state == .playing || player.state == .buffering
        let lower = max(0, index - HubProtocol.queueWindowBefore)
        // Paused, more of it: the queue may go on elsewhere.
        let upper = min(player.queue.count, index + (playing ? HubProtocol.queueWindowAfter : HubProtocol.queueWindowAfterPaused) + 1)
        // Within the hub's limits: one song with 21 artists would have an older hub refuse the whole state.
        let window = player.queue[lower..<upper].map { HubTrack($0) }
        let state = HubPlaybackState(
            track: HubTrack(entry.track).withinLimits(), positionMs: Int64((player.currentTime * 1000).rounded()), positionAt: client.hubNow(),
            // As fast as it is heard: a transition's bend too, as on Windows and Android.
            isPlaying: playing, loading: player.loadsToPlay, rate: player.heardRate == 1 ? nil : player.heardRate,
            volume: Double(AVAudioSession.sharedInstance().outputVolume), shuffle: player.shuffle,
            repeat: Self.repeatName(player.repeatMode),
            queue: HubQueueSnapshot(tracks: window, index: index - lower, total: player.queue.count, start: lower),
            liked: model.canLike(entry.track) ? model.isLiked(entry.track) : nil,
            playedAt: player.isQueuePrivate ? nil : clock.playedAt)
        if !force, let last = client.publishedState, last.track == state.track, last.isPlaying == state.isPlaying, last.loading == state.loading,
           last.rate == state.rate, last.shuffle == state.shuffle, last.repeat == state.repeat, last.queue == state.queue,
           last.liked == state.liked, (last.playedAt == nil) == (state.playedAt == nil),
           abs(client.livePositionMs(last) - state.positionMs) < 1500 {
            return
        }
        client.publish(state)
    }

    private static func repeatName(_ mode: RepeatMode) -> String {
        switch mode {
        case .off: "off"
        case .all: "all"
        case .one: "one"
        }
    }

    // MARK: Commands from other devices

    private func run(_ incoming: HubIncomingCommand) async -> HubCommandResult {
        guard let model, let client else { return .failure(HubCommandFailure.failed) }
        let player = model.player
        let command = incoming.command
        runningCommands += 1
        defer { runningCommands -= 1 }
        let nothing = HubCommandResult.failure(HubCommandFailure.nothingToPlay, String(localized: "Nothing is loaded on this iPhone.", bundle: .app))
        switch command.kind {
        case HubCommandKind.play:
            guard player.current != nil else { return nothing }
            selectedRemote = nil
            player.resume()
        case HubCommandKind.pause:
            player.pause()
        case HubCommandKind.next:
            guard player.current != nil else { return nothing }
            player.next()
        case HubCommandKind.previous:
            guard player.current != nil else { return nothing }
            player.previous()
        case HubCommandKind.seek:
            guard player.current != nil else { return nothing }
            let position = Double(max(0, command.positionMs ?? 0)) / 1000
            diag("hub", String(format: "another device goes to %.1f s", position))
            player.seek(to: position)
        case HubCommandKind.setVolume:
            // The iPhone's volume is the system volume; apps can't set it.
            return .failure(HubCommandFailure.unsupported, String(localized: "Set this iPhone's volume with its buttons.", bundle: .app))
        case HubCommandKind.playTrack:
            return await playTrack(command, player: player, client: client)
        default:
            return await runAnnounced(command, model: model)
        }
        publishNow()
        return .success
    }

    /// Starts the song (and the queue around it) another device sent, at its live position, the way a restored queue
    /// starts: the providers find each song by its id. Answers once it plays (or is ready, paused), so a transfer
    /// pauses the other device only when this one really took over.
    private func playTrack(_ command: HubCommand, player: PlayerController, client: HubClient) async -> HubCommandResult {
        guard let sent = command.track, let track = Track(hub: sent) else {
            return .failure(HubCommandFailure.nothingToPlay, String(localized: "Songless on iPhone can't play songs from there.", bundle: .app))
        }
        if let failure = unavailable(track) { return failure }
        var entries: [QueueEntry] = []
        var index = 0
        if let queue = command.queue, let at = command.index, queue.indices.contains(at), queue[at].id == sent.id, queue[at].provider == sent.provider {
            for (i, item) in queue.enumerated() {
                guard let t = i == at ? track : Track(hub: item) else { continue }
                if i == at { index = entries.count }
                entries.append(QueueEntry(track: t, origin: item.origin))
            }
        } else {
            entries = [QueueEntry(track: track)]
        }
        let play = command.play != false
        selectedRemote = nil
        // Music moved here keeps the other device's repeat and shuffle, when the hub tells them; the queue comes in the
        // order it played there, so nothing is mixed again. Else a song picked on another device ends Repeat One, as one
        // picked here does, and music moved here keeps this iPhone's.
        let repeatMode: RepeatMode = switch command.repeat {
        case "all": .all
        case "one": .one
        case "off": .off
        default: command.transferId == nil && player.repeatMode == .one ? .off : player.repeatMode
        }
        player.load(entries, at: index, position: Double(client.startPositionMs(command)) / 1000, shuffle: command.shuffle ?? false,
                    repeatMode: repeatMode, autoplay: play)
        let asked = entries[index].uid, moves = player.moveCount
        let started = Date()
        while Date().timeIntervalSince(started) < 15 {
            try? await Task.sleep(for: .milliseconds(100))
            // Only the song that was sent counts (a copy of it from another service is the same entry): another one is
            // neither what the other device asked for, nor may it be moved to that song's position.
            guard player.currentEntry?.uid == asked else {
                if player.moveCount != moves {
                    return .failure(HubCommandFailure.failed, String(localized: "Another song was picked on this iPhone.", bundle: .app))
                }
                // It couldn't play and the next one took its turn: fine for songs picked on another device.
                if command.transferId == nil {
                    publishNow(force: true)
                    return .success
                }
                // Moved here, the music plays on over there, so this device stays quiet.
                player.pause()
                publishNow(force: true)
                return .failure(HubCommandFailure.playbackFailed, String(localized: "The song can't play on this iPhone right now.", bundle: .app))
            }
            let state: HandoffStep.PlayerState = switch player.state {
            case .loading: .loading
            case .playing: .playing
            case .paused: .paused
            case .failed: .failed
            default: .other
            }
            switch HandoffStep.decide(state, isPlaying: player.isPlaying, play: play) {
            case .playing:
                // Loading took a moment: catch up to where the moved song is now. One picked there starts where it starts here.
                let target = Double(client.startPositionMs(command)) / 1000
                if play, command.positionAt != nil, !player.isInSync, abs(target - player.currentTime) > 1.5 { player.seek(to: target) }
                publishNow(force: true)
                return .success
            case .cued:
                publishNow(force: true)
                return .success
            case .failed:
                return .failure(HubCommandFailure.playbackFailed, player.lastError)
            case .paused:
                // Paused here meanwhile, mostly by a call that holds the sound: the music plays on over there, so it doesn't
                // start here either once the call is over (an explicit pause ends the wait for it).
                let taken = model?.playback.audioSession.soundTaken == true
                player.pause()
                publishNow(force: true)
                return .failure(HubCommandFailure.playbackFailed, taken
                    ? String(localized: "Another app has the sound on this iPhone, a call for example.", bundle: .app)
                    : String(localized: "The song was paused on this iPhone.", bundle: .app))
            case nil:
                continue
            }
        }
        if player.isWaitingForConnection {
            player.pause()
            publishNow(force: true)
            return .failure(HubCommandFailure.playbackFailed, String(localized: "The song can't play on this iPhone right now.", bundle: .app))
        }
        // Still loading: it will most likely play; don't leave the other device waiting longer.
        return .success
    }

    func unavailable(_ track: Track) -> HubCommandResult? {
        if track.provider == .local {
            // Its file, else the service's song it is matched to. Nothing is looked for.
            return model?.playsOwn(track) == true ? nil
                : .failure(HubCommandFailure.providerUnavailable, String(localized: "The file isn't on this device, and it has no match.", bundle: .app))
        }
        guard let model, let provider = model.provider(track.provider) else {
            return .failure(HubCommandFailure.providerUnavailable,
                            String(localized: "Songless on this iPhone doesn't have \(track.provider.displayName).", bundle: .app))
        }
        if track.provider == .spotify, !provider.isSignedIn, !model.songSources.mayStandIn(for: .spotify) {
            return .failure(HubCommandFailure.providerUnavailable, String(localized: "Spotify isn't signed in on this iPhone.", bundle: .app))
        }
        return nil
    }
}

// MARK: - Tracks on the hub

extension HubTrack {
    /// A song as the hub carries it. Provider values the other devices need (Spotify's uri, YouTube's setVideoId)
    /// travel in `extra`; long ones (stream data) stay here.
    init(_ track: Track) {
        let extra = track.extra.filter { $0.value.count <= 256 }
        self.init(id: track.providerID, provider: track.provider.rawValue, title: track.title,
                  artists: track.artists.map { HubArtist(name: $0.name, id: $0.id) },
                  album: track.album.map { HubAlbum(title: $0.title, id: $0.id) },
                  // A hub takes web addresses only; a cover of the listener's own files stays here.
                  artworkUrl: track.artwork?.webURL(minPixels: 600)?.absoluteString,
                  durationMs: track.duration.map { Int64(($0 * 1000).rounded()) },
                  extra: extra.isEmpty ? nil : extra)
    }

    /// An entry of the queue, within the hub's limits: also what it is there (`PlaylistRepeat`).
    init(_ entry: QueueEntry) {
        self = HubTrack(entry.track).withinLimits()
        origin = entry.part.origin
    }

    var artwork: Artwork? { Artwork(url: artworkUrl.flatMap(URL.init(string:))) }

    /// The title as the listener reads it, as `Track.displayTitle` (`TitleNoise`); what travels keeps `title`.
    var displayTitle: String { TitleNoise.display(title) }
}

extension Track {
    /// A song from another device. Nil for a service this app doesn't have.
    init?(hub: HubTrack) {
        guard let provider = ProviderID(rawValue: hub.provider), !hub.id.isEmpty else { return nil }
        self.init(providerID: hub.id, provider: provider, title: hub.title,
                  artists: hub.artists.map { ArtistRef(id: $0.id, name: $0.name) },
                  album: hub.album.map { AlbumRef(id: $0.id, title: $0.title) },
                  duration: hub.durationMs.map { Double($0) / 1000 },
                  artwork: hub.artwork,
                  extra: hub.extra ?? [:])
        self = OwnCover.received(self)
    }
}

/// What this iPhone tells a hub about itself when it pairs and says hello: its model identifier and the app's version.
enum ThisDevice {
    static var appVersion: String {
        (Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String) ?? "dev"
    }

    /// "iPhone17,1"; the simulated model in the simulator.
    static var model: String {
        ProcessInfo.processInfo.environment["SIMULATOR_MODEL_IDENTIFIER"] ?? machineIdentifier() ?? UIDevice.current.model
    }

    private static func machineIdentifier() -> String? {
        var info = utsname()
        uname(&info)
        let machine = withUnsafeBytes(of: &info.machine) { raw in
            String(decoding: raw.prefix { $0 != 0 }, as: UTF8.self)
        }
        return machine.isEmpty ? nil : machine
    }
}
