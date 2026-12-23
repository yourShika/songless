import Foundation
import Testing
@testable import SonglessLogic

/// How the transition's mark moves (`FlowMarkMotion`). The C# twin: windows/tests/OpenMusic.Core.Tests/FlowMarkMotionTests.cs.
struct FlowMarkMotionTests {
    private typealias Place = FlowMarkMotion.Place

    @Test func theNumbersEveryAppHas() {
        #expect(FlowMarkMotion.comeSeconds == 0.60 && FlowMarkMotion.comeWidth == 0.35)
        #expect(FlowMarkMotion.moveSeconds == 0.50 && FlowMarkMotion.colorSeconds == 0.50)
        #expect(FlowMarkMotion.glintSeconds == 0.90)
        #expect(FlowMarkMotion.goSeconds == 0.40 && FlowMarkMotion.skipSeconds == 0.15)
        #expect(FlowMarkMotion.wordsSeconds == 0.35 && FlowMarkMotion.wordsRise == 6)
        #expect(FlowMarkMotion.calmSeconds == 0.20)
    }

    @Test(arguments: [(-1.0, 0.0, 0.0, 0.0), (0, 0, 0, 0), (0.25, 0.578125, 0.015625, 0.0625), (0.5, 0.875, 0.125, 0.5),
                      (0.75, 0.984375, 0.421875, 0.9375), (1, 1, 1, 1), (2, 1, 1, 1), (.infinity, 1, 1, 1)])
    func curves(progress: Double, comes: Double, goes: Double, glides: Double) {
        #expect(abs(FlowMarkMotion.easeOut(progress) - comes) < 1e-9)
        #expect(abs(FlowMarkMotion.easeIn(progress) - goes) < 1e-9)
        #expect(abs(FlowMarkMotion.easeInOut(progress) - glides) < 1e-9)
    }

    private let there = Place(100, 200)

    private func same(_ a: Place, _ b: Place) -> Bool {
        abs(a.start - b.start) < 1e-9 && abs(a.end - b.end) < 1e-9 && abs(a.open - b.open) < 1e-9
    }

    @Test func itGrowsOutOfTheLineAboutItsMiddle() {
        let folded = FlowMarkMotion.folded(there)
        #expect(same(folded, Place(132.5, 167.5, open: 0)) && folded.height(line: 4, full: 8) == 4)
        #expect(same(FlowMarkMotion.come(from: folded, to: there, progress: 0), folded))
        #expect(same(FlowMarkMotion.come(from: folded, to: there, progress: 1), there))
        let half = FlowMarkMotion.come(from: folded, to: there, progress: 0.5)
        #expect(abs((half.start + half.end) / 2 - 150) < 1e-9 && abs(half.height(line: 4, full: 8) - 7.5) < 1e-9)
    }

    @Test func aBegunOneGrowsFromItsLeftEnd() {
        let folded = FlowMarkMotion.folded(there, fromStart: true)
        #expect(same(folded, Place(100, 135, open: 0)))
        for progress in [0, 0.2, 0.7, 1] { #expect(FlowMarkMotion.come(from: folded, to: there, progress: progress).start == 100) }
    }

    @Test func goingIsComingBackwards() {
        let folded = FlowMarkMotion.folded(there)
        for p in stride(from: 0.0, through: 1, by: 0.1) {
            #expect(same(FlowMarkMotion.come(from: folded, to: there, progress: 1 - p), FlowMarkMotion.go(from: there, to: folded, progress: p)))
        }
    }

    @Test func aNewPlaceWhileItMovesGoesOnFromWhereItIs() {
        let folded = FlowMarkMotion.folded(there), new = Place(300, 360)
        let cut = FlowMarkMotion.come(from: folded, to: there, progress: 0.3)
        #expect(same(FlowMarkMotion.move(from: cut, to: new, progress: 0), cut))
        #expect(same(FlowMarkMotion.move(from: cut, to: new, progress: 1), new))
        #expect(same(FlowMarkMotion.go(from: cut, to: folded, progress: 0), cut))
    }

    @Test func theGlintRunsOverAllOfIt() {
        #expect(abs(FlowMarkMotion.glint(0, reach: 0.3) + 0.3) < 1e-9 && abs(FlowMarkMotion.glint(1, reach: 0.3) - 1.3) < 1e-9)
        #expect(FlowMarkMotion.glint(0.4, reach: 0.3) < FlowMarkMotion.glint(0.5, reach: 0.3))
    }
}

/// The capsule from one movement to the next (`FlowMarkStage`).
struct FlowMarkStageTests {
    private typealias Stage = FlowMarkStage

