import Foundation
import Testing
@testable import SonglessLogic

/// A converted playlist that broke off goes on where it stopped: no second playlist, no song twice, none left out.
@Suite struct PendingConversionTests {
    private func conversion(_ count: Int) -> PendingConversion {
        PendingConversion(source: "youtubeMusic:PL1", target: .spotify,
                          playlist: Playlist(providerID: "new", provider: .spotify, title: "Copy", isEditable: true),
                          tracks: (0..<count).map { song("S\($0)", "A", provider: .spotify, id: "s\($0)") }, date: utc("2026-12-12T10:00:00Z"))
    }

    @Test func goesThroughTheSongsInBatches() {
        var job = conversion(250)
        var sent: [String] = []
        while !job.isFinished {
            let batch = job.next(100)
            sent += batch.map(\.providerID)
            job.added(batch.count)
        }
        #expect(sent == (0..<250).map { "s\($0)" })
        #expect(job.done == 250 && job.next(100).isEmpty)
    }

    @Test func goesOnAfterABreakAndALaunch() throws {
        var job = conversion(250)
        job.added(job.next(100).count)
        // The second request failed; the app is closed and opened again.
        var later = try JSONDecoder().decode(PendingConversion.self, from: JSONEncoder().encode(job))
        #expect(later == job && later.done == 100)
        #expect(later.next(100).first?.providerID == "s100")
        // The service has only the first batch: that request is sent again.
        later.settle(count: 100, batch: 100)
        #expect(later.done == 100)
    }

    @Test func aRequestWithoutAnAnswerIsntSentTwice() {
        var job = conversion(250)
        job.added(100)
        // The connection broke after the service had taken the songs.
        job.settle(count: 200, batch: 100)
        #expect(job.done == 200 && job.next(100).count == 50)
        job.settle(count: 250, batch: 100)
        #expect(job.isFinished)
        job.settle(count: 250, batch: 100)
        #expect(job.done == 250)
    }

    @Test func aCountThatFitsNothingChangesNothing() {
        var job = conversion(250)
        job.added(100)
        // Songs were added or removed by hand meanwhile: better ask again than leave songs out.
        for count in [0, 99, 150, 201, 400] {
            job.settle(count: count, batch: 100)
            #expect(job.done == 100)
        }
    }
}
