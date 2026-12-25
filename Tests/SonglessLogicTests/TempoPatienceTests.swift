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

    /// A tempo picked for the transition may be far from the song's own: that way back is short, and what Flow bends unasked goes as
    /// it did.
    @Test func farFromItsOwnTempoItDoesntWait() {
        for bent in [0.92, 0.97, 1, 1.03, 1.08] {
            #expect(!TempoPatience.isFar(bent, own: 1) && TempoPatience.beside(bent, own: 1) == 0, "\(bent)")
            #expect(!TempoPatience.isFar(bent * 1.25, own: 1.25), "\(bent)")
        }
        for bent in [0.7, 0.9, 1.1, 1.43] { #expect(TempoPatience.isFar(bent, own: 1) && TempoPatience.isFar(bent * 1.25, own: 1.25), "\(bent)") }
        #expect(!TempoPatience.isFar(1.4, own: 0))
        #expect(TempoPatience.leads(far: false) == [1.5, 3, 4.5, 6] && TempoPatience.opening(far: false) == 8)
        #expect(TempoPatience.leads(far: true).reduce(0, +) + TempoPatience.opening(far: true) <= 7)
    }

    /// The two players are at one place in the middle of the move, and no more than a few ms apart at its ends.
    @Test func theyMeetWhileTheSoundMoves() {
        for (bent, own) in [(1.43, 1.0), (0.7, 1), (1.2, 1), (1.6, 1.25)] {
            func apart(_ since: Double) -> Double { TempoPatience.beside(bent, own: own) + (own - bent) * since }
            #expect(abs(apart(TempoPatience.middle)) < 1e-9)
            for since in [TempoPatience.middle - 0.04, TempoPatience.middle + 0.04] { #expect(abs(apart(since)) < 0.018, "\(bent) \(apart(since))") }
        }
    }
}
