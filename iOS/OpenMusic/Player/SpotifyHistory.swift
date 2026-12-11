import Foundation
import OpenMusicCore
import SpotifyKit

/// What the listener took out of History stays out: Spotify's recently played would bring it back otherwise.
enum HistoryForgetting {
    private static let clearedKey = "history.clearedAt"
    private static let forgottenKey = "history.forgotten"

    static func forget(_ entries: [PlayedTrack]) {
        var ids = UserDefaults.standard.stringArray(forKey: forgottenKey) ?? []
        ids.append(contentsOf: entries.map(key))
        UserDefaults.standard.set(Array(ids.suffix(300)), forKey: forgottenKey)
    }

    static func forgetAll() {
        UserDefaults.standard.set(Date().timeIntervalSince1970, forKey: clearedKey)
        UserDefaults.standard.removeObject(forKey: forgottenKey)
    }

    static func isForgotten(_ play: PlayedTrack) -> Bool {
        if play.playedAt.timeIntervalSince1970 <= UserDefaults.standard.double(forKey: clearedKey) { return true }
        // History keeps one entry per song (its last play), so taking it out forgets the song's plays up to then, and
        // 10 minutes after: Spotify's time of a play can differ from ours by a few minutes. A later play brings it back.
        // The same rule as Windows' HistoryForgetting (a backup carries the list from one to the other).
        let ids = UserDefaults.standard.stringArray(forKey: forgottenKey) ?? []
        return ids.contains { id in
            let parts = id.split(separator: "@")
            guard parts.count == 2, String(parts[0]) == play.track.id, let at = Double(parts[1]) else { return false }
            return play.playedAt.timeIntervalSince1970 <= at + 600
        }
    }

    private static func key(_ play: PlayedTrack) -> String { "\(play.track.id)@\(play.playedAt.timeIntervalSince1970)" }
}

extension AppModel {
    private static var lastSpotifyBackfill: Date?

    /// Adds Spotify's recently played songs (with when they played) to History: the ones Spotify played while
    /// Songless was suspended or that ran on in Spotify on their own. At launch and on coming to the foreground, at
    /// most every two minutes.
    func backfillSpotifyHistory() {
        guard let spotify = providers.first(where: { $0.id == .spotify }) as? SpotifyProvider, spotify.isSignedIn else { return }
        if let last = Self.lastSpotifyBackfill, Date().timeIntervalSince(last) < 120 { return }
        Self.lastSpotifyBackfill = Date()
        Task {
            do {
                let plays = try await spotify.service.recentPlays(limit: 50)
                let kept = plays.filter { !HistoryForgetting.isForgotten($0) && !privateSession.covers($0.playedAt) }
                player.mergePlays(kept)
                playLog.merge(kept)
            } catch {
                diag("spotify", "recently played for History: \(error.localizedDescription)")
            }
        }
    }
}
