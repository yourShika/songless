import Foundation
import Testing
@testable import SonglessLogic

/// A song at its end that can't have played there.
struct EndJumpTests {
    private let start = Date(timeIntervalSince1970: 1_000_000)
    private func jumped(from: TimeInterval?, after seconds: TimeInterval, to: TimeInterval, end: TimeInterval? = 137, rate: Double = 1) -> Bool {
        EndJump.jumped(from: from.map { .init(position: $0, date: start) }, to: to, end: end, now: start.addingTimeInterval(seconds), rate: rate)
    }

    @Test func theTwoSkippedSongs() {
        #expect(jumped(from: 0, after: 0.7, to: 136.7))
        #expect(jumped(from: 0.2, after: 0.35, to: 124.25, end: 124.3))
    }

    @Test func aSongThatPlayedToItsEnd() {
        #expect(!jumped(from: 136.2, after: 0.5, to: 136.7))
        // No tick for a while (the app was busy, or the song was paused in between).
        #expect(!jumped(from: 100, after: 37, to: 137))
        #expect(!jumped(from: 100, after: 600, to: 137))
        // Faster than usual.
        #expect(!jumped(from: 37, after: 50, to: 137, rate: 2))
        #expect(jumped(from: 37, after: 50, to: 137))
    }

    @Test func onlyTheEndCounts() {
        #expect(!jumped(from: 0, after: 0.5, to: 80))
        // A file that ends before it said it would: its end is told where it stopped.
        #expect(!jumped(from: 99.5, after: 0.5, to: 100))
        #expect(!jumped(from: nil, after: 0.5, to: 137))
        #expect(!jumped(from: 0, after: 0.5, to: 137, end: nil))
        #expect(!jumped(from: 0, after: 0.5, to: .nan))
    }

    @Test func openedAgainThenFresh() {
        // The first time from what it was playing; the last try is always a fresh stream.
        #expect(!EndJump.needsFreshStream(jumps: 1))
        #expect(EndJump.needsFreshStream(jumps: EndJump.tries))
    }

    @Test func theClockSetBack() {
        #expect(!jumped(from: 136, after: -3600, to: 136.5))
        #expect(jumped(from: 0, after: -3600, to: 136.5))
    }
}
