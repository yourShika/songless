import Foundation
import Testing
@testable import SonglessLogic

/// The same cases as windows/tests/OpenMusic.Core.Tests/SongAdjustmentTests.cs.
struct SongAdjustmentTests {
    @Test func aTempoStaysInItsRangeAndOnItsSteps() {
        #expect(SongTempo(rate: 3).rate == 2)
        #expect(SongTempo(rate: 0.1).rate == 0.5)
        #expect(SongTempo(rate: .nan).rate == 1)
        #expect(SongTempo(rate: 0.8 + 0.1 + 0.1).isNormal)
        #expect(SongTempo.normal.moved(1).rate == 1.05)
        #expect(SongTempo(rate: 1.03).moved(1).rate == 1.1)
        #expect(SongTempo(rate: 2).moved(1).rate == 2)
        #expect(SongTempo(rate: 1, keepPitch: false).isNormal)
    }

    @Test func aTrimKeepsFiveSecondsAndDropsWhatIsNone() {
        let length = 200.0
        #expect(SongTrim().settingStart(12.5, length: length) == SongTrim(startMs: 12_500))
        #expect(SongTrim(startMs: 12_500).settingStart(0, length: length).isEmpty)
        #expect(SongTrim(startMs: 12_500).settingEnd(200, length: length) == SongTrim(startMs: 12_500))
        #expect(SongTrim(startMs: 12_500).settingEnd(10, length: length) == SongTrim(startMs: 12_500, endMs: 17_500))
        #expect(SongTrim(endMs: 100_000).settingStart(150, length: length) == SongTrim(startMs: 95_000, endMs: 100_000))
        #expect(SongTrim().settingStart(199, length: length) == SongTrim(startMs: 195_000))
        #expect(SongTrim().settingStart(199, length: nil) == SongTrim(startMs: 199_000))
    }

    @Test func hereWinsOverTheOtherSide() {
        let trim = SongTrim(startMs: 30_000, endMs: 90_000)
        #expect(trim.startingHere(40, length: 200) == SongTrim(startMs: 40_000, endMs: 90_000))
        #expect(trim.startingHere(120, length: 200) == SongTrim(startMs: 120_000))
        #expect(trim.endingHere(80, length: 200) == SongTrim(startMs: 30_000, endMs: 80_000))
        #expect(trim.endingHere(20, length: 200) == SongTrim(endMs: 20_000))
        #expect(SongTrim().endingHere(2, length: 200) == SongTrim(endMs: 5000))
    }

    @Test func aTrimThatDoesNotFitThisCutCountsAsNone() {
        let trim = SongTrim(startMs: 30_000, endMs: 180_000)
        #expect(trim.fitted(to: nil) == trim)
        #expect(trim.fitted(to: 200) == trim)
        #expect(trim.fitted(to: 150) == SongTrim(startMs: 30_000))
        #expect(trim.fitted(to: 33).isEmpty)
        #expect(SongTrim(startMs: 30_000, endMs: 31_000).fitted(to: 200) == SongTrim(startMs: 30_000))
    }

    @Test func recordsKeepTheirTimesAndRemovals() throws {
        var records = SongRecords<SongTrim>()
        let set1 = records.set(SongTrim(startMs: 1000), for: "spotify:a", now: 100)
        #expect(set1)
        let set2 = records.set(SongTrim(startMs: 1000), for: "spotify:a", now: 200)
        #expect(!set2)
        // A clock that went back still makes the change the later one.
        let set3 = records.set(SongTrim(startMs: 2000), for: "spotify:a", now: 50)
        #expect(set3)
        #expect(records.records["spotify:a"]?.at == 101)
        let set4 = records.set(nil, for: "spotify:a", now: 300)
        #expect(set4)
        let set5 = records.set(nil, for: "spotify:a", now: 400)
        #expect(!set5)
        #expect(records["spotify:a"] == nil)
        #expect(records.removed == ["spotify:a": 300])
        let set6 = records.set(SongTrim(endMs: 9000), for: "spotify:a", now: 10)
        #expect(set6)
        #expect(records.records["spotify:a"]?.at == 301)
        #expect(records.removed.isEmpty)
    }

    @Test func theFileIsTheSameOnBothApps() throws {
        let json = #"{"version":1,"records":{"youtubeMusic:a":{"at":5,"data":{"rate":0.8,"keepPitch":false}},"spotify:b":{"at":6,"data":{"rate":1.25}},"spotify:bad":{"at":7,"data":{}}},"removed":{"spotify:c":8}}"#
        let records = try JSONDecoder().decode(SongRecords<SongTempo>.self, from: Data(json.utf8))
        #expect(records["youtubeMusic:a"] == SongTempo(rate: 0.8, keepPitch: false))
        #expect(records["spotify:b"] == SongTempo(rate: 1.25, keepPitch: true))
        #expect(records.records.count == 2)
        #expect(records.removed == ["spotify:c": 8])
        let again = try JSONDecoder().decode(SongRecords<SongTempo>.self, from: JSONEncoder().encode(records))
        #expect(again == records)
        #expect(String(decoding: try JSONEncoder().encode(SongTrim(startMs: 5)), as: UTF8.self) == #"{"startMs":5}"#)
    }

    // MARK: Flow

    private func grid(_ bpm: Double, at first: TimeInterval, beats: Int = 120) -> BeatGrid {
        BeatGrid(bpm: bpm, firstBeat: first, barPhase: 0, confidence: 1, energy: Array(repeating: 0.5, count: beats))
    }