    private func target(_ x: Double = 300, _ width: Double = 40, song: String = "a", begun: Bool = false) -> Stage.Target {
        .init(song: song, begun: begun, place: .init(x, x + width))
    }

    @Test func aPlayerThatOpensShowsItAtRest() throws {
        let stage = Stage(target())
        let picture = try #require(stage.pictures(at: 50).first)
        #expect(picture.place == .init(300, 340) && picture.place.open == 1 && picture.opacity == 1 && picture.glint == nil)
        #expect(stage.ends <= 50)
        #expect(Stage().pictures(at: 50).isEmpty)
    }

    @Test func itComesOutOfTheLine() throws {
        var stage = Stage()
        stage.show(target(), song: "a", at: 10)
        let first = try #require(stage.pictures(at: 10).first), half = try #require(stage.pictures(at: 10.3).first)
        #expect(first.opacity == 0 && first.place.open == 0 && abs(first.place.start + first.place.width / 2 - 320) < 1e-9)
        #expect(abs(half.opacity - 0.875) < 1e-9 && half.opacity == half.place.open)
        #expect(stage.pictures(at: 10.6).first?.opacity == 1 && abs(stage.ends - 10.6) < 1e-9)
        #expect(stage.pictures(at: .infinity).first?.place == .init(300, 340))
    }

    /// The player redraws several times a second, and the engine's places tremble.
    @Test func theSameAgainStartsNothing() {
        var stage = Stage()
        stage.show(target(), song: "a", at: 10)
        let before = stage
        stage.show(target(), song: "a", at: 10.2)
        #expect(stage == before)
        stage.show(target(300.3, 40.1), song: "a", at: 10.4)
        #expect(stage.ends == before.ends)
        #expect(abs((stage.pictures(at: .infinity).first?.place.start ?? 0) - 300.3) < 1e-9)
    }

    @Test func plannedAnewItGlides() throws {
        var stage = Stage(target())
        stage.show(target(200, 80), song: "a", at: 10)
        #expect(stage.pictures(at: 10).first?.place == .init(300, 340))
        #expect(stage.pictures(at: 10.25).first?.place == .init(250, 310))
        #expect(stage.pictures(at: 10.5).map(\.place) == [.init(200, 280)])
        #expect(stage.pictures(at: 10.25).first?.opacity == 1)
    }

    @Test func itBeginsFromTheLeftWithOneGlint() throws {
        var stage = Stage(target())
        stage.show(target(20, 30, song: "b", begun: true), song: "b", at: 10)
        let both = stage.pictures(at: 10.1)
        #expect(both.map(\.song) == ["a", "b"] && both.last?.place.start == 20 && both.last?.glint == nil)
        #expect(stage.pictures(at: 10.151).map(\.song) == ["b"])
        #expect(abs((try #require(stage.pictures(at: 11.05).first?.glint)) - 0.5) < 1e-9)
        #expect(stage.pictures(at: 11.51).first?.glint == nil && abs(stage.ends - 11.5) < 1e-9)
    }

    @Test func aSongThatRepeatsLeavesItsEndQuickly() {
        var stage = Stage(target())
        stage.show(target(20, 30, begun: true), song: "a", at: 10)
        #expect(stage.pictures(at: 10.151).map(\.begun) == [true])
    }

    @Test func itGoesBackIntoTheLine() {
        var stage = Stage(target())
        stage.show(nil, song: "a", at: 10)
        #expect(abs((stage.pictures(at: 10.2).first?.opacity ?? 0) - 0.875) < 1e-9)
        #expect(stage.pictures(at: 10.4).isEmpty && stage.ends == 10.4)
        // Another song meanwhile: at once quicker.
        var other = Stage(target())
        other.show(nil, song: "a", at: 10)
        other.show(nil, song: "b", at: 10.1)
        #expect(!other.pictures(at: 10.2).isEmpty && other.pictures(at: 10.251).isEmpty)
    }

