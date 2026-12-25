import Foundation
import Testing
@testable import SonglessLogic

/// The transition editor's logic without a screen: what a change does to what is picked (`TransitionDraft`).
struct TransitionEditsTests {
    private static let edges = FlowEdges(startA: 0, endA: 180, startB: 0, endB: 200, repeats: false)

    private static func grid(_ bpm: Double, _ first: Double, _ beats: Int) -> BeatGrid {
        BeatGrid(bpm: bpm, firstBeat: first, barPhase: 0, confidence: 1, energy: (0..<beats).map { 0.3 + 0.05 * Float($0 / 16 % 3) })
    }

    private static let a: FlowInfo = {
        var info = FlowInfo(intro: grid(120, 0.1, 80), tail: grid(120, 121.1, 116), lead: 0, length: 180)
        info.place = grid(120, 75.1, 120)
        return info
    }()
    private static let b: FlowInfo = {
        var info = FlowInfo(intro: grid(122, 0.3, 88), tail: grid(122, 140, 110), lead: 0.2, length: 200)
        info.place = grid(122, 45.05, 120)
        return info
    }()

    /// As the editor plans: the pieces around the places only where one counts.
    private static func plan(_ draft: TransitionDraft) -> FlowPlan? {
        let held = draft.current.fitted(edges)
        var (a, b) = (a, b)
        if held.outAt == nil { a.place = nil }
        if held.inAt == nil { b.place = nil }
        return FlowPlanner.plan(a: a, b: b, aEnd: 180, choice: held, rateA: 1, rateB: 1, taste: draft.version == .experimental ? FlowTaste() : nil, edges: edges)
    }

    private static func draft(_ version: FlowVersion = .classic, _ choice: TransitionChoice = TransitionChoice()) -> TransitionDraft {
        TransitionDraft(version: version, classic: version == .classic ? choice : TransitionChoice(), gentle: version == .experimental ? choice : TransitionChoice())
    }

