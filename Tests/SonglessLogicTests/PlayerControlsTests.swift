import Foundation
import Testing
@testable import SonglessLogic

/// Dragging the progress bar.
@Suite struct ScrubDragTests {
    @Test func aTouchChangesNothing() {
        var drag = ScrubDrag(from: 0.4)
        #expect(!drag.isScrubbing && drag.fraction == 0.4)
        drag.move(dx: 2, dy: 1, width: 300)
        #expect(!drag.isScrubbing && drag.fraction == 0.4)
        // Up and down (closing the player, scrolling to the lyrics) isn't a drag on the bar.
        drag.move(dx: 10, dy: 60, width: 300)
        #expect(!drag.isScrubbing && drag.fraction == 0.4)
    }

    @Test func itMovesByAsMuchAsTheFinger() {
        var drag = ScrubDrag(from: 0.4)
        drag.move(dx: 4, dy: 0, width: 300)
        // Getting going doesn't jump.
        #expect(drag.isScrubbing && drag.fraction == 0.4)
        drag.move(dx: 34, dy: 80, width: 300)
        #expect(abs(drag.fraction - 0.5) < 1e-9)
        drag.move(dx: -26, dy: 0, width: 300)
        #expect(abs(drag.fraction - 0.3) < 1e-9)
        var back = ScrubDrag(from: 0.4)
        back.move(dx: -34, dy: 3, width: 300)
        #expect(abs(back.fraction - 0.3) < 1e-9)
    }

    @Test func itStaysOnTheBar() {
        var drag = ScrubDrag(from: 0.9)
        drag.move(dx: 400, dy: 0, width: 300)
        #expect(drag.fraction == 1)
        drag.move(dx: -900, dy: 0, width: 300)
        #expect(drag.fraction == 0)
        var none = ScrubDrag(from: 1.7)
        none.move(dx: 50, dy: 0, width: 0)
        #expect(none.fraction == 1 && !none.isScrubbing)
    }
}

/// Settings › Transitions: one choice over the two saved settings.
@Suite struct TransitionModeTests {
    @Test func readsWhatIsSaved() {
        #expect(TransitionMode(flow: false, crossfadeSeconds: 0) == .none)
        #expect(TransitionMode(flow: false, crossfadeSeconds: 0.5) == .none)
        #expect(TransitionMode(flow: false, crossfadeSeconds: 5) == .crossfade)
        // Flow takes the crossfade's place, whatever length is set under it.
        #expect(TransitionMode(flow: true, crossfadeSeconds: 0) == .flow)
        #expect(TransitionMode(flow: true, crossfadeSeconds: 5) == .flow)
    }

    @Test func pickingWhatIsSetChangesNothing() {
        for (flow, seconds) in [(false, 0.0), (false, 5), (true, 0), (true, 5)] {
            let picked = TransitionMode(flow: flow, crossfadeSeconds: seconds).settings(crossfadeSeconds: seconds, last: 9)
            #expect(picked.flow == flow && picked.crossfadeSeconds == seconds)
        }
    }

    @Test func theLengthComesBack() {
        func after(_ mode: TransitionMode, _ seconds: Double, last: Double) -> String {
            let picked = mode.settings(crossfadeSeconds: seconds, last: last)
            return "\(picked.flow ? "flow" : "plain") \(Int(picked.crossfadeSeconds))"
        }
        // Flow keeps the crossfade's length for later.
        #expect(after(.flow, 5, last: 0) == "flow 5")
        #expect(after(.crossfade, 5, last: 8) == "plain 5")
        // Off and on again: the length from before; the first time, the usual one.
        #expect(after(.none, 5, last: 0) == "plain 0")
        #expect(after(.crossfade, 0, last: 8) == "plain 8")
        #expect(after(.crossfade, 0, last: 0) == "plain 6")
    }
}
