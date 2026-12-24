import Foundation
import Testing
@testable import SonglessLogic

/// Flow's planning: where a transition starts and ends, what Auto picks, the editor's shifts, outros and drops, and the
/// effect curves. The same numbers as the Windows port (FlowTests.cs), so both apps mix the same way.
@Suite struct FlowPlanTests {
    private func grid(_ bpm: Double, _ first: TimeInterval, _ beats: Int, level: Float = 0.5, barPhase: Int = 0,
                      confidence: Double = 0.9) -> BeatGrid {
        BeatGrid(bpm: bpm, firstBeat: first, barPhase: barPhase, confidence: confidence,
                 energy: [Float](repeating: level, count: beats))
    }

    /// A 180 s song at 120 BPM (its tail measured from 120 s) into one at 124 BPM that starts at 0.1 s.
    private func pair() -> (a: FlowInfo, b: FlowInfo) {
        (FlowInfo(intro: grid(120, 0, 90), tail: grid(120, 120, 120), lead: 0, length: 180),
         FlowInfo(intro: grid(124, 0.1, 92), tail: grid(124, 150, 120), lead: 0.1, length: 200))
    }

    /// The line two devices' logs are compared by: word for word as on Windows and Android (FlowTests.cs).
    @Test func thePlansTraceReadsTheSameOnEveryDevice() {
        let plan = FlowPlan(style: .blend, outStart: 100.5, outEnd: 108.5, inStart: 12.25, rate: 1.0157, beat: 0.5, beats: 16)
        let tail = BeatGrid(bpm: 120, firstBeat: 100.125, barPhase: 2, confidence: 1, energy: [])
        #expect(FlowPlanner.trace(plan, aEnd: 160.07, a: FlowInfo(intro: nil, tail: tail, lead: 0, length: nil), b: nil,
                                  choice: TransitionChoice(outShift: -64, inShift: 31))
            == "from A's end at 160.070 s (120.000 BPM, beat 0 at 100.125 s, bar on 2) and B (no beat), moved -64 and 31 beats: A 100.500 s, B 12.250 s, ×1.01570")
    }

    @Test func gridArithmetic() {
        let g = BeatGrid(bpm: 120, firstBeat: 1, barPhase: 2, confidence: 0.9, energy: [])
        #expect(g.period == 0.5)
        #expect(g.time(ofBeat: 4) == 3)
        #expect(g.beat(atOrAfter: 2.9) == 4)
        #expect(g.beat(atOrAfter: 3.0) == 4)
        #expect(g.beat(atOrBefore: 2.9) == 3)
        #expect(g.beat(atOrBefore: 3.0) == 4)
        #expect(g.barStart(atOrAfter: 3) == 6)
        #expect(g.barStart(atOrBefore: 5) == 2)
        #expect(g.barStart(atOrBefore: 1) == -2)
        #expect(g.isTrusted)
        var unsure = g
        unsure.confidence = 0.29
        #expect(!unsure.isTrusted)
    }

    @Test func plansABlendOnTheBar() throws {
        let (a, b) = pair()
        let plan = try #require(FlowPlanner.plan(a: a, b: b, aEnd: 180, choice: TransitionChoice(style: .blend, beats: 16)))
        #expect(plan.style == .blend)
        // Last beat 119 (179.5 s); 16 beats before that, on a bar: beat 100 = 170 s.
        #expect(abs(plan.outStart - 170) < 1e-6)
        #expect(abs(plan.outEnd - 178) < 1e-6)
        #expect(abs(plan.inStart - 0.1) < 1e-6)
        #expect(abs(plan.rate - 120.0 / 124) < 1e-6)
        #expect(plan.beat == 0.5)
        #expect(plan.beats == 16)
        #expect(abs(plan.length - 8) < 1e-6)

        let eight = try #require(FlowPlanner.plan(a: a, b: b, aEnd: 180, choice: TransitionChoice(style: .filter, beats: 8)))
        #expect(eight.style == .filter)
        // Beat 111 is no bar start: back to 108 (174 s).
        #expect(abs(eight.outStart - 174) < 1e-6)
        #expect(abs(eight.outEnd - 178) < 1e-6)

        let cut = try #require(FlowPlanner.plan(a: a, b: b, aEnd: 180, choice: TransitionChoice(style: .cut)))
        #expect(cut.style == .cut)
        #expect(cut.beats == 1)
        #expect(abs(cut.length - 0.03) < 1e-6)
        #expect(abs(cut.rate - 120.0 / 124) < 1e-6)

        // Echo and fade don't bend the tempo.
        #expect(FlowPlanner.plan(a: a, b: b, aEnd: 180, choice: TransitionChoice(style: .echo))?.rate == 1)
        #expect(FlowPlanner.plan(a: a, b: b, aEnd: 180, choice: TransitionChoice(style: .fade))?.rate == 1)
    }

    @Test func autoPicksByWhatWasMeasured() throws {
        let (a, b) = pair()
        #expect(FlowPlanner.plan(a: a, b: b, aEnd: 180, choice: TransitionChoice())?.style == .blend)
        // Tempos too far apart (120 into 150): one of the ways without two beats side by side, no bend (never the full echo
        // unasked).
        var far = b
        far.intro = grid(150, 0.1, 110)
        let sweep = try #require(FlowPlanner.plan(a: a, b: far, aEnd: 180, choice: TransitionChoice()))
        #expect(sweep.recipe?.isMatched == false)
        #expect((1...4).contains(sweep.beats))
        #expect(sweep.mix.effect != .echo)
        #expect(sweep.rate == 1)
        // Half or double tempo counts: 120 into 61 BPM is 120 into 122.
        var slow = b
        slow.intro = grid(61, 0.1, 50)
        let half = try #require(FlowPlanner.plan(a: a, b: slow, aEnd: 180, choice: TransitionChoice()))
        #expect(half.style == .blend)
        #expect(abs(half.rate - 120.0 / 122) < 1e-6)
        // Blend asked, beats that don't fit: a filter sweep.
        #expect(FlowPlanner.plan(a: a, b: far, aEnd: 180, choice: TransitionChoice(style: .blend))?.style == .filter)
        // Without effects the filter and the echo become a mix or a fade.
        let plain = try #require(FlowPlanner.plan(a: a, b: far, aEnd: 180, choice: TransitionChoice(), effects: false))
        #expect(plain.mix == plain.mix.volumeOnly)
        #expect(FlowPlanner.plan(a: a, b: b, aEnd: 180, choice: TransitionChoice(style: .echo), effects: false)?.style == .blend)
        // No trusted beat at A's end: a fade over beats × 0.5 s; the beat-bound styles can't be planned.
        var loose = a
        loose.tail = grid(120, 120, 120, confidence: 0.1)
        let fade = try #require(FlowPlanner.plan(a: loose, b: b, aEnd: 180, choice: TransitionChoice()))
        #expect(fade.style == .fade)
        #expect(abs(fade.outStart - 172) < 1e-6)
        #expect(abs(fade.outEnd - 180) < 1e-6)
        #expect(abs(fade.inStart - 0.1) < 1e-6)
        #expect(FlowPlanner.plan(a: loose, b: b, aEnd: 180, choice: TransitionChoice(style: .echo)) == nil)
        #expect(FlowPlanner.plan(a: loose, b: b, aEnd: 180, choice: TransitionChoice(style: .cut)) == nil)
        // Too little of A measured.
        var short = a
        short.tail = grid(120, 170, 20)
        #expect(FlowPlanner.plan(a: short, b: b, aEnd: 180, choice: TransitionChoice(beats: 32)) == nil)
    }

    @Test func shiftsMoveThePlanAndClamp() throws {
        let (a, b) = pair()
        let plan = try #require(FlowPlanner.plan(a: a, b: b, aEnd: 180, choice: TransitionChoice(beats: 16, outShift: -8, inShift: 4)))
        #expect(abs(plan.outStart - 166) < 1e-6)
        #expect(abs(plan.outEnd - 174) < 1e-6)
        #expect(abs(plan.inStart - (0.1 + 4 * 60.0 / 124)) < 1e-6)
        // Later than the song allows: the last place that still fits the transition (beat 119 − 16 = 103).
        let late = try #require(FlowPlanner.plan(a: a, b: b, aEnd: 180, choice: TransitionChoice(beats: 16, outShift: 100)))
        #expect(abs(late.outStart - (120 + 103 * 0.5)) < 1e-6)
        #expect(abs(late.outEnd - 179.5) < 1e-6)
        // Earlier than what was measured: its first beat.
        #expect(abs((FlowPlanner.plan(a: a, b: b, aEnd: 180, choice: TransitionChoice(outShift: -1000))?.outStart ?? 0) - 120) < 1e-6)
        // B can't start before its own first beat.
        #expect(abs((FlowPlanner.plan(a: a, b: b, aEnd: 180, choice: TransitionChoice(inShift: -50))?.inStart ?? 0) - 0.1) < 1e-6)
        // B without a beat: moved by A's beat; without any beat: half-seconds, and only earlier at A's end.
        var noBeatB = b
        noBeatB.intro = nil
        let byA = try #require(FlowPlanner.plan(a: a, b: noBeatB, aEnd: 180, choice: TransitionChoice(style: .fade, inShift: 3)))
        #expect(abs(byA.inStart - (0.1 + 3 * 0.5)) < 1e-6)
        var loose = a
        loose.tail = nil
        let fade = try #require(FlowPlanner.plan(a: loose, b: noBeatB, aEnd: 180, choice: TransitionChoice(outShift: -6, inShift: 2)))
        #expect(abs(fade.outStart - (180 - 3 - 8)) < 1e-6)
        #expect(abs(fade.outEnd - 177) < 1e-6)
        #expect(abs(fade.inStart - 1.1) < 1e-6)
        #expect(abs((FlowPlanner.plan(a: loose, b: noBeatB, aEnd: 180, choice: TransitionChoice(outShift: 6))?.outStart ?? 0) - 172) < 1e-6)
    }

    @Test func aQuietOutroStartsTheMixEarly() throws {
        let (a, b) = pair()
        // The last 32 beats (from beat 88, 164 s) at a tenth of the song's loudness: the outro is found bar by bar from
        // the end, 92 (166 s) is the first whole quiet bar the search reaches.
        var energy = [Float](repeating: 0.5, count: 120)
        for i in 88..<120 { energy[i] = 0.05 }
        var withOutro = a
        withOutro.tail?.energy = energy
        let tail = try #require(withOutro.tail)
        #expect(FlowPlanner.outroStart(tail, last: 119) == 92)
        let plan = try #require(FlowPlanner.plan(a: withOutro, b: b, aEnd: 180, choice: TransitionChoice(style: .blend)))
        #expect(abs(plan.outStart - 166) < 1e-6)
        #expect(abs(plan.outEnd - 174) < 1e-6)
        // Automatic doesn't leave a hole: the next song is there before the quiet begins.
        let auto = try #require(FlowPlanner.plan(a: withOutro, b: b, aEnd: 180, choice: TransitionChoice()))
        #expect((130...164).contains(auto.outStart))
        // A short quiet ending (8 beats) isn't an outro.
        var shortEnd = [Float](repeating: 0.5, count: 120)
        for i in 112..<120 { shortEnd[i] = 0.05 }
        var shortTail = tail
        shortTail.energy = shortEnd
        #expect(FlowPlanner.outroStart(shortTail, last: 119) == nil)
    }

    @Test func aBuildUpLetsTheDropArriveAsTheLastSongLeaves() throws {
        let (a, b) = pair()
        // B: 32 quiet beats, then the drop at beat 32.
        var energy = [Float](repeating: 0.6, count: 92)
        for i in 0..<32 { energy[i] = 0.1 }
        var intro = try #require(b.intro)
        intro.energy = energy
        #expect(FlowPlanner.dropStart(intro, from: 0) == 32)
        var withDrop = b
        withDrop.intro = intro
        let plan = try #require(FlowPlanner.plan(a: a, b: withDrop, aEnd: 180, choice: TransitionChoice(beats: 16)))
        // 16 beats before the drop: beat 16.
        #expect(abs(plan.inStart - intro.time(ofBeat: 16)) < 1e-6)
        // Full from the start: nothing to wait for.
        #expect(FlowPlanner.dropStart(try #require(b.intro), from: 0) == nil)
        #expect(FlowPlanner.median([3, 1, 2]) == 2)
        #expect(FlowPlanner.median([]) == 0)
    }

    @Test func effectCurves() {
        let plan = FlowPlan(style: .blend, outStart: 100, outEnd: 108, inStart: 0, rate: 1, beat: 0.5, beats: 16)
        let start = plan.fx(at: 0)
        #expect(abs(start.a.gain - 1) < 1e-5)
        #expect(abs(start.b.gain) < 1e-5)
        #expect(abs(start.b.highPass - 220) < 1e-3)
        #expect(abs(start.a.highPass) < 1e-3)
        #expect(start.a.lowPass == 0)
        let middle = plan.fx(at: 4.5)  // 9 beats in: the bass lines have swapped
        #expect(abs(middle.b.gain - 1) < 1e-5)
        #expect(abs(middle.b.highPass) < 1e-3)
        #expect(abs(middle.a.highPass - 220) < 1e-3)
        let end = plan.fx(at: 8)
        #expect(abs(end.a.gain) < 1e-5)
        #expect(abs(end.a.lowPass - 2000) < 1)
        #expect(abs(end.b.gain - 1) < 1e-5)
        #expect(plan.fx(at: 20).a == end.a)  // held at the end

        let echo = FlowPlan(style: .echo, outStart: 100, outEnd: 108, inStart: 0, rate: 1, beat: 0.5, beats: 16)
        let e0 = echo.fx(at: 0.25).a
        #expect(e0.echoSend == 1)
        #expect(e0.echoDelay == 0.5)
        #expect(abs(e0.dry - 0.5) < 1e-5)
        let e1 = echo.fx(at: 1)
        #expect(e1.a.echoSend == 0)
        #expect(e1.a.dry == 0)
        #expect(e1.a.echoFeedback > 0.5 && e1.a.echoFeedback < 0.56)
        #expect(abs(e1.b.gain - 1) < 1e-5)

        let filter = FlowPlan(style: .filter, outStart: 100, outEnd: 108, inStart: 0, rate: 1, beat: 0.5, beats: 16)
        #expect(abs(filter.fx(at: 0).a.lowPass - 18000) < 1)
        #expect(abs(filter.fx(at: 0).b.highPass - 1800) < 1)
        #expect(abs(filter.fx(at: 8).a.lowPass - 250) < 1)
        #expect(filter.fx(at: 8).b.highPass == 0)

        let cut = FlowPlan(style: .cut, outStart: 100, outEnd: 100.03, inStart: 0, rate: 1, beat: 0.5, beats: 1)
        #expect(cut.fx(at: 0).a.gain == 0 && cut.fx(at: 0).b.gain == 1)
        let fade = FlowPlan(style: .fade, outStart: 100, outEnd: 108, inStart: 0, rate: 1, beat: 0.5, beats: 16)
        #expect(abs(Double(fade.fx(at: 4).a.gain) - cos(Double.pi / 4)) < 1e-5)
        #expect(abs(Double(fade.fx(at: 4).b.gain) - sin(Double.pi / 4)) < 1e-5)
    }

    @Test func withoutEffectsOnlyTheVolumeMoves() throws {
        let (a, b) = pair()
        let plan = try #require(FlowPlanner.plan(a: a, b: b, aEnd: 180, choice: TransitionChoice(style: .blend), effects: false))
        #expect(plan.mix == TransitionMix.of(.blend).volumeOnly)
        let mid = plan.fx(at: 4.5)
        #expect(mid.a.highPass == 0 && mid.b.highPass == 0 && mid.a.lowPass == 0)
    }
}