    @Test func aPlaceStaysThroughEverythingElse() throws {
        for version in FlowVersion.allCases {
            var draft = Self.draft(version)
            let first = try #require(Self.plan(draft))
            draft.place(first, Self.edges, leaving: true, at: 90_110, sure: true)
            // The other song stays where it was shown, and the way too.
            #expect(draft.current.outAt == 90_110 && draft.current.inAt == TransitionPlaces.ms(first.inStart))
            let moved = try #require(Self.plan(draft))
            #expect(moved.way == first.way && moved.beats == first.beats && moved.outStart == 90.11)
            draft.place(moved, Self.edges, leaving: false, at: 60_250, sure: true)

            func check(_ what: String) throws {
                let plan = try #require(Self.plan(draft))
                #expect(plan.outStart == 90.11 && plan.inStart == 60.25, "\(version) \(what)")
            }
            try check("placed")
            for beats in [1, 6, 14, 32, 0] {
                draft.beats(beats, shown: Self.plan(draft))
                try check("\(beats) beats")
                if beats > 0 { #expect(Self.plan(draft)?.beats == beats) }
            }
            if version == .classic {
                for style in TransitionStyle.allCases {
                    draft.style(style, shown: Self.plan(draft))
                    try check(style.rawValue)
                }
                let last = draft.current.style
                draft.mix(.of(.blend), shown: Self.plan(draft))
                #expect(draft.current.style == last && draft.current.mix != nil)
                try check("parts")
                draft.style(.auto, shown: Self.plan(draft))
                // Parts belong to a style of their own.
                draft.mix(.of(.echo), shown: Self.plan(draft))
                #expect(draft.current.style == .blend && draft.current.mix == .of(.echo))
                draft.style(.auto, shown: Self.plan(draft))
                #expect(draft.current.mix == nil && draft.current.isAutomaticLength)
                try check("automatic again")
            } else {
                for blend in FlowBlend.allCases {
                    draft.blend(blend, shown: Self.plan(draft))
                    try check(blend.rawValue)
                }
            }
            for next in [FlowVersion.classic, .experimental, .classic, .experimental] {
                draft.turn(to: next, shown: Self.plan(draft))
                try check("to \(next)")
            }
            // Reset: here at once, and there with the next turn.
            draft.reset()
            #expect(!draft.isMoved)
            draft.turn(to: draft.version == .classic ? .experimental : .classic, shown: Self.plan(draft))
            #expect(!draft.isMoved && !draft.classic.hasPlace && !draft.gentle.hasPlace)
        }
    }

    /// Steps there and back end on the same ms, a fine one is kept through steps by beats.
    @Test func stepsKeepWhatTheyAreOffTheBeat() throws {
        var draft = Self.draft()
        var shown = try #require(Self.plan(draft))
        draft.place(shown, Self.edges, leaving: true, at: 90_100, sure: true)
        shown = try #require(Self.plan(draft))
        func step(_ step: PlaceStep, _ count: Int) {
            let at = TransitionPlaces.moved(TransitionPlaces.ms(shown.outStart), grid: Self.a.place, step: step, count: count)
            draft.place(shown, Self.edges, leaving: true, at: at, sure: true)
            shown = Self.plan(draft)!
        }
        step(.fine, 1)
        #expect(draft.current.outAt == 90_110)
        for _ in 0..<7 { step(.beat, 1) }
        step(.quarter, 2)
        step(.bar, -3)
        #expect(draft.current.outAt == 90_110 + 3500 + 250 - 6000)
        step(.bar, 3); step(.quarter, -2)
        for _ in 0..<7 { step(.beat, -1) }
        #expect(draft.current.outAt == 90_110)
        // No further than it may go.
        step(.bar, 1000)
        #expect(draft.current.outAt == 179_000)
        step(.bar, -1000)
        #expect(draft.current.outAt == 5000)
    }

    /// A choice from before, moved by beats: whatever is changed, the songs stay where they were shown.
    @Test func oldShiftsBecomePlacesAtTheFirstChange() throws {
        let old = TransitionChoice(style: .blend, beats: 16, outShift: -8, inShift: 4)
        let shown = try #require(Self.plan(Self.draft(.classic, old)))
        let (out, into) = (TransitionPlaces.ms(shown.outStart), TransitionPlaces.ms(shown.inStart))
        let changes: [(inout TransitionDraft) -> Void] = [
            { $0.beats(32, shown: shown) }, { $0.style(.echo, shown: shown) }, { $0.mix(.of(.filter), shown: shown) }, { $0.turn(to: .experimental, shown: shown) },
        ]
        for change in changes {
            var draft = Self.draft(.classic, old)
            change(&draft)
            #expect(draft.current.outAt == out && draft.current.inAt == into && draft.current.outShift == 0 && draft.current.inShift == 0)
        }
        // Only opened: as it was. Reset: gone, the rest stays.
        var draft = Self.draft(.classic, old)
        #expect(draft.isMoved && draft.current == old)
        #expect(draft.kept(shown, sure: true) == TransitionChoice(style: .blend, beats: 16, outShift: -8, inShift: 4, version: .classic))
        draft.reset()
        #expect(draft.current == TransitionChoice(style: .blend, beats: 16))
    }

    @Test func aPairNobodyMovedStaysWithFlow() throws {
        var draft = Self.draft()
        let shown = try #require(Self.plan(draft))
        draft.turn(to: .experimental, shown: shown)
        #expect(draft.current == TransitionChoice() && draft.classic == TransitionChoice())
        draft.turn(to: .classic, shown: Self.plan(draft))
        #expect(draft.classic == TransitionChoice() && draft.gentle == TransitionChoice() && draft.version == .classic && !draft.isEdited)
        draft.beats(12, shown: shown)
        #expect(draft.current == TransitionChoice(beats: 12))
        #expect(draft.kept(Self.plan(draft), sure: true) == TransitionChoice(beats: 12, version: .classic))
        // A length someone picked goes along, nothing else.
        draft.turn(to: .experimental, shown: Self.plan(draft))
        #expect(draft.current == TransitionChoice(beats: 12))
        draft.style(.fade, shown: Self.plan(draft))
        #expect(draft.classic.style == .fade && draft.gentle.style == .auto)
    }

    private struct Turns: Decodable {
        struct Step: Decodable { var turn: Bool?, beats: Int?, style: TransitionStyle?, tempo: Double?, outAt: Int?, sure: Bool?, reset: Bool? }
        struct Case: Decodable {
            var name: String, flow: FlowVersion, opened: TransitionChoice, fresh: TransitionChoice, steps: [Step]
            var now: TransitionChoice, other: TransitionChoice, edited: Bool
        }
        var outStart: Double, inStart: Double, beats: Int, cases: [Case]
    }

    /// The shared cases (Fixtures/transition-turns.json), which Windows runs too: only looking at the other Flow is never a change,
    /// and a length goes along only once it was picked: one that a move wrote down never replaces a kept one.
    @Test func turningBetweenTheFlows() throws {
        let root = try JSONDecoder().decode(Turns.self, from: fixture("transition-turns"))
        #expect(root.cases.count >= 35)
        let shown = FlowPlan(style: .fade, outStart: root.outStart, outEnd: 180, inStart: root.inStart, rate: 1, beat: 0.5, beats: root.beats)
        for c in root.cases {
            let isClassic = c.flow == .classic
            var draft = TransitionDraft(version: c.flow, classic: isClassic ? c.opened : c.fresh, gentle: isClassic ? c.fresh : c.opened)
            #expect(!draft.isEdited, "\(c.name)")
            for step in c.steps {
                if step.turn != nil { draft.turn(to: draft.version == .classic ? .experimental : .classic, shown: shown) }
                if let beats = step.beats { draft.beats(beats, shown: shown) }
                if let style = step.style { draft.style(style, shown: shown) }
                if let tempo = step.tempo { draft.tempo(TempoPick(match: false, rate: tempo), shown: shown) }
                if let place = step.outAt { draft.place(shown, Self.edges, leaving: true, at: place, sure: step.sure == true) }
                if step.reset != nil { draft.reset() }
            }
            #expect(draft.current == c.now, "\(c.name)")
            #expect((draft.version == .classic ? draft.gentle : draft.classic) == c.other, "\(c.name), the other")
            #expect(draft.isEdited == c.edited, "\(c.name)")
        }
    }

    /// What Save keeps, read again and planned again, is what was shown.
    @Test func whatIsSavedIsWhatWasShown() throws {
        for version in FlowVersion.allCases {
            var draft = Self.draft(version)
            draft.place(try #require(Self.plan(draft)), Self.edges, leaving: true, at: 101_337, sure: true)
            draft.beats(14, shown: Self.plan(draft))
            let shown = try #require(Self.plan(draft))
            let kept = draft.kept(shown, sure: true)
            #expect(kept.version == version && kept.outAt == 101_337 && kept.beats == 14)
            #expect(version == .classic ? kept.blend == nil : kept.blend == shown.score?.blend)
            let read = try JSONDecoder().decode(TransitionChoice.self, from: JSONEncoder().encode(kept))
            let again = Self.draft(version, read)
            #expect(Self.plan(again) == shown)
            #expect(again.kept(shown, sure: true) == kept)
        }
        // Planned while the beat is still being measured: neither the way nor the length is written down.
        var draft = Self.draft()
        let shown = try #require(Self.plan(draft))
        draft.place(shown, Self.edges, leaving: true, at: 90_000, sure: false)
        #expect(draft.current.isAutomaticLength && draft.current.recipe == nil)
        #expect(draft.kept(Self.plan(draft), sure: false) == TransitionChoice(version: .classic, outAt: 90_000, inAt: TransitionPlaces.ms(shown.inStart)))
    }

    /// Saved before the beat at the new places was known: once it is, both songs are on their bars, with way and length.
    @MainActor @Test func savedBeforeTheBeatWasKnownItIsFinishedLater() async throws {
        for version in FlowVersion.allCases {
            for had in [(a: true, b: true), (a: false, b: true), (a: false, b: false)] {
                // Let go where nothing is measured yet; `measured` counts the pieces that were waited for.
                var ready = (a: false, b: false), measured: [Bool] = []
                func around(_ choice: TransitionChoice) -> (a: FlowPlace, b: FlowPlace) {
                    let held = choice.fitted(Self.edges)
                    var (infoA, infoB) = (Self.a, Self.b)
                    if held.outAt == nil || !ready.a || !had.a { infoA.place = nil }
                    if held.inAt == nil || !ready.b || !had.b { infoB.place = nil }
                    return (FlowPlace(info: infoA, stretch: held.outAt == nil ? nil : 75, isReady: held.outAt == nil || ready.a),
                            FlowPlace(info: infoB, stretch: held.inAt == nil ? nil : 45, isReady: held.inAt == nil || ready.b))
                }
                func plan(_ draft: TransitionDraft) -> FlowPlan? {
                    let known = around(draft.current)
                    return FlowPlanner.plan(a: known.a.info, b: known.b.info, aEnd: 180, choice: draft.current.fitted(Self.edges), rateA: 1, rateB: 1,
                                            taste: draft.version == .experimental ? FlowTaste() : nil, edges: Self.edges)
                }
                var draft = Self.draft(version)
                let first = try #require(plan(draft))
                draft.place(first, Self.edges, leaving: true, at: 90_900, sure: true)
                draft.place(try #require(plan(draft)), Self.edges, leaving: false, at: 60_700, sure: false)
                let saved = draft.kept(plan(draft), sure: false)
                let whole = try #require(await draft.finished(toBar: (90_900, 60_700), Self.edges, around: around, plan: plan) { pieces in
                    for piece in pieces {
                        measured.append(piece.leaving)
                        #expect(piece.start == (piece.leaving ? 75 : 45))
                        if piece.leaving { ready.a = true } else { ready.b = true }
                    }
                })
                #expect(measured == [true, false])
                // On its bar where there is a beat, else where it was let go.
                #expect(whole.outAt == (had.a ? TransitionPlaces.atBar(90_900, grid: Self.a.place) : 90_900))
                #expect(whole.inAt == (had.b ? TransitionPlaces.atBar(60_700, grid: Self.b.place) : 60_700))
                #expect(!had.a || whole.outAt != 90_900)
                #expect(!had.b || whole.inAt != 60_700)
                #expect(whole.version == version && whole.beats == first.beats)
                if had.a, had.b {
                    #expect(version == .classic ? whole.recipe != nil : whole.blend != nil)
                } else if !had.b {
                    // Nothing came to be known: as it was saved.
                    #expect(whole == saved)
                }
            }
        }
    }

    /// The beat was known a moment before Save, but the song not on its bar yet. And a bar that belongs to the next piece has
    /// that one measured too.
    @MainActor @Test func aPlaceOnItsWayToTheBarGetsThere() async throws {
        for known in [[90.0, 75], [90.0], []] {
            var draft = Self.draft(), ready = Set(known), measured: [TimeInterval] = []
            draft.place(try #require(Self.plan(draft)), Self.edges, leaving: true, at: 100_050, sure: true)
            func around(_ choice: TransitionChoice) -> (a: FlowPlace, b: FlowPlace) {
                let start = TransitionPlaces.stretchAt(Double(choice.outAt ?? 0) / 1000, length: 180)
                var info = Self.a
                if !ready.contains(start) { info.place = nil }
                return (FlowPlace(info: info, stretch: start, isReady: ready.contains(start)), FlowPlace(info: Self.b, stretch: nil, isReady: true))
            }
            let whole = await draft.finished(toBar: (100_050, nil), Self.edges, around: around, plan: Self.plan) {
                for piece in $0 {
                    measured.append(piece.start)
                    ready.insert(piece.start)
                }
            }
            #expect(measured == [90.0, 75].filter { !known.contains($0) })
            #expect(whole?.outAt == TransitionPlaces.atBar(100_050, grid: Self.a.place) && whole?.outAt == 99_100)
            #expect(whole?.recipe != nil && whole?.isAutomaticLength == false)
        }
    }

    /// Moved since it was let go, or nothing to be had (each piece is asked for once): it stays.
    @MainActor @Test func onlyWhatWasLetGoGoesToItsBar() async throws {
        var draft = Self.draft()
        draft.place(try #require(Self.plan(draft)), Self.edges, leaving: true, at: 90_900, sure: true)
        func around(_ choice: TransitionChoice) -> (a: FlowPlace, b: FlowPlace) {
            (FlowPlace(info: Self.a, stretch: nil, isReady: true), FlowPlace(info: Self.b, stretch: nil, isReady: true))
        }
        let moved = await draft.finished(toBar: (90_000, nil), Self.edges, around: around, plan: Self.plan) { _ in Issue.record("nothing to measure") }
        #expect(moved?.outAt == 90_900)
        var asked = 0
        func never(_ choice: TransitionChoice) -> (a: FlowPlace, b: FlowPlace) {
            var info = Self.a
            info.place = nil
            return (FlowPlace(info: info, stretch: 75, isReady: false), FlowPlace(info: Self.b, stretch: nil, isReady: true))
        }
        let left = await draft.finished(toBar: (90_900, nil), Self.edges, around: never, plan: Self.plan) { asked += $0.count }
        #expect(asked == 1 && left?.outAt == 90_900)
    }

    /// A song too short to be moved stays as it is.
    @Test func aSongTooShortToBeMoved() throws {
        var draft = Self.draft()
        let shown = try #require(Self.plan(draft))
        var edges = Self.edges
        edges.endB = 4
        draft.place(shown, edges, leaving: false, at: 1000, sure: true)
        #expect(draft == Self.draft())
    }
}
