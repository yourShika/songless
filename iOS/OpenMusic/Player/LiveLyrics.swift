import OpenMusicCore
import SwiftUI

extension AppModel {
    /// Lyrics on the Lock Screen: publishes Now Playing again whenever the sung line changes (`NowPlayingCenter.lyricLine`),
    /// and fetches the song's lyrics when they aren't here yet. Runs as long as the app does; it only looks twice a
    /// second, and only while the setting is on and music plays. Otherwise it waits for the player (`PlayerWake`).
    ///
    /// It asks for a song's lyrics once (as Windows and Android do): lyrics that can't be had (an error, no connection)
    /// aren't asked for again every 0.4 s for as long as the song plays, at the service and at the other devices. Now
    /// Playing still asks when it opens.
    func followLiveLyrics() async {
        var shown: String?
        var asked: String?
        let wake = PlayerWake(player)
        defer { wake.end() }
        while !Task.isCancelled {
            let on = lockScreenLyrics && player.state == .playing
            // Paused: until the player changes (Play, another song); the setting is looked at again in a minute at the latest.
            if on {
                try? await Task.sleep(for: .milliseconds(400))
            } else if player.state == .playing {
                try? await Task.sleep(for: .seconds(2))
            } else {
                await wake.wait(upTo: 60)
            }
            guard lockScreenLyrics, player.state == .playing, let track = player.current else {
                if shown != nil {
                    shown = nil
                    playback.nowPlaying.republish()
                }
                continue
            }
            if asked != track.id, !knowsLyrics(track) {
                asked = track.id
                await prefetchLyrics(track)
            }
            let line = (cachedLyrics(track) ?? nil)?.liveLine(at: player.currentTime)
            if line != shown {
                shown = line
                playback.nowPlaying.republish()
            }
        }
    }
}
