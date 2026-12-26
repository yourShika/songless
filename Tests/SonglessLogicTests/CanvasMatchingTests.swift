import Foundation
import Testing
@testable import SonglessLogic

/// Which video becomes a song's Canvas: the cases the Windows tests read too.
struct CanvasMatchingTests {
    struct Song: Decodable {
        var id: String, title: String, artists: [String], duration: Double, provider: String, kind: String?

        var track: Track {
            Track(providerID: id, provider: ProviderID(rawValue: provider)!, title: title, artists: artists.map { ArtistRef(name: $0) },
                  duration: duration, isPlayable: true, extra: kind.map { ["musicVideoType": $0] } ?? [:])
        }
    }

    struct Case: Decodable {
        var name: String, song: Song, queries: [String], videos: [Song], picks: [String], sorted: [String]?
    }

    @Test func picksTheVideosThatFit() throws {
        for c in try JSONDecoder().decode([Case].self, from: fixture("canvas-matching")) {
            let song = c.song.track, videos = c.videos.map(\.track)
            #expect(CanvasMatching.queries(for: song) == c.queries, "\(c.name)")
            let (picks, rejected) = CanvasMatching.rank(videos, for: song)
            #expect(picks.map(\.video.providerID) == c.picks, "\(c.name): \(picks.map(\.why)) \(rejected.map { "\($0.video.providerID): \($0.why)" })")
            let sorted = CanvasMatching.sorted(videos, for: song)
            #expect(Array(sorted.prefix(picks.count)) == picks.map(\.video))
            #expect(sorted.count == videos.count)
            if let order = c.sorted { #expect(sorted.map(\.providerID) == order, "\(c.name)") }
        }
    }
}
