import Foundation
import OpenMusicCore
import SonglessHubKit

/// "Continue on Every Device": on until it's turned off.
nonisolated enum SessionFollows {
    static let key = "hub.sessionFollows"
    /// When this iPhone was last used for playback (hub time), kept between two runs.
    static let playedAtKey = "hub.playedAt"

    static var isOn: Bool { UserDefaults.standard.object(forKey: key) as? Bool ?? true }
}

/// The listening session goes with the listener (hub/PROTOCOL.md 9a; SessionKeeper in the C# apps): while nothing plays,
/// what was heard last on another device is ready here, paused, also when that device is off by now. A device paused from
/// here stays the one the buttons mean for a while.
extension HubSession {
    var hubNow: Int64 { client?.hubNow() ?? Int64(Date().timeIntervalSince1970 * 1000) }

    /// Notes whether the listener did something to what is loaded here.
    func noteUse() {
        guard let player = model?.player else { return }
        let before = clock.playedAt, now = hubNow
        guard let current = player.current else {
            if clock.cleared(now: now) { keepClock() }
            return
        }
        let moved = clock.seen(song: Self.key(current), queue: ownSongs(player), positionMs: Int64(player.currentTime * 1000),
                               isPlaying: player.isPlaying, now: now)
        // While it plays, now and then is enough.
        if moved, !player.isPlaying || now - (before ?? 0) > 15_000 { keepClock() }
    }

    private func keepClock() { UserDefaults.standard.set(clock.playedAt, forKey: SessionFollows.playedAtKey) }

    /// Takes over what was heard last on another device, when that was later than here.
    func followSession() {
        guard SessionFollows.isOn, let model, let client, client.connectionState == .connected, !model.player.isPlaying,
              !model.player.isPrivate, busyDevice == nil, !sync.isActive, party.state == nil else { return }
        // A pause a moment ago counts first.
        noteUse()
        holdTask?.cancel()
        holdTask = nil
        if let shown = controlled {
            guard !shown.plays, shown.device.id == selectedRemote else { return }
            let left = max(remoteSince, shown.state.playedAt ?? 0) + HubSessionFollow.holdsMs - hubNow
            if left > 0 {
                holdTask = Task { [weak self] in
                    try? await Task.sleep(for: .milliseconds(left + 500))
                    if !Task.isCancelled { self?.followSession() }
                }
                return
            }
            selectedRemote = nil
            // Its player is open here.
            if controlled != nil { return }
        }
        guard let source = HubSessionFollow.source(isPlaying: false, playedAt: clock.playedAt, others: client.states),
              let state = client.states[source], take(state) else { return }
        diag("hub", "going on here with what was heard on \(name(of: source))")
        schedulePublish()
    }

    /// Whether this is what is loaded here, where it stopped.
    func isHere(_ state: HubPlaybackState) -> Bool {
        guard let track = state.track, let player = model?.player, let current = player.current else { return false }
        return Self.key(current) == Self.key(track) && abs(Double(state.positionMs) / 1000 - player.currentTime) < 2
    }

    private func take(_ state: HubPlaybackState) -> Bool {
        guard let player = model?.player, let wanted = state.track, let at = state.playedAt,
              let track = Track(hub: wanted), unavailable(track) == nil else { return false }
        var songs = [wanted], index = 0
        if let told = state.queue, told.tracks.indices.contains(told.index), Self.key(told.tracks[told.index]) == Self.key(wanted) {
            (songs, index) = (told.tracks, told.index)
        }
        let position = Double(state.positionMs) / 1000
        let repeatMode: RepeatMode = switch state.repeat {
        case "all": .all
        case "one": .one
        case "off": .off
        default: player.repeatMode
        }
        if player.current != nil,
           let place = HubSessionFollow.place(in: player.queue.map { Self.key($0.track) }, of: songs.map(Self.key), index: index) {
            if place != player.currentIndex || abs(player.currentTime - position) > 1.5 {
                guard player.cue(nil, at: place, position: position, repeatMode: repeatMode) else { return false }
            }
        } else {
            // The songs this iPhone can play, around the one that was playing.
            var entries: [QueueEntry] = [], start = 0
            for (i, song) in songs.enumerated() {
                guard let t = i == index ? track : Track(hub: song), i == index || unavailable(t) == nil else { continue }
                if i == index { start = entries.count }
                entries.append(QueueEntry(track: t, origin: song.origin))
            }
            guard player.cue(entries, at: start, position: position, repeatMode: repeatMode) else { return false }
        }
        guard let current = player.current else { return false }
        clock.took(song: Self.key(current), queue: ownSongs(player), positionMs: Int64(player.currentTime * 1000), playedAt: at)
        keepClock()
        return true
    }

    private static func key(_ track: HubTrack) -> String { "\(track.provider):\(track.id)" }
    private static func key(_ track: Track) -> String { "\(track.provider.rawValue):\(track.providerID)" }

    /// The listener's own songs of the queue; what the radio adds isn't something they did.
    private func ownSongs(_ player: PlayerController) -> String {
        var hasher = Hasher()
        for entry in player.queue where !entry.isAutoplay { hasher.combine(Self.key(entry.track)) }
        return String(hasher.finalize())
    }
}