/// Transitions taken apart: the styles' parts, hand-drawn curves, and the choice's JSON as the iPhone saves it (the
/// Windows app reads the same, TransitionMixTests.cs).
@Suite struct TransitionMixTests {
    @Test func theSoftNextGoesThroughAFilter() {
        let start = TransitionMix.softNext(at: 0), middle = TransitionMix.softNext(at: 0.5), end = TransitionMix.softNext(at: 1)
        // The song that is left: at full volume and open, then closing, then gone.
        #expect(start.a.gain == 1 && start.a.lowPass == 18000)
        #expect(middle.a.gain == 1 && middle.a.lowPass > 2000 && middle.a.lowPass < 2300)
        #expect(abs(end.a.gain) < 0.001 && abs(end.a.lowPass - 250) < 0.1)
        // The next one: silent and thin, then opening, then as it is.
        #expect(start.b.gain == 0 && start.b.highPass == 1800)
        #expect(middle.b.gain > 0.9 && middle.b.highPass > 180 && middle.b.highPass < 200)
        #expect(abs(end.b.gain - 1) < 0.001 && end.b.highPass == 0 && end.b.lowPass == 0)
        #expect(TransitionMix.softNext(at: 2) == end && TransitionMix.softNext(at: -1) == start)
    }

    @Test func blendSwapsTheBassInTheMiddle() {
        let plan = FlowPlan(style: .blend, outStart: 100, outEnd: 108, inStart: 0, rate: 1, beat: 0.5, beats: 16)
        let before = plan.fx(at: 3.5)  // beat 7
        let after = plan.fx(at: 4.5)   // beat 9
        #expect(before.b.highPass > 200 && before.a.highPass < 1)
        #expect(after.a.highPass > 200 && after.b.highPass < 1)
    }

