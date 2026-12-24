import Foundation
import Testing
@testable import SonglessLogic

/// Plays of own files after a version from before them was here: it leaves them out of the play log. The Windows twin is in
/// PlayRemovalsTests.cs.
@Suite struct OwnPlaysTests {
    private func play(_ id: String, _ provider: ProviderID, _ at: Double) -> PlayRecord {
        PlayRecord(track: Track(providerID: id, provider: provider, title: "Testton"), at: Date(timeIntervalSince1970: at), seconds: 180)
    }

    @Test func playsOfOwnFilesComeBackFromTheLogThatWasPutAside() throws {
        let old = [play("a", .local, 1000), play("1", .youtubeMusic, 2000), play("a", .local, 3000), play("b", .local, 4000)]
        // The older version kept one, the listener took one out there, and heard one more.
        let log = [play("a", .local, 1010), play("2", .youtubeMusic, 3500)]
        var removals = PlayRemovals()
        removals.remove([old[3]])
        let all = try #require(PlayRecord.withOwn(from: old, log, removals))
        #expect(all.map(\.id) == ["local:a@1010", "local:a@3000", "youtubeMusic:2@3500"])
        #expect(PlayRecord.withOwn(from: old, all, removals) == nil)
    }
}
