import Observation
import OpenMusicCore
import SonglessHubKit
import SwiftUI

// The announced commands (hub/PROTOCOL.md section 8): shuffle, repeat, like and the queue, both ways. This iPhone runs
// them on its own player, and sends them only to a device that says it runs them too.

extension HubSession {
    // MARK: This iPhone's side

    /// Runs an announced command another device sent.
    func runAnnounced(_ command: HubCommand, model: AppModel) async -> HubCommandResult {
        let player = model.player
        let gone = HubCommandResult.failure(HubCommandFailure.notInQueue)
        switch command.kind {
        case HubCommandKind.setShuffle:
            // Shuffle & Discover is shuffle too: "on" leaves it.
            if command.shuffle == true, player.shuffleMode == .off { player.shuffleMode = .on }
            if command.shuffle == false { player.shuffleMode = .off }
        case HubCommandKind.setRepeat:
            switch command.repeat {
            case "all": player.repeatMode = .all
            case "one": player.repeatMode = .one
            default: player.repeatMode = .off
            }
        case HubCommandKind.like:
            guard let sent = command.track, let liked = command.liked, let track = Track(hub: sent), model.canLike(track) else {
                return .failure(HubCommandFailure.providerUnavailable)
            }
            if model.isLiked(track) != liked {
                guard let asked = model.toggleLike(track), await asked.value == nil else { return .failure(HubCommandFailure.failed) }
            }
        case HubCommandKind.queueNext, HubCommandKind.queueAdd:
            let tracks = (command.tracks ?? []).compactMap { Track(hub: $0) }.filter { unavailable($0) == nil }
            guard !tracks.isEmpty else { return .failure(HubCommandFailure.providerUnavailable) }
            if command.kind == HubCommandKind.queueNext { player.playNext(tracks) } else { player.addToQueue(tracks) }
        case HubCommandKind.playIndex:
            guard let at = entry(command, in: player.queue) else { return gone }
            selectedRemote = nil
            player.jump(to: player.queue[at].uid)
        case HubCommandKind.queueRemove:
            guard let at = entry(command, in: player.queue), at != player.currentIndex else { return gone }
            player.remove(player.queue[at].uid)
        case HubCommandKind.syncJoin:
            // Answered at once: the song is loaded first, and the group shows how this iPhone gets on.
            Task { await sync.join() }
        case HubCommandKind.syncLeave:
            sync.stop()
        default:
            return .failure(HubCommandFailure.unsupported)
        }
        publishNow()
        return .success
    }

    private func entry(_ command: HubCommand, in queue: [QueueEntry]) -> Int? {
        guard let index = command.index, let song = command.track else { return nil }
        return HubQueuePlaces.find(queue.map { $0.track.id }, index: index, song: "\(song.provider):\(song.id)")
    }

    // MARK: The other device

    /// Whether the device shown here runs a command: without it, no button.
    func remoteRuns(_ kind: String) -> Bool {
        remote.map { $0.device.online && $0.device.runs(kind) } ?? false
    }

    /// The device an open player follows is there.
    func isReachable(_ device: HubDeviceView) -> Bool { isConnected && device.online }

    /// While its player is open here, a device that went away (a restart, the network) is shown for another half minute.
    func waitForWatched(_ device: HubDeviceView) async {
        if isReachable(device) {
            watchLost = false
            return
        }
        try? await Task.sleep(for: .seconds(30))
        if !Task.isCancelled { watchLost = true }
    }

    /// "Play Next on …" and "Add to Queue on …". `note` adds what is missing from a list that didn't load whole.
    func queue(_ tracks: [Track], next: Bool, on device: HubDeviceView, note: (String) -> String = { $0 }) async {
        guard let client, let model, !tracks.isEmpty else { return }
        // A stand-in's original travels: the other device finds its own way to play it.
        let songs = tracks.map { HubTrack($0.chosen).withinLimits() }
        do {
            var refused: HubError?
            var took = false
            // In pieces the hub takes; nothing is left out of a long list.
            for piece in HubQueuePlaces.pieces(songs.count, next: next) {
                let part = Array(songs[piece])
                do {
                    _ = try await client.send(next ? .queueNext(part) : .queueAdd(part), to: device.id)
                    took = true
                } catch let error as HubError where error.reason == HubCommandFailure.providerUnavailable {
                    // Songs the device can't play are left out there; a whole piece of them doesn't end it.
                    refused = error
                }
            }
            if !took, let refused { throw refused }
            let text = next ? String(localized: "Playing Next on \(device.name)", bundle: .app)
                : String(localized: "Added to the queue on \(device.name)", bundle: .app)
            model.show(AppModel.Toast(text: note(text), symbol: next ? "text.line.first.and.arrowtriangle.forward" : "text.line.last.and.arrowtriangle.forward"))
        } catch let error as HubError where error.reason == HubCommandFailure.providerUnavailable {
            model.show(AppModel.Toast(text: String(localized: "\(device.name) can't play songs of that service.", bundle: .app),
                                      symbol: "exclamationmark.triangle.fill"), seconds: 3)
        } catch {
            report(error, device: device.id)
        }
    }

    /// The same for an album or playlist, loaded whole first.
    func queue(_ item: MediaItem, next: Bool, on device: HubDeviceView) {
        guard let model else { return }
        Task {
            guard let list = await model.allTracks(for: item) else { return }
            await queue(list.tracks, next: next, on: device, note: { list.noted($0) })
        }
    }

