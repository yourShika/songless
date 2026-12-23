import Foundation
import SonglessLogic
import Testing

struct RedrawPaceTests {
    /// The same steps as `Pace` in Android's DownloadChecks.cs.
    @Test func manyChangesInARowAreShownTogether() {
        func about(_ wait: TimeInterval?, _ seconds: TimeInterval) -> Bool { wait.map { abs($0 - seconds) < 0.0001 } ?? false }
        var pace = RedrawPace()
        #expect(pace.changed(at: 10) == 0)
        #expect(pace.changed(at: 10) == nil)
        pace.shown(at: 10)
        #expect(about(pace.changed(at: 10.1), 0.4))
        #expect(pace.changed(at: 10.3) == nil)
        pace.shown(at: 10.5)
        #expect(pace.changed(at: 12) == 0)
        // Shown for another reason meanwhile: the next change counts from there.
        pace.shown(at: 12.2)
        #expect(about(pace.changed(at: 12.3), 0.4))
    }

    @Test func tenChangesASecondAreShownTwiceASecondAndTheLastOneToo() {
        var pace = RedrawPace()
        var value = 0, seen = 0, redraws = 0, due: Double?
        for step in 0..<1200 { // a minute, in twentieths of a second
            let now = Double(step) / 20
            if let at = due, at <= now + 0.0001 {
                (seen, due) = (value, nil)
                redraws += 1
                pace.shown(at: now)
            }
            if step < 1000, step % 2 == 0 {
                value += 1
                if let wait = pace.changed(at: now) { due = now + wait }
            }
        }
        #expect(seen == 500)
        #expect(redraws <= 102)
    }
}
