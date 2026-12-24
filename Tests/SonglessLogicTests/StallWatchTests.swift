import Foundation
import Testing
@testable import SonglessLogic

@Suite struct StallWatchTests {
    /// The seconds at which it was taken for standing still. `places`: what Spotify tells every 5 s.
    private func stood(_ places: [TimeInterval], restartedAt: [Int] = [], awakeSince: TimeInterval = 0) -> [Int] {
        var watch = StallWatch(at: 0)
        return places.enumerated().compactMap { i, place in
            let now = 1 + 5 * i
            if restartedAt.contains(i) { watch.restart(at: TimeInterval(now) - 1) }
            return watch.stands(at: place, now: TimeInterval(now), awakeSince: awakeSince) ? now : nil
        }
    }

    @Test func aSongThatPlaysNeverStands() {
        #expect(stood([0, 5, 10, 15, 20, 25]).isEmpty)
    }

    @Test func oneThatNeverMovesDoesAfterElevenSeconds() {
        #expect(stood([0, 0, 0, 0]) == [16])
        #expect(stood([30, 30.2, 30.4, 30.5]) == [16])
    }

    /// A far seek back used to count as standing until the song was past its old place again.
    @Test func aFarSeekBackPlaysOn() {
        #expect(stood([150, 155, 10, 15, 20, 25, 30], restartedAt: [2]).isEmpty)
        // The same in Spotify itself, which nobody tells us.
        #expect(stood([150, 155, 10, 15, 20, 25, 30]).isEmpty)
    }

    @Test func theOldPlaceToldOnceMoreAfterASeekChangesNothing() {
        #expect(stood([150, 155, 160, 15, 20, 25], restartedAt: [2]).isEmpty)
        #expect(stood([10, 15, 20, 155, 160, 165], restartedAt: [2]).isEmpty)
    }

    /// A standing device doesn't always tell the very same place.
    @Test func aLittleBackAndForthIsStandingStill() {
        #expect(stood([30, 30.9, 30, 30.9, 30, 30.9]) == [21, 26])
        #expect(stood([30, 29, 30.4, 28.6, 30.1]) == [16, 21])
    }

    @Test func aDeviceThatStopsRightAfterASeekIsStillCaught() {
        #expect(stood([150, 155, 10, 10, 10, 10], restartedAt: [2]) == [26])
        #expect(stood([10, 15, 150, 150, 150, 150], restartedAt: [2]) == [26])
        // It never went there.
        #expect(stood([10, 15, 15, 15, 15, 15], restartedAt: [2]) == [26])
    }

    @Test func aShortWayBackPlaysOn() {
        #expect(stood([50, 48.5, 53.5, 58.5], restartedAt: [1]).isEmpty)
    }

    /// The same place again at every look, because the listener keeps going back there.
    @Test func theSameLineAgainAndAgainIsNotStandingStill() {
        #expect(stood([50, 50, 50.3, 49.8, 50, 50.1], restartedAt: [1, 2, 3, 4, 5]).isEmpty)
    }

    /// Repeated in Spotify itself.
    @Test func aSongThatStartsOverPlaysOn() {
        #expect(stood([190, 195, 0.4, 5.4, 10.4, 15.4]).isEmpty)
    }

    @Test func timeAsleepDoesNotCount() {
        #expect(stood([30, 30, 30, 30, 30], awakeSince: 12) == [])
        #expect(stood([30, 30, 30, 30, 30, 30], awakeSince: 12) == [26])
    }
}