    @Test func atNormalTempoThePlanIsThePlainOne() {
        let a = FlowInfo(intro: nil, tail: grid(120, at: 120), lead: 0, length: 200)
        let b = FlowInfo(intro: grid(124, at: 0.5), tail: nil, lead: 0.4, length: 200)
        for style in TransitionStyle.allCases {
            let choice = TransitionChoice(style: style, beats: 16)
            #expect(FlowPlanner.plan(a: a, b: b, aEnd: 180, choice: choice, rateA: 1, rateB: 1) == FlowPlanner.plan(a: a, b: b, aEnd: 180, choice: choice))
        }
        #expect(FlowPlanner.fallbackFade(aEnd: 100, earliest: 0, inStart: 2, rateA: 1, rateB: 1) == FlowPlanner.fallbackFade(aEnd: 100, earliest: 0, inStart: 2))
    }

    @Test func theLaterChangeOfASongWins() {
        var a = SongRecords<SongTempo>(), b = SongRecords<SongTempo>()
        a.set(SongTempo(rate: 0.5), for: "x", now: 10)
        a.set(SongTempo(rate: 0.6), for: "y", now: 30)
        a.set(SongTempo(rate: 0.7), for: "gone", now: 10)
        b.set(SongTempo(rate: 1.5), for: "x", now: 20)
        b.set(SongTempo(rate: 1.6), for: "y", now: 20)
        b.set(SongTempo(rate: 1.7), for: "gone", now: 5)
        b.set(nil, for: "gone", now: 20)
        b.set(SongTempo(rate: 1.8), for: "new", now: 1)
        let merged = a.merge(b)
        #expect(merged)
        #expect(a["x"]?.rate == 1.5)
        #expect(a["y"]?.rate == 0.6)
        #expect(a["gone"] == nil)
        #expect(a.removed["gone"] == 20)
        #expect(a["new"]?.rate == 1.8)
        let again = a.merge(b)
        #expect(!again)
    }

    @Test func beatsMatchAsTheyAreHeard() throws {
        // 100 BPM at 1.2x is heard at 120, and so is the next song.
        let a = FlowInfo(intro: nil, tail: grid(100, at: 120), lead: 0, length: 220)
        let b = FlowInfo(intro: grid(120, at: 0.5), tail: nil, lead: 0.4, length: 200)
        let choice = TransitionChoice(style: .blend, beats: 16)
        #expect(FlowPlanner.plan(a: a, b: b, aEnd: 190, choice: choice)?.style == .filter)
        let plan = try #require(FlowPlanner.plan(a: a, b: b, aEnd: 190, choice: choice, rateA: 1.2, rateB: 1))
        #expect(plan.style == .blend)
        #expect(abs(plan.rate - 1) < 1e-9)
        // On A's own beats, 16 of them, in A's own seconds.
        #expect(abs(plan.beat - 0.6) < 1e-9)
        #expect(abs(plan.length - 16 * 0.6) < 1e-6)
        #expect(abs((plan.outStart - 120) / 0.6 - ((plan.outStart - 120) / 0.6).rounded()) < 1e-6)
        #expect(plan.outEnd <= 190)
        // The other way round: a slowed B still comes in on its first bar, its player at its own tempo.
        let slow = try #require(FlowPlanner.plan(a: FlowInfo(intro: nil, tail: grid(120, at: 120), lead: 0, length: 220),
                                                 b: FlowInfo(intro: grid(150, at: 2), tail: nil, lead: 1.9, length: 200), aEnd: 190,
                                                 choice: choice, rateA: 1, rateB: 0.8))
        #expect(slow.style == .blend)
        #expect(abs(slow.inStart - 2) < 1e-9)
        #expect(abs(slow.rate - 0.8) < 1e-9)
    }

    @Test func aFadeLastsAsLongAsItIsHeard() throws {
        let plan = try #require(FlowPlanner.fallbackFade(aEnd: 100, earliest: 0, inStart: 3, rateA: 2, rateB: 0.5))
        #expect(plan.outStart == 88)
        #expect(plan.outEnd == 100)
        #expect(plan.inStart == 3)
        #expect(plan.rate == 0.5)
    }

    @Test func anOwnStartAndEndMoveTheTransition() throws {
        let b = FlowInfo(intro: grid(120, at: 0.5), tail: nil, lead: 0.4, length: 200)
        #expect(b.starting(at: nil) == b)
        let a = FlowInfo(intro: nil, tail: grid(120, at: 120), lead: 0, length: 200)
        let plan = try #require(FlowPlanner.plan(a: a, b: b.starting(at: 9.9), aEnd: 180, choice: TransitionChoice(style: .blend, beats: 16)))
        // The first bar from there on.
        #expect(abs(plan.inStart - 10.5) < 1e-9)
        // Never later to wait for the drop, as Flow does on its own.
        var quiet = grid(120, at: 0.5)
        quiet.energy = Array(repeating: 0.1, count: 56) + Array(repeating: 0.9, count: 64)
        let build = FlowInfo(intro: quiet, tail: nil, lead: 0.4, length: 200)
        let blend = TransitionChoice(style: .blend, beats: 16)
        #expect(abs((FlowPlanner.plan(a: a, b: build, aEnd: 180, choice: blend)?.inStart ?? 0) - 20.5) < 1e-9)
        #expect(abs((FlowPlanner.plan(a: a, b: build.starting(at: 9.9), aEnd: 180, choice: blend)?.inStart ?? 0) - 10.5) < 1e-9)
        // Past what was measured: no beat, and right there.
        #expect(b.starting(at: 90).intro == nil)
        #expect(b.starting(at: 90).lead == 90)
        #expect(a.ending(at: nil) == a)
        #expect(a.ending(at: 170).tail != nil)
        #expect(a.ending(at: 60).tail == nil)
    }
}
