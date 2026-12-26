import Foundation
import Testing
@testable import SonglessLogic

/// The pause after YouTube's "confirm you're not a bot": what counts, one probe per interval while it runs, the first
/// answer ending it, and stand-ins taking over playback. One suite, run in order: the pause is shared state.
@Suite(.serialized) struct YouTubeBotCheckTests {
    init() {
        YouTubeBotCheck.reset()
        YouTubeBotCheck.now = { Date() }
        YouTubeRequests.reset()
        YouTubeBotCheck.standInsPlay = false
    }

    /// A clock the test moves.
    private final class Clock: @unchecked Sendable {
        var now = Date(timeIntervalSince1970: 1_765_000_000)
        init() { YouTubeBotCheck.now = { self.now } }
        func pass(_ minutes: Double) { now += minutes * 60 }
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
        // The refused request was a try itself: the next one waits.
        #expect(!YouTubeBotCheck.mayAskPlayer())
        YouTubeBotCheck.noteAnswered()
        #expect(!YouTubeBotCheck.isPaused)
        #expect(YouTubeBotCheck.mayAskPlayer())
        #expect(YouTubeBotCheck.mayAskPlayer())
    }

    @Test func triesComeFurtherAndFurtherApart() {
        let clock = Clock()
        YouTubeBotCheck.note("not a bot")
        for wait in [3.0, 6, 12, 24, 30, 30] {
            clock.pass(wait - 1)
            #expect(!YouTubeBotCheck.mayAskPlayer())
            clock.pass(1)
            #expect(!YouTubeBotCheck.mayAskPlayer(userInitiated: false))
            #expect(YouTubeBotCheck.mayAskPlayer())
            #expect(!YouTubeBotCheck.mayAskPlayer())
            YouTubeBotCheck.note("not a bot")
        }
        clock.pass(60)
        #expect(!YouTubeBotCheck.isPaused)
        #expect(YouTubeBotCheck.mayAskPlayer())
    }

    @Test func thePauseOutlivesTheApp() throws {
        let clock = Clock()
        YouTubeBotCheck.note("not a bot")
        let saved = try JSONDecoder().decode(YouTubeBotCheck.Saved.self, from: JSONEncoder().encode(YouTubeBotCheck.saved))
        YouTubeBotCheck.reset()
        clock.pass(2)
        YouTubeBotCheck.restore(saved)
        #expect(YouTubeBotCheck.isPaused)
        #expect(YouTubeBotCheck.extrasAreResting)
        #expect(!YouTubeBotCheck.mayAskPlayer())
        clock.pass(1)
        #expect(YouTubeBotCheck.mayAskPlayer())
        // Over meanwhile, or from a clock that ran ahead: nothing to take up.
        YouTubeBotCheck.reset()
        clock.pass(180)
        YouTubeBotCheck.restore(saved)
        #expect(!YouTubeBotCheck.isPaused)
        clock.pass(-2 * 24 * 60)
        YouTubeBotCheck.restore(saved)
        #expect(!YouTubeBotCheck.isPaused)
        #expect(!YouTubeBotCheck.extrasAreResting)
    }

    /// Fixtures/own-matching.json, requests: what the listener's own files are shares a Canvas's budget.
    @Test func ownSongsAndCanvasShareABudget() throws {
        struct Cases: Decodable {
            struct Step: Decodable { var at: Double, kind: String, asks: Int, granted: Int }
            struct Case: Decodable { var name: String, steps: [Step] }
            var requests: [Case]
        }
        let kinds: [String: YouTubeExtra] = ["canvas": .canvas, "listBeats": .listBeats, "ownSongs": .ownSongs]
        for c in try JSONDecoder().decode(Cases.self, from: fixture("own-matching")).requests {
            YouTubeRequests.reset()
            let start = Date(timeIntervalSince1970: 1_798_000_000)
            for step in c.steps {
                YouTubeBotCheck.now = { start.addingTimeInterval(step.at) }
                let kind = try #require(kinds[step.kind])
                #expect((0..<step.asks).filter { _ in YouTubeRequests.tryExtra(kind) }.count == step.granted, "\(c.name), \(step.at) s")
            }
        }
    }