    @Test func aCustomVolumeCurveReplacesThePreset() {
        let curve = CurvePair(a: TransitionCurve(points: [.init(x: 0, y: 1), .init(x: 0.5, y: 0.2), .init(x: 1, y: 0)]),
                              b: TransitionCurve(points: [.init(x: 0, y: 0), .init(x: 1, y: 1)]))
        let plan = FlowPlan(style: .blend, outStart: 0, outEnd: 8, inStart: 0, rate: 1, beat: 0.5, beats: 16,
                            mix: TransitionMix(eq: .none, customVolume: curve))
        #expect(abs(plan.fx(at: 4).a.gain - 0.2) < 1e-3)
        #expect(abs(plan.fx(at: 4).b.gain - 0.5) < 1e-3)
        #expect(plan.fx(at: 4).b.highPass == 0)
    }

    @Test func curvesStepSmoothlyAndSortTheirPoints() {
        let curve = TransitionCurve(points: [.init(x: 1, y: 0), .init(x: 0, y: 1)])
        #expect(curve.points.map(\.x) == [0, 1])
        #expect(curve.value(at: -1) == 1)
        #expect(curve.value(at: 0.5) == 0.5)
        #expect(curve.value(at: 2) == 0)
        #expect(TransitionCurve(points: []).value(at: 0.3) == 1)
        #expect(TransitionCurve.sampled { $0 * 2 }.points.map(\.y) == [0, 0.5, 1, 1, 1])
    }

