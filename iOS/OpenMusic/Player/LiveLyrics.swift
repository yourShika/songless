import OpenMusicCore
import SwiftUI

extension AppModel {
    /// Lyrics on the Lock Screen: publishes Now Playing again whenever the sung line changes (`NowPlayingCenter.lyricLine`),
    /// and fetches the song's lyrics when they aren't here yet. Runs as long as the app does; it only looks twice a
    /// second, and only while the setting is on and music plays.
    ///
    /// It asks for a song's lyrics once (as Windows and Android do): lyrics that can't be had (an error, no connection)
    /// aren't asked for again every 0.4 s for as long as the song plays, at the service and at the other devices. Now
    /// Playing still asks when it opens.
    func followLiveLyrics() async {
        var shown: String?
        var asked: String?
        while !Task.isCancelled {
            let on = lockScreenLyrics && player.state == .playing
            try? await Task.sleep(for: .milliseconds(on ? 400 : 2000))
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
