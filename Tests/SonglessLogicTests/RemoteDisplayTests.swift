import Foundation
import Testing
@testable import SonglessLogic

@Suite struct RemoteDisplayTests {
    private let start = Date(timeIntervalSince1970: 1_000)

    @Test func theReportedPlaceCounts() {
        var position = RemotePosition()
        let shown = position.time(reported: 12, isPlaying: true, at: start)
        #expect(shown == 12)
    }

    @Test func afterASeekTheAskedPlaceCountsUntilTheDeviceIsThere() {
        var position = RemotePosition()
        position.ask(60, at: start)
        // Still the old place: the asked one, moving on while it plays.
        let playing = position.time(reported: 12.5, isPlaying: true, at: start + 0.5)
        #expect(playing == 60.5)
        let paused = position.time(reported: 12.5, isPlaying: false, at: start + 0.5)
        #expect(paused == 60)
        // The device reports the new place, and from then on its own counts.
        let arrived = position.time(reported: 60.4, isPlaying: true, at: start + 1)
        #expect(arrived == 60.4)
        let later = position.time(reported: 30, isPlaying: true, at: start + 1.2)
        #expect(later == 30)
    }

    @Test func theAskedPlaceMovesOnAtTheDevicesTempo() {
        var position = RemotePosition()
        position.ask(60, at: start)
        let waiting = position.time(reported: 12, isPlaying: true, rate: 2, at: start + 2)
        #expect(waiting == 64)
        // At normal tempo this would be 2 s off, and the old place would never be given up before its time.
        let arrived = position.time(reported: 64.2, isPlaying: true, rate: 2, at: start + 2)
        #expect(arrived == 64.2)
        let reported = position.time(reported: 30, isPlaying: true, rate: 2, at: start + 2.1)
        #expect(reported == 30)
    }

    @Test func aSeekNobodyAnswersIsForgotten() {
        var position = RemotePosition()
        position.ask(60, at: start)
        let late = position.time(reported: 15, isPlaying: true, at: start + RemotePosition.patience)
        #expect(late == 15)
        position.ask(-4, at: start)
        let clamped = position.time(reported: 15, isPlaying: false, at: start)
        #expect(clamped == 0)
        position.forget()
        let forgotten = position.time(reported: 15, isPlaying: false, at: start)
        #expect(forgotten == 15)
    }

    @Test func theLayoutFollowsWhatThereIs() {
        let cases: [(wide: Bool, lyrics: Bool, canvas: Bool, expected: RemoteDisplayRules.Layout)] = [
            (false, true, true, .lyrics),
            (false, true, false, .lyrics),
            (true, true, true, .beside),
            (true, true, false, .beside),
            (true, false, true, .canvas),
            (false, false, true, .canvas),
            (true, false, false, .cover),
            (false, false, false, .cover),
        ]
        for c in cases {
            #expect(RemoteDisplayRules.layout(wide: c.wide, lyrics: c.lyrics, canvas: c.canvas) == c.expected)
        }
    }

    @Test func theNextSongIsLookedUpNearTheEndOnly() {
        #expect(!RemoteDisplayRules.looksAhead(position: 100, duration: 200))
        #expect(RemoteDisplayRules.looksAhead(position: 170, duration: 200))
        #expect(RemoteDisplayRules.looksAhead(position: 205, duration: 200))
        #expect(!RemoteDisplayRules.looksAhead(position: 170, duration: nil))
        #expect(!RemoteDisplayRules.looksAhead(position: 0, duration: 0))
    }
}
