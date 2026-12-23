import Testing
@testable import SonglessLogic

/// Swiping Now Playing down.
@Suite struct PlayerSwipeTests {
    /// A finger moving evenly through `points` (from 0, 0) in `seconds`, lifted `rest` seconds later.
    private func closes(_ points: [(Double, Double)], in seconds: Double, held: Double = 0, rest: Double = 0) -> Bool {
        var swipe = PlayerSwipe(x: 100, y: 200, time: 5)
        var from = (0.0, 0.0)
        var time = 5 + held
        for point in points {
            for step in 1...10 {
                time += seconds / Double(points.count) / 10
                let part = Double(step) / 10
                swipe.move(x: 100 + from.0 + (point.0 - from.0) * part, y: 200 + from.1 + (point.1 - from.1) * part, time: time)
            }
            from = point
        }
        return swipe.closes(at: time + rest)
    }

    @Test func aClearSwipeDownCloses() {
        #expect(closes([(0, 200)], in: 0.3))
        // A short flick, and a long slow pull that stops before the finger lifts.
        #expect(closes([(5, 70)], in: 0.1))
        #expect(closes([(0, 160)], in: 1.2, rest: 0.3))
    }

    @Test func aThumbsArcCloses() {
        // Sideways at first, then down; and leaning all the way.
        #expect(closes([(12, 6), (40, 180)], in: 0.3))
        #expect(closes([(-90, 150)], in: 0.3))
    }

    @Test func otherDragsDoNot() {
        #expect(!closes([(200, 20)], in: 0.2))
        #expect(!closes([(120, 110)], in: 0.2))
        #expect(!closes([(0, -200)], in: 0.2))
        // Too short: slow, or hardly moved.
        #expect(!closes([(0, 70)], in: 0.8))
        #expect(!closes([(0, 30)], in: 0.03))
        #expect(!closes([(2, 3)], in: 0.05))
    }

    @Test func turnedBackItStaysOpen() {
        #expect(!closes([(0, 260), (0, 180)], in: 0.4))
    }

    /// Up to look at the lyrics card and back down in one go, past where it began.
    @Test func aLookBelowDoesNot() {
        #expect(!closes([(0, -200), (0, 90)], in: 0.6))
        // A finger that only slips up a little as it lands still closes.
        #expect(closes([(0, -8), (0, 180)], in: 0.3))
    }

    /// A finger that rests first presses something (a menu opens under it) and may then slide down to choose.
    @Test func aPressIsNoSwipe() {
        #expect(!closes([(0, 200)], in: 0.3, held: 0.5))
        #expect(!PlayerSwipe(x: 0, y: 0, time: 0).closes(at: 1))
    }

    @Test func theProgressBarOnlyGivesWayToAFlick() {
        #expect(PlayerSwipe.flicksDown(dx: 15, dy: 120, speed: 700))
        // Drifting down while looking for a place in the song, then letting go.
        #expect(!PlayerSwipe.flicksDown(dx: 15, dy: 150, speed: 40))
        #expect(!PlayerSwipe.flicksDown(dx: 90, dy: 150, speed: 700))
    }

    @Test func thePageGoesBackOnlyWhenItIsNearlyThere() {
        #expect(PlayerSwipe.returnsToTop(from: 1) && PlayerSwipe.returnsToTop(from: 40))
        #expect(!PlayerSwipe.returnsToTop(from: 0) && !PlayerSwipe.returnsToTop(from: -30))
        // Reading the lyrics card.
        #expect(!PlayerSwipe.returnsToTop(from: 200) && !PlayerSwipe.isNearTop(200))
        // Pulled past its top.
        #expect(PlayerSwipe.isNearTop(-30))
    }
}
