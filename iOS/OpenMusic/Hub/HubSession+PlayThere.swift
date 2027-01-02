import Foundation
import OpenMusicCore
import SonglessHubKit

/// Set around what Siri, Shortcuts, the widget and Control Center start, with every task that begins there: it plays on
/// this iPhone, whatever plays elsewhere. (With the app closed the hub isn't connected and it would anyway; and a Shortcuts
/// automation for the car means the car.)
enum StartsHere {
    @TaskLocal static var isOn = false
}

/// Songs picked on this iPhone while another device plays start there (Windows: Transport; Android: HubService.PlayThere).
/// Paused there, or without a connection to the hub, this iPhone plays them. Play on the Lock Screen or a headset's button
/// (while it shows this iPhone's own song, RemoteLockScreen.swift), `StartsHere` and commands from other devices always mean this iPhone.
extension HubSession: HubStartsLink {
    /// The player asks here before it starts something the listener picked.
    func routeStarts(of player: PlayerController) {
        player.startsElsewhere = { [weak self] songs, index, shuffled in self?.playThere(songs, at: index, shuffled: shuffled) ?? false }
        player.shufflesElsewhere = { [weak self] in self?.shufflesThere }
        player.moreElsewhere = { [weak self] songs in self?.starts.more(songs.map(Self.sendable)) }
        player.anotherDevicePlays = { [weak self] in self?.anotherPlays ?? false }
    }

    /// Another device plays, or is about to play what was picked here (whatever this iPhone does).
    private var anotherPlays: Bool {
        guard isConnected, !sync.isActive, let other = remoteCandidate, other.device.online else { return false }
        return other.plays || other.device.id == starts.startingOn
    }

    /// The device that plays the songs picked here; nil when that is this iPhone.
    private var playTarget: Remote? {
        // In the car, the car plays this iPhone.
        guard !StartsHere.isOn, isConnected, let model, !model.autoMode.isPresented, model.autoMode.current != AutoMode.carPlay, let remote, remote.device.online,
              remote.plays || remote.device.id == starts.startingOn else { return nil }
        return remote
    }

    var playsThere: Bool { playTarget != nil }

    private var shufflesThere: Bool? { playTarget.map { starts.shuffles ?? $0.state.shuffle ?? false } }

    /// Plays `songs` from `index` on the device that plays now; false when that is this iPhone. `shuffled` nil: shuffle stays
    /// as it is there (a single song).
    @discardableResult
    func playThere(_ songs: [QueueEntry], at index: Int?, position: TimeInterval = 0, shuffled: Bool? = false) -> Bool {
        guard let index, songs.indices.contains(index), let model, let device = playTarget?.device else { return false }
        let shuffled = shuffled ?? shufflesThere ?? false
        model.player.listTakenElsewhere()
        // It stays the one shown while it loads the song.
        selectedRemote = device.id
        diag("hub", "\(songs.count) picked song(s) start on \(device.name)")
        let sent = songs.map { entry in
            var song = Self.sendable(entry.track)
            song.origin = entry.part.origin
            return song
        }
        starts.play(sent, at: index, positionMs: Int64(max(0, position) * 1000), shuffled: shuffled, on: device)
        return true
    }

    /// A stand-in's original travels: the other device finds its own way to play it.
    private static func sendable(_ track: Track) -> HubTrack { HubTrack(track.chosen).withinLimits() }

    // MARK: HubStartsLink

    func send(_ command: HubCommand, to device: String) async throws {
        guard let client else { throw HubError(HubErrorCode.disconnected) }
        try await client.send(command, to: device)
    }

    func startFailed(_ error: any Error, on device: String) { report(error, device: device) }
}

extension AppModel {
    /// Whether Play on a list that is this iPhone's current one pauses it or goes on. Not while another device plays: then
    /// the list starts there.
    func togglesHere(_ isCurrent: Bool) -> Bool { isCurrent && hub?.playsThere != true }

    /// Plays a song of this iPhone's queue, where the music plays now: there in the order this iPhone's queue has after the jump.
    func jump(to uid: UUID) {
        if let after = player.jumped(to: uid), hub?.playThere(after.queue, at: after.index) == true { return }
        player.jump(to: uid)
    }

    /// Goes on with this iPhone's queue, where the music plays now.
    func resumeQueue() {
        // One that played to its end starts again, as `resume` does it.
        let ended = player.state == .ended
        if hub?.playThere(player.queue, at: ended ? 0 : player.currentIndex, position: ended ? 0 : player.currentTime) != true { player.resume() }
    }

    /// Plays an earlier queue on from where it was left, or its song from the start, where the music plays now.
    func playEarlierQueue(_ id: UUID, fromStart: Bool = false) {
        if let kept = player.earlierQueues.first(where: { $0.id == id }),
           hub?.playThere(kept.queue, at: kept.currentIndex, position: fromStart ? 0 : kept.position) == true { return }
        player.restoreEarlierQueue(id, fromStart: fromStart)
    }
}
