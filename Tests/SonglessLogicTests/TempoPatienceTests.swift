import Foundation
import Testing
@testable import SonglessLogic

/// The way back to a song's own tempo after a transition, when the second player didn't meet it. Port:
/// windows/tests/OpenMusic.Core.Tests/TempoPatienceTests.cs.
struct TempoPatienceTests {
    @Test func itIsTriedAgainALittleLaterThenLeft() {
        #expect(TempoPatience.again(after: 1, left: 200) == 5)
        #expect(TempoPatience.again(after: 2, left: 200) == 15)
        #expect(TempoPatience.again(after: 3, left: 200) == nil)
        #expect(TempoPatience.again(after: 0, left: 200) == nil)
        #expect(TempoPatience.again(after: 1, left: .infinity) == 5)
    }

    /// The free player is needed for the next song.
    @Test func notWhenTheNextSongNeedsThePlayer() {
        #expect(TempoPatience.again(after: 1, left: 65) == 5)
        #expect(TempoPatience.again(after: 1, left: 64.9) == nil)
        #expect(TempoPatience.again(after: 2, left: 74.9) == nil)
        #expect(TempoPatience.again(after: 1, left: -1) == nil)
        #expect(TempoPatience.again(after: 1, left: .nan) == nil)
    }

    @Test func aPlayerThatIsLateByTheSameEachTimeIsToldSooner() {
        #expect(TempoPatience.sooner(after: []) == 0)
        // Once may be chance.
        #expect(TempoPatience.sooner(after: [0.012]) == 0)
        #expect(abs(TempoPatience.sooner(after: [0.012, 0.010]) - 0.011) < 1e-9)
        #expect(abs(TempoPatience.sooner(after: [-0.012, -0.010]) + 0.011) < 1e-9)
        // Off by something else each time: nothing to go by. Nor by a start that stood still.
        #expect(TempoPatience.sooner(after: [0.012, 0.030]) == 0)
        #expect(TempoPatience.sooner(after: [0.8, 0.801]) == 0)
        // Only the last two count.
        #expect(abs(TempoPatience.sooner(after: [0.2, 0.010, 0.012]) - 0.011) < 1e-9)
    }

    /// As the engine does it: a player that always takes 20 ms longer (give or take 1) is met at the third start.
    @Test func aSteadyPlayerIsMetAtTheThirdStart() {
        var late: [TimeInterval] = [], off: [TimeInterval] = []
        for jitter in [0.001, -0.001, 0.0005, -0.0005] {
            let takes = 0.020 + jitter
            off.append(takes - TempoPatience.sooner(after: late))
            late.append(takes)
        }
        #expect(off.map { abs($0) < 0.005 } == [false, false, true, true])
    }
}
