import Foundation
import OpenMusicCore
import SonglessHubKit

/// Between the player and `SyncFollower` (playing in sync): the group's songs as this player's queue, and what is done
/// here as orders for everybody. The same as SyncPlayer.cs in the Windows app.
@MainActor
final class SyncPlayer {
    /// A stand-in may be this much longer or shorter than the song the others play (ms).
    private static let otherVersionMs = 3_000.0

    private let player: PlayerController
    /// The group's songs as the hub has them: what this iPhone plays instead of one goes out as that one.
    private var known: [String: HubTrack] = [:]
    private var queueSoon: Task<Void, Never>?
    private var changes: UUID?
    private var wantedToPlay = false
    private(set) var follower: SyncFollower!

    /// This iPhone doesn't play along any more.
    var onEnded: (@MainActor () -> Void)?

    init(player: PlayerController, deviceId: String, link: any SyncLinking) {
        self.player = player
        follower = SyncFollower(deviceId: deviceId, player: self, link: link) { HubClient.monotonicMs }
    }

    /// What `sync.start` sends: this iPhone's queue as it plays.
    func startData(delayMs: Int) -> HubSyncStart? {
        guard let index = player.currentIndex else { return nil }
        let (songs, at) = songs(around: index)
        return HubSyncStart(queue: songs, index: at, positionMs: Int64(player.currentTime * 1000), isPlaying: player.isPlaying, repeat: repeatName, delayMs: delayMs,
                            private: player.isPrivate ? true : nil)
    }

    /// `own`: what `startData` sent, when this iPhone started the group.
    func begin(_ room: HubSyncState, delayMs: Int, own: [HubTrack]? = nil) {
        wantedToPlay = false
        if let own { remember(own) }
        // Still this iPhone's own: it isn't in the group yet.
        follower.setPrivate(player.isPrivate)
        // A song's own start and end rest meanwhile.
        AdjustState.shared.editTrim(of: nil)
        player.startSync(self)
        if changes == nil {
            changes = player.addChangeHandler { [weak self] change in
                if change == .queue { self?.sendQueueSoon() }
            }
        }
        follower.begin(room, delayMs: delayMs, own: own)
    }

    /// An order couldn't be sent: no hub. This iPhone goes on by itself, with what was asked.
    func disconnected() {
        guard follower.isActive else { return }
        let play = wantedToPlay
        follower.lost()
        if play { player.resume() }
    }

    // MARK: The queue, both ways

    private var repeatName: String {
        switch player.repeatMode {
        case .off: "off"
        case .all: "all"
        case .one: "one"
        }
    }

    private static func mode(_ name: String) -> RepeatMode {
        switch name {
        case "all": .all
        case "one": .one
        default: .off
        }
    }

    private static func key(_ track: Track) -> String { track.extra["substituteFor"] ?? track.id }
    private static func key(_ track: HubTrack) -> String { track.extra?["substituteFor"] ?? "\(track.provider):\(track.id)" }

    private func remember(_ queue: [HubTrack]) {
        known = Dictionary(queue.map { (Self.key($0), $0) }, uniquingKeysWith: { first, _ in first })
    }

    /// The part of the queue the others get, as the hub knows its songs, and the place of `index` in it.
    private func songs(around index: Int) -> ([HubTrack], Int) {
        let window = SyncWindow.of(count: player.queue.count, index: index)
        return (player.queue[window].map { entry in
            var song = known[Self.key(entry.track)] ?? HubTrack(entry.track).withinLimits()
            song.origin = entry.part.origin
            return song
        }, index - window.lowerBound)
    }

    /// The group's songs as this player's, with those of a long queue here that the others don't have, and what they are in
    /// the group's queue.
    private func whole(_ queue: [HubTrack], _ index: Int) -> ([Track], Int, [String?]) {
        let songs = queue.map { Track(hub: $0) ?? Self.unknown($0) }, origins = queue.map(\.origin)
        let mine = player.queue
        remember(queue)
        guard mine.count > SyncWindow.max, let at = player.currentIndex, mine.contains(where: { known[Self.key($0.track)] != nil }) else { return (songs, index, origins) }
        let window = SyncWindow.of(count: mine.count, index: at)
        return (mine[..<window.lowerBound].map(\.track) + songs + mine[window.upperBound...].map(\.track), window.lowerBound + index,
                Array(repeating: nil, count: window.lowerBound) + origins)
    }

