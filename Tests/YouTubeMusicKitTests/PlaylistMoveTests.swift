import Foundation
import OpenMusicCore
import Testing
@testable import YouTubeMusicKit

/// Edit Order on YouTube Music: the moved entry goes in front of the entry that follows it at its new place.
@Suite struct PlaylistMoveTests {
    private func entry(_ videoId: String, _ setId: String) -> Track {
        Track(providerID: videoId, provider: .youtubeMusic, title: videoId, extra: ["setVideoId": setId])
    }

    private var entries: [Track] { [entry("a", "s1"), entry("b", "s2"), entry("c", "s3"), entry("d", "s4")] }

    @Test func downGoesBeforeTheNextOneAfterItsPlace() throws {
        // a b c d, a → index 2: b c a d, so a goes before d.
        #expect(try YouTubeMusicProvider.moveEdit(of: entries[0], from: 0, to: 2, entries: entries) == .move(setVideoId: "s1", before: "s4"))
    }

    @Test func upGoesBeforeTheOneItReplaces() throws {
        // a b c d, d → index 1: a d b c, so d goes before b.
        #expect(try YouTubeMusicProvider.moveEdit(of: entries[3], from: 3, to: 1, entries: entries) == .move(setVideoId: "s4", before: "s2"))
        #expect(try YouTubeMusicProvider.moveEdit(of: entries[2], from: 2, to: 0, entries: entries) == .move(setVideoId: "s3", before: "s1"))
    }

    @Test func toTheEndHasNoSuccessor() throws {
        #expect(try YouTubeMusicProvider.moveEdit(of: entries[1], from: 1, to: 3, entries: entries) == .move(setVideoId: "s2", before: nil))
    }

    @Test func aChangedPlaylistMovesNothing() {
        #expect(throws: PlaylistEditError.changed) {
            try YouTubeMusicProvider.moveEdit(of: entries[1], from: 0, to: 2, entries: entries)
        }
        #expect(throws: PlaylistEditError.changed) {
            try YouTubeMusicProvider.moveEdit(of: entries[0], from: 0, to: 9, entries: entries)
        }
    }
}
