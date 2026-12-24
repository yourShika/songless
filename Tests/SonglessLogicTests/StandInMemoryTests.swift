import Foundation
import Testing
@testable import SonglessLogic

/// What is remembered about copies, and how it goes again. (The clock is the whole suite's.)
@Suite(.serialized) struct StandInMemoryTests {
    private func song(_ id: String) -> String { "soundcloud:memory-" + id }

    @Test func noCopyIsForgottenAfterHalfAnHour() {
        let start = Date()
        defer { StandInMemory.now = { Date() } }
        StandInMemory.now = { start }
        StandInMemory.noteNone(song("a"), on: .youtubeMusic)
        StandInMemory.now = { start.addingTimeInterval(29 * 60) }
        #expect(StandInMemory.hasNone(song("a"), on: .youtubeMusic))
        #expect(!StandInMemory.hasNone(song("a"), on: .soundcloud))
        #expect(!StandInMemory.hasNone(song("b"), on: .youtubeMusic))
        StandInMemory.now = { start.addingTimeInterval(31 * 60) }
        #expect(!StandInMemory.hasNone(song("a"), on: .youtubeMusic))
    }

    @Test func aTapForgetsOneSong() {
        StandInMemory.noteNone(song("c"), on: .youtubeMusic)
        StandInMemory.noteNone(song("d"), on: .youtubeMusic)
        StandInMemory.noteBroken("youtubeMusic:memory-copy", for: song("c"))
        StandInMemory.forget(song("c"))
        #expect(!StandInMemory.hasNone(song("c"), on: .youtubeMusic))
        #expect(!StandInMemory.isBroken("youtubeMusic:memory-copy"))
        #expect(StandInMemory.hasNone(song("d"), on: .youtubeMusic))
    }

    @Test func aBrokenCopyIsLeftOut() {
        let own = Track(providerID: "memory-e", provider: .soundcloud, title: "Quiet Harbour", artists: [ArtistRef(name: "Lena Fuchs")], duration: 200)
        func hit(_ id: String) -> Track {
            var hit = own
            hit.providerID = id
            hit.provider = .youtubeMusic
            hit.extra["musicVideoType"] = "MUSIC_VIDEO_TYPE_ATV"
            return hit
        }
        let hits = [hit("memory-1"), hit("memory-2")]
        #expect(StandInRules.best(hits, for: own)?.providerID == "memory-1")
        StandInMemory.noteBroken(hits[0].id, for: own.id)
        #expect(StandInRules.best(hits, for: own)?.providerID == "memory-2")
        StandInMemory.noteBroken(hits[1].id, for: own.id)
        #expect(StandInRules.best(hits, for: own) == nil)
        StandInMemory.forget(own.id)
        #expect(StandInRules.best(hits, for: own)?.providerID == "memory-1")
    }

    @Test func aDownloadThatHoldsAnotherVersion() {
        let own = Track(providerID: "memory-f", provider: .spotify, title: "Quiet Harbour", artists: [ArtistRef(name: "Lena Fuchs")], duration: 200)
        func saved(_ title: String, id: String = "memory-f1", said: String? = nil) -> DownloadedSong {
            var copy = Track(providerID: id, provider: .youtubeMusic, title: title, artists: own.artists, duration: 200)
            copy.extra["substituteTitle"] = said
            return DownloadedSong(track: own, source: copy, file: "a.m4a", bytes: 1)
        }
        #expect(!saved("Quiet Harbour").holdsAnotherVersion)
        #expect(!saved("Quiet Harbour (Official Audio)").holdsAnotherVersion)
        #expect(saved("Quiet Harbour (8D Audio)").holdsAnotherVersion)
        // Kept under the song's title: its own one tells.
        #expect(saved("Quiet Harbour", said: "Quiet Harbour (Sped Up)").holdsAnotherVersion)
        #expect(!DownloadedSong(track: own, source: nil, file: "a.m4a", bytes: 1).holdsAnotherVersion)
        // The one the listener chose is right, whatever it is.
        let chosen = saved("Quiet Harbour (8D Audio)", id: "memory-f2")
        StandInChoices.set(chosen.source, for: own.id)
        defer { StandInChoices.set(nil, for: own.id) }
        #expect(!chosen.holdsAnotherVersion)
    }
}
