import Foundation
import Testing
@testable import SonglessLogic

/// Where a transition is shown (`FlowMark`). The C# twin: windows/tests/OpenMusic.Core.Tests/FlowMarkTests.cs.
struct FlowMarkTests {
    private func mark(begun: Bool = false, next: String = "b") -> FlowMark {
        FlowMark(trackID: "a", nextID: next, start: 180, end: 190, nextStart: 4, nextEnd: 14, length: 10, style: .auto, recipe: .blend, begun: begun)
    }

    private func expect(_ mark: FlowMark, _ current: String?, _ position: Double, _ moment: FlowMoment, _ seconds: Double, _ progress: Double) {
        let shown = mark.at(current, position: position)
        #expect(shown.moment == moment && abs(shown.seconds - seconds) < 1e-6 && abs(shown.progress - progress) < 1e-6, "\(current ?? "nil") at \(position): \(shown)")
    }

    @Test func beforeItBegins() {
        expect(mark(), "a", 100, .planned, 80, 0)
        expect(mark(), "a", 165, .soon, 15, 0)
        expect(mark(), "a", 164.9, .planned, 15.1, 0)
        expect(mark(), "a", 180.2, .soon, 0, 0)
        expect(mark(), "a", 190, .none, 0, 0)
        expect(mark(), "b", 100, .none, 0, 0)
        expect(mark(), nil, 100, .none, 0, 0)
        expect(mark(), "a", .nan, .none, 0, 0)
    }

    @Test func whileBothPlay() {
        expect(mark(begun: true), "b", 4, .running, 10, 0)
        expect(mark(begun: true), "b", 9, .running, 5, 0.5)
        expect(mark(begun: true), "b", 3.5, .running, 10.5, 0)
        expect(mark(begun: true), "b", 14, .none, 0, 0)
        expect(mark(begun: true), "b", 0, .none, 0, 0)
        expect(mark(begun: true), "a", 185, .none, 0, 0)
    }

    @Test func aSongThatRepeatsIsMarkedAtItsEndAndThenAtItsStart() {
        #expect(mark(next: "a").range(for: "a") == 180...190)
        #expect(mark(begun: true, next: "a").range(for: "a") == 4...14)
    }

    @Test func aTempoCounts() {
        // Counted as it is heard: a song at double speed gets there in half the time.
        #expect(abs(mark().at("a", position: 100, rate: 2).seconds - 40) < 1e-6)
        let plan = FlowPlan(style: .blend, outStart: 180, outEnd: 190, inStart: 4, rate: 1.05, beat: 0.5, beats: 20)
        var mark = FlowMark.of(plan, trackID: "a", nextID: "b", rateA: 1.25)
        #expect(abs(mark.length - 8) < 1e-6 && abs(mark.nextEnd - 12.4) < 1e-6)
        // The next song is untouched exactly where the plan leaves it.
        #expect(plan.atB(mark.nextEnd, rateA: 1.25).gain == 1)
        mark.begun = true
        #expect(mark.at("b", position: mark.nextEnd - 0.05).moment == .running)
    }

    @Test func aCutHasNoSecondsToSay() {
        func seconds(_ length: Double) -> Int? {
            var mark = mark()
            mark.length = length
            return mark.shownSeconds
        }
        #expect(seconds(0.03) == nil && seconds(0.49) == nil)
        #expect(seconds(0.5) == 1 && seconds(10.6) == 11)
    }

    /// Made for the two songs or taken back, it looks different even where the same is played.
    @Test func thePairsOwnIsToldApart() {
        let plan = FlowPlan(style: .blend, outStart: 180, outEnd: 190, inStart: 4, rate: 1, beat: 0.5, beats: 20)
        let own = FlowMark.of(plan, trackID: "a", nextID: "b", isOwn: true), flows = FlowMark.of(plan, trackID: "a", nextID: "b")
        #expect(own.isOwn && !flows.isOwn && own != flows)
        #expect(!own.looksLike(flows) && !flows.looksLike(own) && own.looksLike(own))
    }

    @Test func tremblingPlacesLookTheSame() {
        func changed(_ change: (inout FlowMark) -> Void) -> FlowMark {
            var mark = mark()
            change(&mark)
            return mark
        }
        #expect(mark().looksLike(changed { $0.start = 180.004 }))
        #expect(!mark().looksLike(changed { $0.start = 180.2 }))
        #expect(!mark().looksLike(mark(begun: true)))
        #expect(!mark().looksLike(changed { $0.recipe = nil; $0.blend = .silk }))
        // The same places at another tempo: over sooner.
        #expect(!mark().looksLike(changed { $0.length = 8 }))
        #expect(!mark().looksLike(changed { $0.nextEnd = 12 }))
        #expect(mark().looksLike(changed { $0.nextEnd = 14.004; $0.length = 10.004 }))
        #expect(!mark().looksLike(nil))
    }
}