    /// A song of a service this app doesn't know: it keeps its place, and doesn't play here.
    private static func unknown(_ track: HubTrack) -> Track {
        Track(providerID: track.id, provider: .youtubeMusic, title: track.title, artists: track.artists.map { ArtistRef(id: $0.id, name: $0.name) },
              duration: track.durationMs.map { Double($0) / 1000 }, isPlayable: false, extra: ["substituteFor": key(track)])
    }

    private func sendQueueSoon() {
        queueSoon?.cancel()
        queueSoon = Task { [weak self] in
            try? await Task.sleep(for: .milliseconds(400))
            guard !Task.isCancelled, let self, self.follower.isActive, let index = self.player.currentIndex else { return }
            // A song that was just picked goes out with its own queue.
            if self.follower.isAsking { return self.sendQueueSoon() }
            let (songs, at) = self.songs(around: index)
            self.follower.localQueue(songs, index: at, repeat: self.repeatName)
        }
    }
}

// MARK: - What the group asks of the player

extension SyncPlayer: SyncPlaying {
    func load(_ queue: [HubTrack], index: Int, positionMs: Double, plays: Bool, repeat: String) {
        wantedToPlay = false
        let (songs, at, origins) = whole(queue, index)
        player.syncLoad(songs, at: at, position: positionMs / 1000, plays: plays, repeatMode: Self.mode(`repeat`), origins: origins)
    }

    func setQueue(_ queue: [HubTrack], index: Int, repeat: String) {
        let (songs, at, origins) = whole(queue, index)
        player.syncQueue(songs, at: at, repeatMode: Self.mode(`repeat`), origins: origins)
    }

    func cue(positionMs: Double, plays: Bool) {
        wantedToPlay = false
        player.syncCue(at: positionMs / 1000, plays: plays)
    }

    func start(positionMs: Double, inMs: Double) { player.syncStart(at: positionMs / 1000, in: inMs / 1000) }
    var positionMs: Double? { player.syncPosition.map { $0 * 1000 } }
    func bend(_ rate: Double) { player.syncBend(rate) }

    func nudge(_ ms: Double) {
        // Never asked: this player bends (`SyncLimits.bends`).
    }

    func left(pause: Bool) {
        queueSoon?.cancel()
        if let changes { player.removeChangeHandler(changes) }
        changes = nil
        player.endSync(pause: pause)
        onEnded?()
    }
}

// MARK: - What the player tells the group

extension SyncPlayer: SyncGate {
    var extends: Bool { follower.isLead }
    var isPrivate: Bool { follower.isPrivate }
    var plays: Bool { follower.plays }

    func starts(_ index: Int, position: TimeInterval, plays: Bool, atEnd: Bool) {
        wantedToPlay = false
        let (songs, at) = songs(around: index)
        follower.localStarted(songs, index: at, positionMs: position * 1000, plays: plays, repeat: repeatName, atEnd: atEnd)
        remember(songs)
    }

    func loaded() {
        if let playing = player.current, playing.extra["substituteFor"] != nil, let wanted = known[Self.key(playing)], wanted.id != playing.providerID,
           let length = wanted.durationMs, length > 0, let own = player.duration, abs(own * 1000 - Double(length)) > Self.otherVersionMs {
            return player.syncRefuse(OtherVersionError())
        }
        follower.loaded()
    }

    func failed(_ error: (any Error)?) {
        let reason: String
        switch error {
        case is NotTimedError: reason = player.current?.isPlayable == false ? HubSyncReason.service : HubSyncReason.notTimed
        case is OtherVersionError: reason = HubSyncReason.otherVersion
        case let error as ProviderError where error == .notSignedIn: reason = HubSyncReason.service
        default: reason = HubSyncReason.failed
        }
        follower.failed(reason)
    }

    func resumes() {
        wantedToPlay = true
        follower.localResumed()
    }

    func paused() {
        wantedToPlay = false
        follower.localPaused()
    }

    func seeks(to position: TimeInterval) {
        wantedToPlay = false
        follower.localSeeked(position * 1000)
    }

    func queueEnded(sleeps: Bool) { follower.localEnded(sleeps: sleeps) }
    func stopped() { follower.leave() }
}
