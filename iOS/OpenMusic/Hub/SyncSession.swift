import Foundation
import Observation
import OpenMusicCore
import SonglessHubKit

/// Playing in sync (hub/PROTOCOL.md section 7c): this iPhone and other devices on the hub play the same song at the same
/// time, each with its own account. Off until somebody starts it, and only with a hub that can. `SyncPlayer` moves the
/// player; this is its connection, its clock and what the page shows. The same as SyncService.cs in the Windows app.
@MainActor
@Observable
final class SyncSession {
    /// What this iPhone's speaker is late by, in ms (a Bluetooth one): it starts that much earlier. On this iPhone only,
    /// not in backups.
    static let delayKey = "sync.delayMs"
    static let maxDelayMs = 1_000

    /// The group while this iPhone plays along, as the hub last told it.
    private var own: HubSyncState?
    /// This iPhone plays along.
    private(set) var isActive = false
    private(set) var isStarting = false

    @ObservationIgnored private weak var model: AppModel?
    @ObservationIgnored private var client: HubClient?
    @ObservationIgnored private var sync: SyncPlayer?
    @ObservationIgnored private var ticking: Task<Void, Never>?
    @ObservationIgnored private var pingedAt = 0.0
    @ObservationIgnored private var wasPrivate = false

    /// The hub can do it.
    var isAvailable: Bool { model?.hub?.client.map { $0.connectionState == .connected && $0.hasSync } ?? false }

    /// The group: this iPhone's, or the one other devices play in.
    var room: HubSyncState? { isActive ? own : isAvailable ? model?.hub?.client?.sync : nil }

    func member(_ device: String) -> HubSyncMember? { room?.members.first { $0.deviceId == device } }

    /// One of the devices that play along is in a Private Session: none of them remembers the songs.
    var isPrivate: Bool { isActive && (model?.privateSession.isOn == true || own?.members.contains { $0.private == true } == true) }

    /// A Private Session began or ended on this iPhone.
    func privacyChanged() { sync?.follower.setPrivate(model?.privateSession.isOn == true) }

    /// The status on Discord goes, or comes back, with a Private Session of another device too.
    private func tellPrivacy() {
        let now = sync?.follower.isPrivate == true
        guard now != wasPrivate else { return }
        wasPrivate = now
        if model?.player.isPrivate == false { TracklistStore.shared.dropPrivate() }
        model?.discord?.privacyChanged()
        model?.ownPrivacyChanged()
    }

    static var delayMs: Int { min(maxDelayMs, max(-maxDelayMs, UserDefaults.standard.integer(forKey: delayKey))) }

    /// The slider moved (the page keeps its value).
    func delayChanged() { sync?.follower.setDelay(Self.delayMs) }

    // MARK: What the listener asks for

    /// This iPhone's song and queue become the group's. False when it didn't work (the listener was told).
    @discardableResult
    func start() async -> Bool {
        if isActive { return true }
        guard let client, !isStarting else { return false }
        guard model?.player.current != nil else {
            say(String(localized: "Play a song first. The other devices then play it too.", bundle: .app))
            return false
        }
        return await enter(client) { player in
            guard let data = player.startData(delayMs: Self.delayMs) else { throw CancellationError() }
            return (try await client.syncStart(data), data.queue)
        }
    }

    /// This iPhone plays what the others play.
    @discardableResult
    func join() async -> Bool {
        if isActive { return true }
        guard let client, !isStarting else { return false }
        return await enter(client) { [model] _ in (try await client.syncJoin(delayMs: Self.delayMs, isPrivate: model?.privateSession.isOn == true), nil) }
    }

    private func enter(_ client: HubClient, _ enter: @MainActor (SyncPlayer) async throws -> (HubSyncState, [HubTrack]?)) async -> Bool {
        guard let model else { return false }
        isStarting = true
        defer { isStarting = false }
        let player = SyncPlayer(player: model.player, deviceId: client.deviceId, link: self)
        player.onEnded = { [weak self, weak player] in
            if let player { self?.ended(player) }
        }
        for _ in 0..<5 { await ping(client, player) }
        do {
            let (room, queue) = try await enter(player)
            guard client === self.client else { return false }
            sync = player
            isActive = true
            own = room
            model.hub?.selectedRemote = nil
            player.begin(room, delayMs: Self.delayMs, own: queue)
            tellPrivacy()
            tick()
            diag("sync", "in, \(room.members.count) device(s), clock \(Int(player.follower.clock.offsetMs)) ms")
            Task { [weak self] in
                for _ in 0..<4 {
                    try? await Task.sleep(for: .milliseconds(200))
                    await self?.ping(client, player)
                }
            }
            return true
        } catch is CancellationError {
            return false
        } catch {
            diag("sync", "\(error)")
            switch (error as? HubError)?.code {
            case HubErrorCode.syncBusy: say(String(localized: "Other devices already play in sync. You can join them.", bundle: .app))
            case HubErrorCode.noSync: say(String(localized: "Nobody plays in sync any more.", bundle: .app))
            default: model.hub?.report(error)
            }
            return false
        }
    }

    /// Stops playing along: the others play on.
    func stop() { sync?.follower.leave() }

    /// Another device plays along; this iPhone starts the group when there is none.
    func add(_ device: HubDeviceView) async {
        if room == nil {
            guard await start() else { return }
        }
        await model?.hub?.ask(device.id, HubCommand(kind: HubCommandKind.syncJoin))
    }