    // MARK: Continue from a locked device

    /// A device that paused because it was locked and offers its music (Windows: Settings › Devices).
    var offer: Remote? {
        guard let model, !model.player.isPlaying, let client, client.connectionState == .connected, remote == nil else { return nil }
        for device in client.otherDevices where device.online {
            guard let state = client.states[device.id], state.offered == true, !state.isPlaying, let track = state.track, !isHere(state) else { continue }
            let offer = Remote(device: device, state: state, track: track)
            if answeredOffer != Self.key(offer) { return offer }
        }
        return nil
    }

    func dismissOffer(_ offer: Remote) { answeredOffer = Self.key(offer) }

    /// Brings the offered music here.
    func take(_ offer: Remote) async {
        guard let client else { return }
        // When it doesn't come over (the listener was told why), the offer stays.
        if await play(on: client.deviceId, from: offer.device.id) { answeredOffer = Self.key(offer) }
    }

    /// The same offer after the device reconnects: its song and where it stopped.
    private static func key(_ offer: Remote) -> String {
        "\(offer.device.id)|\(offer.track.provider):\(offer.track.id)|\(offer.state.positionMs / 1000)"
    }
}

// MARK: - The remote's clock

/// Where the other device's song is, for lyrics that run along: moves on by itself between what the device publishes.
/// Only views that read it are drawn again, so it costs nothing while no lyrics are on screen.
@MainActor
@Observable
final class RemoteClock {
    private(set) var currentTime: TimeInterval = 0
    private(set) var isPlaying = false
    /// How fast the song plays there (1 = normal), to carry the place on between two ticks.
    @ObservationIgnored private(set) var rate = 1.0
    @ObservationIgnored private var position = RemotePosition()
    @ObservationIgnored private var song = ""
    @ObservationIgnored private weak var hub: HubSession?

    /// Follows `hub`'s remote until cancelled; called again for every state the device publishes.
    func follow(_ hub: HubSession) async {
        look(at: hub)
        while !Task.isCancelled, isPlaying {
            try? await Task.sleep(for: .milliseconds(250))
            if !Task.isCancelled { tick() }
        }
    }

    /// Where `hub`'s remote is now. Lyrics that open read it first: the clock may still tell the song before, or nothing.
    func look(at hub: HubSession) {
        self.hub = hub
        tick()
    }

    /// Where the song is at this moment, not a quarter of a second ago.
    var exactTime: TimeInterval {
        guard let hub, let remote = hub.remote, remote.track.id == song else { return currentTime }
        return position.time(reported: hub.livePosition(remote), isPlaying: remote.state.isPlaying)
    }

    func seek(to time: TimeInterval) {
        let time = max(0, time)
        position.ask(time)
        hub?.sendToRemote(.seek(Int64(time * 1000)))
        tick()
    }

    private func tick() {
        guard let hub, let remote = hub.remote else { return }
        if song != remote.track.id {
            song = remote.track.id
            position.forget()
        }
        rate = remote.state.rate ?? 1
        let time = position.time(reported: hub.livePosition(remote), isPlaying: remote.state.isPlaying, rate: rate)
        if time != currentTime { currentTime = time }
        if isPlaying != remote.state.isPlaying { isPlaying = remote.state.isPlaying }
    }
}

extension EnvironmentValues {
    /// Set while the lyrics on screen are another device's song: they follow this clock, not this iPhone's player.
    @Entry var remoteClock: RemoteClock? = nil
}

// MARK: - Menus

/// "Play Next on …" and "Add to Queue on …", while another device is the one controlled from here and takes them.
struct RemoteQueueItems: View {
    let item: MediaItem
    @Environment(AppModel.self) private var model

    var body: some View {
        if let hub = model.hub, let device = hub.remote?.device, device.online {
            if device.runs(HubCommandKind.queueNext) {
                Button("Play Next on \(device.name)", systemImage: "text.line.first.and.arrowtriangle.forward") { hub.queue(item, next: true, on: device) }
            }
            if device.runs(HubCommandKind.queueAdd) {
                Button("Add to Queue on \(device.name)", systemImage: "text.line.last.and.arrowtriangle.forward") { hub.queue(item, next: false, on: device) }
            }
        }
    }
}

/// The same for songs picked one by one, as one button of their toolbar.
struct RemoteQueueMenu: View {
    let tracks: [Track]
    /// Ends picking.
    let done: () -> Void
    @Environment(AppModel.self) private var model

    var body: some View {
        if let hub = model.hub, let device = hub.remote?.device, device.online,
           device.runs(HubCommandKind.queueNext), device.runs(HubCommandKind.queueAdd) {
            Spacer()
            Menu("Queue on \(device.name)", systemImage: "hifispeaker") {
                Button("Play Next on \(device.name)", systemImage: "text.line.first.and.arrowtriangle.forward") { send(hub, device, next: true) }
                Button("Add to Queue on \(device.name)", systemImage: "text.line.last.and.arrowtriangle.forward") { send(hub, device, next: false) }
            }
            .disabled(tracks.isEmpty)
        }
    }

    private func send(_ hub: HubSession, _ device: HubDeviceView, next: Bool) {
        let tracks = tracks
        done()
        Task { await hub.queue(tracks, next: next, on: device) }
    }
}
