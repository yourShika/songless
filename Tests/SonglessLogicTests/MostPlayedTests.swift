import Foundation
import Testing
@testable import SonglessLogic

@Suite struct MostPlayedTests {
    private let now = Date(timeIntervalSince1970: 1_790_000_000)

    private func play(_ id: String, _ artist: String?, artistID: String? = nil, daysAgo: Double) -> PlayRecord {
        let track = Track(providerID: id, provider: .spotify, title: "Song \(id)", artists: artist.map { [ArtistRef(id: artistID, name: $0)] } ?? [])
        return PlayRecord(track: track, at: now.addingTimeInterval(-daysAgo * 86400), seconds: 180)
    }

    @Test func countsTheLastYear() {
        let log = [
            play("a", "Queen", daysAgo: 400), play("a", "Queen", daysAgo: 399),
            play("b", "Sanah", daysAgo: 30), play("b", "sanah", artistID: "s1", daysAgo: 20), play("b", "Sanah", daysAgo: 10),
            play("c", "Queen", daysAgo: 9), play("d", "Queen", daysAgo: 8),
            play("e", "Once", daysAgo: 1), play("f", nil, daysAgo: 2), play("f", nil, daysAgo: 1),
        ]
        let most = MostPlayed(log, now: now, artists: 5, songs: 5)
        #expect(most.artists.map(\.name) == ["Sanah", "Queen"])
        #expect(most.artists.first?.artistID == "s1")
        #expect(most.artists.map(\.plays) == [3, 2])
        #expect(most.songs.map(\.providerID) == ["b", "f"])
        #expect(MostPlayed(log, now: now, artists: 1, songs: 1).artists.count == 1)
        #expect(MostPlayed([], now: now, artists: 5, songs: 5).songs.isEmpty)
    }

    @Test func spokenNamesAreSaidOnce() {
        let names = ["Road Trip", "Queen", "", "road trip!", "Queen", String(repeating: "x", count: 61), "Sanah"]
        #expect(SpokenNames.pick(names, limit: 10) == [0, 1, 6])
        #expect(SpokenNames.pick(names, limit: 1) == [0])
    }
}
