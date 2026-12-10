import Foundation
import OpenMusicCore
import SpotifyKit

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
                player.mergePlays(plays)
            } catch {
                diag("spotify", "recently played for History: \(error.localizedDescription)")
            }
        }
    }
}