    func remove(_ device: HubDeviceView) async {
        await model?.hub?.ask(device.id, HubCommand(kind: HubCommandKind.syncLeave))
    }

    /// The music moves between devices while this iPhone plays in sync: the other one plays along instead. Nil: not in a
    /// group, it moves as ever.
    func insteadOfTransfer(from: String, to: String) async -> Bool? {
        guard sync != nil, let hub = model?.hub, let me = client?.deviceId else { return nil }
        if member(from == me ? to : from) != nil { return true }
        guard from == me, let device = client?.device(to), device.online, device.runs(HubCommandKind.syncJoin) else {
            // It can't play along, or its own music is wanted here: this iPhone goes its own way again.
            stop()
            return nil
        }
        return await hub.ask(device.id, HubCommand(kind: HubCommandKind.syncJoin))
    }

    // MARK: The hub

    /// A client for the paired hub was made.
    func attach(_ client: HubClient, model: AppModel) {
        self.model = model
        self.client = client
        client.onSync = { [weak self, weak client] room in
            if let client, client === self?.client { self?.apply(client, room) }
        }
    }

    /// Unpaired: this iPhone plays on by itself.
    func detach() {
        client = nil
        sync?.disconnected()
    }

    /// Connected again: the hub may have started anew meanwhile, or the group went on.
    func connected() {
        guard sync != nil, let client else { return }
        Task { [weak self] in await self?.refresh(client) }
    }

    private func apply(_ client: HubClient, _ room: HubSyncState?) {
        if let sync {
            own = room
            sync.follower.apply(room)
            tellPrivacy()
        } else if !isStarting, room?.members.contains(where: { $0.deviceId == client.deviceId }) == true {
            // The app was closed while it played along: it doesn't start by itself.
            quietly { try await client.syncLeave() }
        }
    }

    private func refresh(_ client: HubClient) async {
        do {
            let room = try await client.syncJoin(delayMs: Self.delayMs, isPrivate: model?.privateSession.isOn == true)
            guard client === self.client, let sync else { return }
            own = room
            sync.follower.refused(room)
            tellPrivacy()
        } catch let error as HubError where error.code == HubErrorCode.noSync || error.code == HubErrorCode.libraryOnly {
            sync?.follower.lost()
        } catch {
            // After the next welcome.
            diag("sync", "\(error)")
        }
    }

    private func quietly(_ request: @escaping @MainActor () async throws -> Void) {
        Task {
            do { try await request() } catch { diag("sync", "\(error)") }
        }
    }

    /// An order for everybody. Without the hub this iPhone does what was asked alone, and is out of the group. One that
    /// was asleep (paused in the background, then Play on the lock screen) connects first.
    private func order(_ send: @escaping @MainActor (HubClient) async throws -> Void) {
        Task { [weak self] in
            guard let self else { return }
            let client = self.client
            do {
                guard let client, await Self.isBack(client) else { throw HubError.disconnected }
                try await send(client)
            } catch let error as HubError where client != nil && ![HubErrorCode.disconnected, HubErrorCode.timeout, HubErrorCode.noSync].contains(error.code) {
                diag("sync", "\(error.code), asking for the group's state")
                if let client { await self.refresh(client) }
            } catch {
                guard let sync = self.sync else { return }
                sync.disconnected()
                self.say(String(localized: "The other devices can't be reached. This device plays on alone.", bundle: .app))
            }
        }
    }

    private static func isBack(_ client: HubClient) async -> Bool {
        if client.connectionState == .connected { return true }
        client.start()
        for _ in 0..<40 where client.connectionState != .connected && client.connectionState != .stopped {
            try? await Task.sleep(for: .milliseconds(100))
        }
        return client.connectionState == .connected
    }

    private func ended(_ player: SyncPlayer) {
        guard player === sync else { return }
        sync = nil
        own = nil
        isActive = false
        tellPrivacy()
        ticking?.cancel()
        ticking = nil
        diag("sync", "out")
    }

    // MARK: Time

    private func tick() {
        ticking?.cancel()
        ticking = Task { [weak self] in
            while !Task.isCancelled {
                try? await Task.sleep(for: .milliseconds(250))
                guard !Task.isCancelled, let self, let sync = self.sync else { return }
                sync.follower.tick()
                if let client = self.client, client.connectionState == .connected, HubClient.monotonicMs - self.pingedAt > 5_000 {
                    self.pingedAt = HubClient.monotonicMs
                    Task { [weak self] in await self?.ping(client, sync) }
                }
            }
        }
    }

    private func ping(_ client: HubClient, _ player: SyncPlayer) async {
        pingedAt = HubClient.monotonicMs
        // One that is lost: the next one will do.
        guard let (sent, server, received) = try? await client.measureClock() else { return }
        player.follower.clock.add(sent: sent, serverTime: server, received: received)
    }

    private func say(_ text: String) {
        model?.show(AppModel.Toast(text: text, symbol: "hifispeaker.2.fill"), seconds: 3)
    }
}

extension SyncSession: SyncLinking {
    func set(_ data: HubSyncSet) { order { try await $0.syncSet(data) } }
    func setQueue(_ data: HubSyncQueue) { order { try await $0.syncQueue(data) } }

    func leave() {
        guard let client, client.connectionState == .connected else { return }
        quietly { try await client.syncLeave() }
    }

    func report(_ data: HubSyncReport) {
        // Lost, it is said again after the next welcome.
        guard let client, client.connectionState == .connected else { return }
        quietly { try await client.syncReport(data) }
    }
}
