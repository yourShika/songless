import Testing
@testable import SonglessLogic

/// Where the songs of an album run on into each other (twin: CrossfadeStyle.KeepsTogether).
@Suite struct GaplessAlbumTests {
    private func song(_ number: Int?, disc: Int? = nil) -> Track {
        Track(providerID: "\(disc ?? 0)-\(number ?? 0)", provider: .spotify, title: "Song", album: AlbumRef(id: "album", title: "Album"),
              trackNumber: number, extra: disc.map { ["disc": "\($0)"] } ?? [:])
    }

    /// Whether they run on while the album plays in its order.
    private func runsOn(_ current: Track, _ next: Track) -> Bool {
        GaplessAlbum.keepsTogether(current, next, inOrder: true, repeating: false)
    }

    @Test func anAlbumInItsOrderRunsOn() {
        #expect(runsOn(song(3), song(4)))
        // One in between can't play.
        #expect(runsOn(song(3), song(5)))
        #expect(runsOn(song(12, disc: 1), song(1, disc: 2)))
    }

    /// An album started further down goes on with its front, Repeat All with its first song.
    @Test func fromItsEndBackToItsFrontItDoesnt() {
        #expect(!runsOn(song(12), song(1)))
        #expect(!runsOn(song(12), song(2)))
        #expect(!runsOn(song(12, disc: 1), song(1, disc: 1)))
        #expect(!runsOn(song(5, disc: 2), song(1, disc: 1)))
        #expect(!runsOn(song(5, disc: 2), song(9, disc: 1)))
        // Only one says its disc: the numbers decide.
        #expect(!runsOn(song(12, disc: 1), song(1)))
    }

    @Test func withoutNumbersNobodyKnows() {
        #expect(runsOn(song(nil), song(nil)))
        #expect(runsOn(song(12), song(nil)))
        #expect(runsOn(song(nil), song(1)))
    }

    @Test func inAMixOnlyNeighboursRunOn() {
        #expect(GaplessAlbum.keepsTogether(song(3), song(4), inOrder: false, repeating: false))
        #expect(!GaplessAlbum.keepsTogether(song(4), song(3), inOrder: false, repeating: false))
        #expect(!GaplessAlbum.keepsTogether(song(3), song(5), inOrder: false, repeating: false))
    }
}