    @Test func readsTheChoiceAsSaved() throws {
        let choice = try JSONDecoder().decode(TransitionChoice.self, from: try fixture("transition-choice"))
        #expect(choice.style == .blend)
        #expect(choice.beats == 8)
        #expect(choice.outShift == 0 && choice.inShift == 0)
        let mix = try #require(choice.mix)
        #expect(mix.volume == .overlap)
        #expect(mix.eq == .swapEnd)
        #expect(mix.filter == .lowPassIn)
        #expect(mix.customEQ?.a.points.count == 2)
        let again = try JSONDecoder().decode(TransitionChoice.self, from: JSONEncoder().encode(choice))
        #expect(again == choice)
    }

    @Test func unknownValuesFallBackInsteadOfDroppingTheChoice() throws {
        let json = #"{"style":"echo","beats":16,"outShift":-4,"mix":{"volume":"fromTheFuture","eq":"swapStart","filter":42}}"#
        let choice = try JSONDecoder().decode(TransitionChoice.self, from: Data(json.utf8))
        #expect(choice.style == .echo)
        #expect(choice.outShift == -4)
        #expect(choice.mix?.volume == .even)
        #expect(choice.mix?.eq == .swapStart)
        #expect(choice.mix?.filter == TransitionMix.Filter.none)
        // A mix that can't be read at all leaves the style's own.
        let broken = try JSONDecoder().decode(TransitionChoice.self, from: Data(#"{"style":"cut","beats":4,"mix":[1]}"#.utf8))
        #expect(broken.mix == nil)
    }

    @Test func zeroShiftsAndNoMixAreLeftOut() throws {
        let data = try JSONEncoder().encode(TransitionChoice(style: .fade, beats: 32))
        let object = try #require(try JSONSerialization.jsonObject(with: data) as? [String: Any])
        #expect(Set(object.keys) == ["style", "beats"])
    }
}

@Suite struct FlowByPlaceTests {
    @Test func theMixIsMadeByThePlaceInTheSong() {
        // B comes in at 10 s of its own, played 5 % slower, over 4 beats of 0.5 s.
        let plan = FlowPlan(style: .fade, outStart: 100, outEnd: 102, inStart: 10, rate: 0.95, beat: 0.5, beats: 4)
        #expect(plan.atA(99) == .neutral)
        #expect(plan.atA(101) == plan.fx(at: 1).a)
        #expect(plan.atA(102).gain == 0)
        #expect(plan.atB(9.9).gain == 0)
        #expect(abs(plan.atB(10.95).gain - plan.fx(at: 1).b.gain) < 1e-5)
        #expect(plan.atB(11.91) == .neutral)
        // A at a tempo of its own (×1.25): the transition takes less time on the clock.
        #expect(abs(plan.atB(10 + 0.95 / 1.25, rateA: 1.25).gain - plan.fx(at: 1).b.gain) < 1e-5)
    }

    @Test func aLateStartLeadsForTheBeatsThatAreLeft() {
        var plan = FlowPlan(style: .fade, outStart: 100, outEnd: 102, inStart: 10, rate: 1, beat: 0.5, beats: 4)
        plan.leadBeats = 8
        #expect(plan.leading(from: 95).leadBeats == 8)
        #expect(plan.leading(from: 98.2).leadBeats == 3)
        #expect(plan.leading(from: 100).leadBeats == 0)
    }

    @Test func sungLinesComeFromTheLyrics() throws {
        let lyrics = Lyrics(lines: [LyricLine(time: 10, text: "Some words here"), LyricLine(time: 12, text: "♪"), LyricLine(time: 20, text: "More"),
                                    LyricLine(time: 20.5, text: "words"), LyricLine(text: "untimed"), LyricLine(time: 60, text: "The last one")])
        let lines = try #require(SungLine.of(lyrics.moved(ms: 500)))
        #expect(lines.map(\.start) == [10.5, 20.5, 21, 60.5])
        #expect(abs(lines[0].end - 12.27) < 1e-9)
        #expect(lines[1].end == 21)
        #expect(SungLine.of(Lyrics(lines: [LyricLine(text: "words")])) == nil)
        #expect(SungLine.of(nil) == nil)
    }
}