    /// Choose Canvas asks a second time only for its own first words, only when they gave no video of the song, and only while
    /// the budget has room (C#: `CanvasSearchTests`).
    @Test func theCanvasChooserAsksAgainOnlyWhenTheSongWasNotFound() async throws {
        func video(_ id: String, _ title: String, _ artist: String, _ duration: Double = 200) -> Track {
            Track(providerID: id, provider: .youtubeMusic, title: title, artists: [ArtistRef(name: artist)], duration: duration, isPlayable: true,
                  extra: ["musicVideoType": "MUSIC_VIDEO_TYPE_OMV"])
        }
        let song = video("song", "Nova Hale - Midnight Train", "Big Harbor Records")
        let first = "Nova Hale Midnight Train Big Harbor Records", second = "Nova Hale Midnight Train"
        let other = video("other", "Nova Hale - Paper Boats", "Nova Hale")
        let live = video("live", "Nova Hale - Midnight Train (Live)", "Nova Hale", 260)
        let right = video("right", "Midnight Train", "Nova Hale")
        var asked: [String] = []
        func ask(_ wanted: String, isWanted: Bool = true, _ answer: (String) throws -> [Track]) async throws -> [String] {
            try await CanvasMatching.search(wanted, for: song, isWanted: { isWanted }) { query in
                asked.append(query)
                return try answer(query)
            }.map(\.providerID)
        }
        #expect(try await ask(first) { $0 == first ? [other] : [other, right] } == ["right", "other"])
        #expect(asked == [first, second])
        // Typed words, or a chip's, are searched for once.
        asked = []
        #expect(try await ask(first + " AMV") { _ in [other] } == ["other"])
        // A concert of the song is a video of it.
        #expect(try await ask(first) { _ in [other, live] } == ["live", "other"])
        // Closed meanwhile.
        _ = try await ask(first, isWanted: false) { _ in [other] }
        #expect(asked == [first + " AMV", first, first])
        // The second fails: the first answer shows.
        #expect(try await ask(first) { if $0 != first { throw CancellationError() }; return [other] } == ["other"])
        // Nothing extra after a bot check.
        asked = []
        YouTubeBotCheck.note("Sign in to confirm you're not a bot")
        _ = try await ask(first) { _ in [other] }
        #expect(asked == [first])
    }

    @Test func extrasHaveABudget() {
        let clock = Clock()
        #expect((0..<20).filter { _ in YouTubeRequests.tryExtra(.canvas) }.count == YouTubeRequests.extrasShort)
        // Each kind has its own.
        #expect(YouTubeRequests.tryExtra(.listBeats))
        clock.pass(11)
        #expect(YouTubeRequests.tryExtra(.canvas))
        // Much is asked anyway: no room.
        for _ in 0..<YouTubeRequests.busyShort { YouTubeRequests.note("player") }
        #expect(!YouTubeRequests.tryExtra(.canvas))
        #expect(YouTubeRequests.summary.hasPrefix("60 requests in 10 min (player 60)"))
        clock.pass(11)
        #expect(YouTubeRequests.tryExtra(.canvas))
    }

    @Test func extrasRestAfterARefusalEvenWhenSongsPlayAgain() {
        let clock = Clock()
        YouTubeBotCheck.note("not a bot")
        YouTubeBotCheck.noteAnswered()
        #expect(!YouTubeBotCheck.isPaused)
        #expect(!YouTubeRequests.tryExtra(.canvas))
        clock.pass(121)
        #expect(YouTubeRequests.tryExtra(.canvas))
        YouTubeBotCheck.noteWarning()
        #expect(!YouTubeBotCheck.isPaused)
        #expect(!YouTubeRequests.tryExtra(.canvas))
    }

    @Test func downloadsTakeTurns() {
        let clock = Clock()
        #expect(YouTubeRequests.takeDownloadTurn() == 0)
        #expect(YouTubeRequests.takeDownloadTurn() == YouTubeRequests.downloadGap)
        clock.pass(1)
        #expect(YouTubeRequests.takeDownloadTurn() == 0)
        clock.pass(-24 * 60)
        #expect(YouTubeRequests.takeDownloadTurn() == 0)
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
