import Foundation
import Testing
@testable import SonglessLogic

/// The countdown that stood at 0:01: the short fade at a song's end begins at one moment, and is only shown while it can come.
@Suite struct FlowFallbackTests {
    /// The last seconds of a song in ticks of half a second, as the engine asks. What the countdown says at each.
    private func countdown(opensAt: TimeInterval?, from: TimeInterval = 190, aEnd: TimeInterval = 200) -> (shown: [TimeInterval], fallback: FlowFallback) {
        var fallback = FlowFallback(), shown: [TimeInterval] = []
        var now = from
        while now < aEnd {
            let isOpen = opensAt.map { now >= $0 } ?? false
            if let earliest = fallback.earliest(now + 0.3, isNextOpen: isOpen),
               let plan = FlowPlanner.fallbackFade(aEnd: aEnd, earliest: earliest, inStart: 0) {
                if plan.outStart - now <= -FlowFallback.missedAfter {
                    fallback.miss()
                } else if FlowFallback.isShown(startsIn: plan.outStart - now, isNextComing: true, isNextOpen: isOpen, isFallback: true) {
                    shown.append(plan.outStart - now)
                }
            }
            now += 0.5
        }
        return (shown, fallback)
    }

    @Test func aNextSongThatNeverOpensIsNeverCountedDownTo() {
        #expect(countdown(opensAt: nil).shown.isEmpty)
    }

    @Test func theCountdownRunsOutOnce() {
        // Nothing starts it here: it runs down (0.3 s before it, 0.2 s after it), and is gone.
        let run = countdown(opensAt: 195)
        #expect(run.shown.map { ($0 * 10).rounded() } == [3, -2])
        #expect(run.fallback.isOver)
        // Open early: six seconds before the end, each tick half a second less.
        let early = countdown(opensAt: 100)
        #expect(early.shown.first == 4)
        #expect(zip(early.shown, early.shown.dropFirst()).allSatisfy { abs($0 - $1 - 0.5) < 0.001 })
        #expect(early.fallback.isOver)
    }

    @Test func itIsSettledOnceUntilSomethingChanges() {
        var fallback = FlowFallback()
        // Not while the next song isn't open.
        #expect(fallback.earliest(10, isNextOpen: false) == 10)
        #expect(fallback.earliest(11, isNextOpen: false) == 11)
        #expect(fallback.earliest(12, isNextOpen: true) == 12)
        #expect(fallback.earliest(13, isNextOpen: true) == 12)
        #expect(fallback.earliest(14, isNextOpen: false) == 12)
        // A plan of its own is there for a while: from anew after it.
        fallback.isNotNeeded()
        #expect(fallback.earliest(20, isNextOpen: true) == 20)
        fallback.miss()
        fallback.isNotNeeded()
        #expect(fallback.isOver && fallback.earliest(21, isNextOpen: true) == nil)
        // Another pair, a seek, another tempo.
        fallback.reset()
        #expect(fallback.earliest(30, isNextOpen: true) == 30)
    }

    @Test func whatIsShown() {
        func shown(_ seconds: TimeInterval, coming: Bool = true, open: Bool = false, fallback: Bool = false) -> Bool {
            FlowFallback.isShown(startsIn: seconds, isNextComing: coming, isNextOpen: open, isFallback: fallback)
        }
        // Being opened, long before.
        #expect(shown(40))
        #expect(shown(2.5))
        // Close to it only when it is open.
        #expect(!shown(2.4))
        #expect(shown(2.4, open: true))
        // Its opening failed.
        #expect(!shown(40, coming: false))
        // The short fade: only when it is open.
        #expect(!shown(40, fallback: true))
        #expect(shown(40, open: true, fallback: true))
    }
}