    @Test func calmItOnlyFades() throws {
        var stage = Stage()
        stage.show(target(), song: "a", at: 10, calm: true)
        #expect(stage.pictures(at: 10.1).first?.place.open == 1 && abs((stage.pictures(at: 10.1).first?.opacity ?? 0) - 0.5) < 1e-9)
        // A new place is a crossfade.
        stage.show(target(100), song: "a", at: 11, calm: true)
        let half = stage.pictures(at: 11.1)
        #expect(half.map(\.place.start) == [300, 100] && half.allSatisfy { abs($0.opacity - 0.5) < 1e-6 && $0.place.open == 1 })
        #expect(stage.pictures(at: 11.21).map(\.place.start) == [100])
        // And it begins without a glint.
        stage.show(target(20, 30, song: "b", begun: true), song: "b", at: 12, calm: true)
        #expect(abs(stage.ends - 12.2) < 1e-9)
    }

    /// Reduce Motion, a place a little further on: the new capsule lies on the old one, and the line doesn't show through.
    @Test func theLineStaysAwayFromTheStrongerOne() throws {
        var stage = Stage(target())
        stage.show(target(310), song: "a", at: 10, calm: true)
        func hidden(_ now: Double) -> [[Double]] {
            let pictures = stage.pictures(at: now)
            return pictures.map { $0.stronger(of: pictures).map(\.place.start) }
        }
        #expect(hidden(10) == [[], [300]] && hidden(10.05) == [[], [300]])
        #expect(hidden(10.15) == [[310], []] && hidden(10.2) == [[]])
    }

    /// The app stands still for a moment as the next song begins: the capsule still grows.
    @Test func aStallIsNoLeap() {
        var clock = FlowMarkClock()
        #expect(clock.frame(at: 500) == 0)
        #expect(abs(clock.frame(at: 500.01) - 0.01) < 1e-9)
        #expect(abs(clock.frame(at: 500.4) - 0.01 - FlowMarkClock.longestStep) < 1e-9)
        clock.rest(after: 0.6)
        #expect(clock.time == 0.6)
        // Minutes later the next movement starts from there.
        #expect(clock.frame(at: 900) == 0.6)
        clock.rest(after: -.infinity)
        #expect(clock.time == 0.6)
    }

    /// Whatever cuts off whatever: what is on screen goes on from there, nothing appears or vanishes while it can be seen.
    @Test(arguments: [false, true]) func neverAJump(calm: Bool) {
        var random = Steps(state: 7)
        for _ in 0..<300 {
            var stage = Stage()
            var now = 100.0
            var song = "a"
            for _ in 0..<12 {
                let before = stage.pictures(at: now)
                if random.next(4) == 0 { song = ["a", "b", "c"][random.next(3)] }
                let wanted: Stage.Target? = random.next(4) == 0 ? nil
                    : target(Double(random.next(300)), 16 + Double(random.next(60)), song: song, begun: random.next(3) == 0)
                stage.show(wanted, song: song, at: now, calm: calm)
                let after = stage.pictures(at: now)
                for old in before {
                    guard let same = after.first(where: { $0.id == old.id }) else {
                        #expect(old.opacity < 1e-6)
                        continue
                    }
                    #expect(abs(same.opacity - old.opacity) < 1e-6 && abs(same.place.open - old.place.open) < 1e-6)
                    #expect(abs(same.place.start - old.place.start) <= 2 * Stage.still && abs(same.place.end - old.place.end) <= 2 * Stage.still)
                }
                for new in after where !before.contains(where: { $0.id == new.id }) { #expect(new.opacity == 0) }
                // Frame by frame up to the next one.
                var last = after
                for _ in 0..<random.next(50) {
                    now += 1.0 / 120
                    let next = stage.pictures(at: now)
                    for old in last {
                        let opacity = next.first { $0.id == old.id }?.opacity ?? 0
                        // The quickest is the last frame of a skip: 0.15 s, ease in.
                        #expect(abs(opacity - old.opacity) < 0.2)
                    }
                    last = next
                }
            }
            #expect(stage.pictures(at: stage.ends + 1e-9).map(\.place) == stage.pictures(at: .infinity).map(\.place))
        }
    }

    private struct Steps {
        var state: UInt64
        mutating func next(_ below: Int) -> Int {
            state = state &* 6364136223846793005 &+ 1442695040888963407
            return Int((state >> 33) % UInt64(below))
        }
    }
}
