import Foundation
import Testing
@testable import SonglessLogic

/// The pause after YouTube's "confirm you're not a bot": what counts, one probe per interval while it runs, the first
/// answer ending it, and stand-ins taking over playback. One suite, run in order: the pause is shared state.
@Suite(.serialized) struct YouTubeBotCheckTests {
    init() {
        YouTubeBotCheck.noteAnswered()
        YouTubeBotCheck.standInsPlay = false
    }

    @Test func onlyTheBotCheckCounts() {
        #expect(YouTubeBotCheck.isBotCheck("Sign in to confirm you're not a bot"))
        #expect(YouTubeBotCheck.isBotCheck("SIGN IN TO CONFIRM YOU’RE NOT A BOT. This helps protect our community"))
        #expect(!YouTubeBotCheck.isBotCheck("Video unavailable"))
        #expect(!YouTubeBotCheck.note("This video is private"))
        #expect(!YouTubeBotCheck.isPaused)
        #expect(YouTubeBotCheck.pausedUntil == nil)
    }

    @Test func theBotCheckPausesAndTheFirstAnswerEndsIt() throws {
        let before = Date()
        #expect(YouTubeBotCheck.note("Sign in to confirm you're not a bot"))
        #expect(YouTubeBotCheck.isPaused)
        let until = try #require(YouTubeBotCheck.pausedUntil)
        #expect(until >= before.addingTimeInterval(YouTubeBotCheck.pause - 1))
        #expect(until <= Date().addingTimeInterval(YouTubeBotCheck.pause + 1))
        // While paused, one lookup may ask YouTube's player; the next ones wait for the probe interval.
        #expect(YouTubeBotCheck.mayAskPlayer())
        #expect(!YouTubeBotCheck.mayAskPlayer())
        YouTubeBotCheck.noteAnswered()
        #expect(!YouTubeBotCheck.isPaused)
        #expect(YouTubeBotCheck.mayAskPlayer())
        #expect(YouTubeBotCheck.mayAskPlayer())
    }

    @Test func songlessOwnRefusalsDontStartThePause() {
        let quiet = "Sign in to confirm you're not a bot (\(YouTubeBotCheck.quietMarker))"
        #expect(YouTubeBotCheck.note(quiet))
        #expect(!YouTubeBotCheck.isPaused)
    }

    @Test func standInsPlayOnlyWhenAllowedAfterARefusal() {
        YouTubeBotCheck.notePlayerRefusal()
        #expect(!YouTubeBotCheck.skipsPlayer)
        YouTubeBotCheck.standInsPlay = true
        #expect(YouTubeBotCheck.skipsPlayer)
        YouTubeBotCheck.noteAnswered()
        #expect(!YouTubeBotCheck.skipsPlayer)
        YouTubeBotCheck.standInsPlay = false
    }
}

/// The models' JSON: the same files the Windows app's wire tests read (windows/tests/OpenMusic.Core.Tests/Fixtures).
@Suite struct ModelWireTests {
    @Test func aFullTrack() throws {
        let track = try JSONDecoder().decode(Track.self, from: fixture("track-full"))
        #expect(track.id == "youtubeMusic:dQw4w9WgXcQ")
        #expect(track.artists.map(\.name) == ["Rick Astley", "Guest"])
        #expect(track.artists[1].id == nil)
        #expect(track.album?.id == "MPREb_abc")
        #expect(track.duration == 213.5)
        #expect(track.isExplicit && track.isPlayable)
        #expect(track.trackNumber == 1)
        #expect(track.extra == ["setVideoId": "56B44F6D10557CC6"])
        #expect(track.artistLine == "Rick Astley, Guest")
        // The smallest rendition wide enough, else the largest known.
        #expect(track.artwork?.url(minPixels: 100)?.absoluteString == "https://lh3.googleusercontent.com/abc=w120-h120")
        #expect(track.artwork?.url(minPixels: 500)?.absoluteString == "https://lh3.googleusercontent.com/abc=w120-h120")
        #expect(track.webURL?.absoluteString == "https://music.youtube.com/watch?v=dQw4w9WgXcQ")
        #expect(try JSONDecoder().decode(Track.self, from: JSONEncoder().encode(track)) == track)
    }

    @Test func aMinimalTrack() throws {
        let track = try JSONDecoder().decode(Track.self, from: fixture("track-minimal"))
        #expect(track.provider == .spotify)
        #expect(track.artists.isEmpty && track.album == nil && track.duration == nil && track.artwork == nil)
        #expect(track.webURL?.absoluteString == "https://open.spotify.com/track/4uLU6hMCjMI75M1A2tKUQC")
    }

    @Test func aStandInSharesTheOriginalsPage() {
        let standIn = song("Song", "Artist", provider: .youtubeMusic, id: "yt", extra: ["substituteFor": "spotify:abc"])
        #expect(standIn.webURL?.absoluteString == "https://open.spotify.com/track/abc")
        // A SoundCloud page comes with the song; an http one isn't used.
        #expect(song("S", provider: .soundcloud, extra: [WebLink.key: "https://soundcloud.com/a/b"]).webURL?.absoluteString == "https://soundcloud.com/a/b")
        #expect(song("S", provider: .soundcloud, extra: [WebLink.key: "http://soundcloud.com/a/b"]).webURL == nil)
    }
}
