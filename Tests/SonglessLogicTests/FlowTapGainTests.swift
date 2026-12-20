import Foundation
import Testing
@testable import SonglessLogic

/// The volume of a transition inside the song's sound.
struct FlowTapGainTests {
    @Test func knowsFromWhereTheTransitionIsInTheSound() {
        var range = ShapedRange()
        #expect(!range.holds(12))
        // Set while the tap was 0.3 s ahead.
        range.reach(12.3)
        range.reach(12.4)
        #expect(!range.holds(12.1))
        #expect(range.holds(12.3))
        #expect(range.holds(20))
        // Put back to where it comes in: all of it is made anew.
        range.reach(12)
        #expect(range.holds(12))
        range.reach(.nan)
        #expect(range.from == 12)
    }

    @Test func goesOnFromBlockToBlock() {
        var ramp = GainRamp()
        ramp.begin(at: 10, duration: 0.1)
        // The first block has nothing to go on from: silent at once.
        #expect(ramp.next(0) == (0, 0))
        #expect(ramp.next(0.1) == (0, 0.1))
        ramp.begin(at: 10.1, duration: 0.1)
        #expect(ramp.next(0.2) == (0.1, 0.2))
        // The song was put elsewhere.
        ramp.begin(at: 50, duration: 0.1)
        #expect(ramp.next(1) == (1, 1))
    }

    @Test func cutShortItComesBackWithoutAJump() {
        var ramp = GainRamp()
        ramp.begin(at: 10, duration: 0.1)
        _ = ramp.next(0.5)
        ramp.begin(at: 10.1, duration: 0.1)
        let first = ramp.release(frames: 250, over: 1000)
        #expect(first?.from == 0.5 && first?.to == 0.75 && first?.frames == 250)
        ramp.begin(at: 10.2, duration: 0.1)
        let second = ramp.release(frames: 5000, over: 1000)
        #expect(second?.from == 0.75 && second?.to == 1 && second?.frames == 250)
        #expect(ramp.release(frames: 5000, over: 1000) == nil)
    }

    @Test func aWholeTransitionHasNoSteps() {
        // Every block's volume goes on where the last one ended, over both songs' whole transition.
        for style in [TransitionStyle.blend, .filter, .echo, .fade] {
            let plan = FlowPlan(style: style, outStart: 100, outEnd: 108, inStart: 12, rate: 1, beat: 0.5, beats: 16)
            for song in [plan.atA, { plan.atB($0) }] as [(TimeInterval) -> FlowFX] {
                var ramp = GainRamp()
                var last: Float?
                for start in [99.0, 11.5] {
                    last = nil
                    for buffer in 0..<400 {
                        let at = start + Double(buffer) * 0.025
                        ramp.begin(at: at, duration: 0.025)
                        for part in 0..<5 {
                            let gain = ramp.next(song(at + 0.005 * (Double(part) + 0.5)).gain)
                            if let last { #expect(gain.from == last) }
                            last = gain.to
                        }
                    }
                }
            }
        }
    }
}
