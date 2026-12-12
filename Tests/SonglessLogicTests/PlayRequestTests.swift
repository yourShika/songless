import Foundation
import Testing
@testable import SonglessLogic

/// What a spoken or linked request starts with, and when its action may end.
@Suite struct PlayRequestTests {
    private func song(_ id: String) -> Track { Track(providerID: id, provider: .spotify, title: id) }

    @Test func likedSongsFromThePhone() {
        // Known in full: nothing is asked, with or without a connection.
        for online in [true, false] {
            let start = LikedStart([(.spotify, [song("a"), song("b")], true), (.youtubeMusic, [], true)], online: online)
            #expect(start.songs.map(\.providerID) == ["a", "b"])
            #expect(start.ask.isEmpty)
            #expect(!start.isCutOff)
        }
    }

    @Test func likedSongsNotKnownYet() {
        // A few likes made here aren't the list: the service is asked.
        let online = LikedStart([(.spotify, [song("a")], false), (.soundcloud, [song("b")], true)], online: true)
        #expect(online.songs.map(\.providerID) == ["b"])
        #expect(online.ask == [.spotify])
        // Offline they have to do.
        let offline = LikedStart([(.spotify, [song("a")], false)], online: false)
        #expect(offline.songs.map(\.providerID) == ["a"])
        #expect(offline.ask.isEmpty)
        #expect(!offline.isCutOff)
        #expect(LikedStart([(.spotify, [], false)], online: false).isCutOff)
        #expect(!LikedStart([], online: false).isCutOff)
    }

    @Test func waitsUntilItSounds() {
        var wait = SoundWait()
        #expect(wait.isOver(.loads, after: 0) == false)
        #expect(wait.isOver(.loads, after: 8) == false)
        #expect(wait.isOver(.plays, after: 8.2) == true)
    }

    @Test func aPausedPlayerIsNotDone() {
        // The song from before is still paused when the action looks for the first time.
        var wait = SoundWait()
        #expect(wait.isOver(.quiet, after: 0) == false)
        #expect(wait.isOver(.loads, after: 0.2) == false)
        // It loaded and is quiet again: it was paused, or it failed.
        #expect(wait.isOver(.quiet, after: 1) == true)
    }

    @Test func givesUp() {
        var quiet = SoundWait()
        #expect(quiet.isOver(.quiet, after: SoundWait.grace) == true)
        var loading = SoundWait()
        #expect(loading.isOver(.loads, after: SoundWait.limit) == true)
    }
}
