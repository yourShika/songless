import Foundation
import Testing
@testable import SonglessLogic

/// Places chosen in two songs and exact lengths (`TransitionPlaces`). The shared cases are in
/// Fixtures/transition-places.json, which Windows runs too (and writes: TransitionPlacesTests.cs): times within half a
/// millisecond, all else equal.
struct TransitionPlacesTests {
    // MARK: The shared cases

    struct Edges: Decodable {
        var startA: Double, endA: Double, startB: Double, endB: Double?, repeats: Bool
        var value: FlowEdges { FlowEdges(startA: startA, endA: endA, startB: startB, endB: endB, repeats: repeats) }
    }

    private struct Read: Codable, Equatable {
        var style: String, beats: Int, outShift: Int, inShift: Int
        var outAt: Int?, inAt: Int?, recipe: String?, blend: String?

        init(_ c: TransitionChoice) {
            (style, beats, outShift, inShift) = (c.style.rawValue, c.beats, c.outShift, c.inShift)
            (outAt, inAt, recipe, blend) = (c.outAt, c.inAt, c.recipe?.rawValue, c.blend?.rawValue)
        }
    }

    private struct Shared: Decodable {
        struct Fitted: Decodable {
            var name: String, choice: TransitionChoice, edges: Edges, now: Double?, need: Double, passed: Bool
            var outAt: Int?, inAt: Int?, recipe: FlowRecipe?
        }
        struct Stretch: Decodable { var place: Double, length: Double?, tail: Double, start: Double, usesTail: Bool, usesIntro: Bool }
        struct Step: Decodable { var grid: String?, step: String, from: Int, count: Int, rate: Double, to: Int }
        struct Bar: Decodable { var grid: String?, from: Int, to: Int }
        struct Range: Decodable { var choice: TransitionChoice, edges: Edges, leaving: Bool, first: Int?, last: Int? }
        struct Length: Decodable { var name: String, choice: TransitionChoice, tail: String?, place: String?, intro: String?, edges: Edges, effects: Bool, takes: Bool }
        struct Side: Decodable { var intro: String?, tail: String?, place: String?, lead: Double, length: Double?, sung: [[Double]]? }
        struct Expected: Decodable {
            var style: TransitionStyle, recipe: FlowRecipe?, blend: FlowBlend?, beats: Int, lead: Int
            var outStart: Double, outEnd: Double, inStart: Double, rate: Double, sounds: [[Double]]
        }
        struct Plan: Decodable {
            var name: String, a: Side, b: Side, edges: Edges, choice: TransitionChoice, effects: Bool
            var rateA: Double, rateB: Double, taste: FlowTaste?, expect: Expected
        }
        var fitted: [Fitted], stretch: [Stretch], steps: [Step], bars: [Bar], range: [Range], length: [Length]
        var grids: [String: BeatGrid], plan: [Plan]
    }

    private static let shared = Result { try JSONDecoder().decode(Shared.self, from: fixture("transition-places")) }

    private static func object(_ choice: TransitionChoice) throws -> NSDictionary {
        try #require(try JSONSerialization.jsonObject(with: JSONEncoder().encode(choice)) as? NSDictionary)
    }

    private static func again(_ choice: TransitionChoice) throws -> TransitionChoice {
        try JSONDecoder().decode(TransitionChoice.self, from: JSONEncoder().encode(choice))
    }

    @Test func whatIsReadAndWritten() throws {
        let root = try #require(try JSONSerialization.jsonObject(with: fixture("transition-places")) as? [String: Any])
        let cases = try #require(root["json"] as? [[String: Any]])
        #expect(cases.count > 100)
        for c in cases {
            let text = try #require(c["text"] as? String)
            let choice = try JSONDecoder().decode(TransitionChoice.self, from: Data(text.utf8))
            let read = try JSONDecoder().decode(Read.self, from: JSONSerialization.data(withJSONObject: try #require(c["read"])))
            #expect(read == Read(choice), "\(text)")
            #expect(try Self.object(choice) == (try #require(c["written"] as? NSDictionary)), "\(text)")
            // There and back it is the same choice.
            #expect(try Self.again(choice) == choice, "\(text)")
        }
    }

    @Test func whichPlacesCount() throws {
        let cases = try Self.shared.get().fitted
        #expect(cases.count >= 25)
        for c in cases {
            let fitted = c.choice.fitted(c.edges.value, now: c.now, need: c.need, passed: c.passed)
            #expect(fitted.outAt == c.outAt && fitted.inAt == c.inAt && fitted.recipe == c.recipe, "\(c.name)")
            // Nothing else about it changes.
            #expect(fitted.withoutPlaces() == c.choice.withoutPlaces(), "\(c.name)")
        }
    }

    @Test func whichPieceIsMeasured() throws {
        for c in try Self.shared.get().stretch {
            #expect(TransitionPlaces.stretchAt(c.place, length: c.length) == c.start)
            let grid = { BeatGrid(bpm: 120, firstBeat: $0, barPhase: 0, confidence: 1, energy: [Float](repeating: 0.4, count: 110)) }
            let info = FlowInfo(intro: grid(0.2), tail: grid(c.tail), lead: 0, length: nil)
            #expect((TransitionPlaces.knownAt(info, place: c.place, leaving: true) != nil) == c.usesTail)
            #expect((TransitionPlaces.knownAt(info, place: c.place, leaving: false) != nil) == c.usesIntro)
        }
    }

    @Test func theStepsOfTheEditor() throws {
        let root = try Self.shared.get()
        for c in root.steps {
            let step = try #require(PlaceStep(rawValue: c.step))
            #expect(TransitionPlaces.moved(c.from, grid: c.grid.flatMap { root.grids[$0] }, step: step, count: c.count, rate: c.rate) == c.to, "\(c)")
        }
        for c in root.bars { #expect(TransitionPlaces.atBar(c.from, grid: c.grid.flatMap { root.grids[$0] }) == c.to, "\(c)") }
        for c in root.range {
            let range = c.choice.range(c.edges.value, leaving: c.leaving)
            #expect(range?.lowerBound == c.first && range?.upperBound == c.last, "\(c)")
        }
    }

    /// The editor offers a length only where one is heard (`takesLength`).
    @Test func whereALengthIsHeard() throws {
        let root = try Self.shared.get()
        #expect(root.length.count >= 24)
        for c in root.length {
            func grid(_ name: String?) -> BeatGrid? { name.flatMap { root.grids[$0] } }
            let held = c.choice.fitted(c.edges.value)
            #expect(held.takesLength(grid(c.tail), effects: c.effects) == c.takes, "\(c.name)")
            // And that is so: as the editor plans it, at two lengths.
            var a = FlowInfo(intro: nil, tail: grid(c.tail), lead: 0, length: 180), b = FlowInfo(intro: grid(c.intro), tail: nil, lead: 0.2, length: 200)
            (a.place, b.place) = (grid(c.place), grid(c.intro))
            func heard(_ beats: Int) throws -> TimeInterval {
                var choice = held
                choice.beats = beats
                return try #require(FlowPlanner.plan(a: a, b: b, aEnd: c.edges.endA, choice: choice, effects: c.effects, rateA: 1, rateB: 1, edges: c.edges.value)
                    ?? FlowPlanner.fallbackFade(aEnd: c.edges.endA, earliest: 0, inStart: 0.2)).length
            }
            let (short, long) = (try heard(4), try heard(8))
            #expect((abs(long - short) > 1) == c.takes, "\(c.name): \(short) s and \(long) s")
        }
    }

    @Test func thePlansAtChosenPlaces() throws {
        let root = try Self.shared.get()
        #expect(root.plan.count >= 60)
        func info(_ side: Shared.Side) -> FlowInfo {
            func grid(_ name: String?) -> BeatGrid? { name.flatMap { root.grids[$0] } }
            var info = FlowInfo(intro: grid(side.intro), tail: grid(side.tail), lead: side.lead, length: side.length)
            info.place = grid(side.place)
            info.sung = side.sung?.map { SungLine(start: $0[0], end: $0[1]) }
            return info
        }
        for c in root.plan {
            let plan = FlowPlanner.plan(a: info(c.a), b: info(c.b), aEnd: c.edges.endA, choice: c.choice, effects: c.effects, rateA: c.rateA, rateB: c.rateB,
                                        taste: c.taste, edges: c.edges.value)
            guard let plan else {
                Issue.record("\(c.name): no plan")
                continue
            }
            let e = c.expect
            #expect(plan.style == e.style && plan.recipe == e.recipe && plan.score?.blend == e.blend, "\(c.name): \(plan.way)")
            #expect(plan.beats == e.beats && plan.leadBeats == e.lead, "\(c.name): \(plan.beats)")
            #expect(abs(plan.outStart - e.outStart) < 0.0005 && abs(plan.outEnd - e.outEnd) < 0.0005 && abs(plan.inStart - e.inStart) < 0.0005, "\(c.name)")
            #expect(abs(plan.rate - e.rate) < 1e-6, "\(c.name)")
            for sound in e.sounds {
                var mine: [Float]
                if plan.score != nil {
                    let (a, b) = plan.fx(at: sound[0] * plan.length)
                    mine = [a.gain, a.tone.bass, a.tone.mid, a.tone.air, a.width, a.room, b.gain, b.tone.bass, b.tone.mid, b.tone.air]
                } else {
                    let t = sound[0] * plan.beat
                    let (a, b) = t < 0 ? (plan.before(t), FlowFX()) : plan.fx(at: t)
                    mine = [a.gain, a.dry, a.highPass, a.lowPass, a.echoSend, a.echoFeedback, b.gain, b.highPass, b.lowPass]
                }
                for (x, y) in zip(mine, sound.dropFirst()) { #expect(abs(Double(x) - y) <= max(0.002, abs(y) * 1e-4), "\(c.name) at \(sound[0])") }
            }
        }
    }

    // MARK: What must hold at any place

    private struct Songs: Decodable {
        struct Pair: Decodable { var a: FlowInfo, b: FlowInfo }
        var cases: [Pair]
    }

    /// The same numbers every run.
    private struct Dice: RandomNumberGenerator {
        var state: UInt64
        mutating func next() -> UInt64 {
            state = state &* 6_364_136_223_846_793_005 &+ 1_442_695_040_888_963_407
            return state ^ (state >> 29)
        }
    }

    private struct Anywhere {
        var a: FlowInfo, b: FlowInfo, outAt: Int, inAt: Int, edges: FlowEdges
    }

    /// Two songs of the chooser's made-up ones, their measured pieces as if they lay around the places.
    private static func anywhere(_ count: Int, _ dice: inout Dice) throws -> [Anywhere] {
        let root = URL(fileURLWithPath: #filePath).deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent()
        let file = root.appendingPathComponent("windows/tests/OpenMusic.Core.Tests/Fixtures/flow-chooser.json")
        let pairs = try JSONDecoder().decode(Songs.self, from: Data(contentsOf: file)).cases
        return (0..<count).map { i in
            var (a, b) = (pairs[i % pairs.count].a, pairs[(i * 7 + i / pairs.count) % pairs.count].b)
            (a.place, a.tail) = (a.tail, nil)
            b.place = b.intro
            b.place?.firstBeat += 60
            b.lead = 0.2
            if Int.random(in: 0..<10, using: &dice) == 0 { if Bool.random(using: &dice) { a.place = nil } else { a.place?.confidence = 0.1 } }
            if Int.random(in: 0..<10, using: &dice) == 0 { if Bool.random(using: &dice) { b.place = nil } else { b.place?.confidence = 0.1 } }
            let edges = FlowEdges(startA: 0, endA: Int.random(in: 0..<3, using: &dice) == 0 ? 178 : 360, startB: 0,
                                  endB: Int.random(in: 0..<3, using: &dice) == 0 ? 112 : 300, repeats: false)
            return Anywhere(a: a, b: b, outAt: Int.random(in: 125_000..<Int(min(edges.endA, 180) * 1000) - 1000, using: &dice),
                            inAt: Int.random(in: 61_000..<106_000, using: &dice), edges: edges)
        }
    }

    @Test func everyPlanStartsAtThePlacesToTheMillisecond() throws {
        var dice = Dice(state: 20_261_223)
        for song in try Self.anywhere(700, &dice) {
            var choice = TransitionChoice(style: Bool.random(using: &dice) ? .auto : TransitionStyle.allCases.randomElement(using: &dice)!,
                                          beats: Int.random(in: 0..<3, using: &dice) == 0 ? 0 : Int.random(in: 1...64, using: &dice), outAt: song.outAt, inAt: song.inAt)
            if choice.style == .auto, Int.random(in: 0..<4, using: &dice) == 0 { choice.recipe = FlowRecipe.allCases.randomElement(using: &dice) }
            let experimental = Bool.random(using: &dice)
            if experimental, Int.random(in: 0..<3, using: &dice) == 0 { choice.blend = FlowBlend.allCases.randomElement(using: &dice) }
            func rate() -> Double { Int.random(in: 0..<4, using: &dice) == 0 ? 0.8 + Double(Int.random(in: 0..<50, using: &dice)) / 100 : 1 }
            let (rateA, rateB) = (rate(), rate())
            let plan = FlowPlanner.plan(a: song.a, b: song.b, aEnd: song.edges.endA, choice: choice, effects: Int.random(in: 0..<6, using: &dice) != 0,
                                        earliest: Int.random(in: 0..<5, using: &dice) == 0 ? song.edges.endA - 3 : nil, rateA: rateA, rateB: rateB,
                                        taste: experimental ? FlowTaste() : nil, edges: song.edges)
            guard let plan else {
                Issue.record("no plan: \(choice) \(song.edges)")
                continue
            }
            let what = "\(choice) \(song.edges) \(rateA) \(rateB): \(plan.way) \(plan.outStart)–\(plan.outEnd), \(plan.beats)"
            #expect(plan.outStart == Double(song.outAt) / 1000 && plan.inStart == Double(song.inAt) / 1000, "\(what)")
            #expect(plan.outEnd > plan.outStart && plan.outEnd <= song.edges.endA + 0.001 && plan.beats >= 1, "\(what)")
            // The next song is still there after it, a second at least (the shortest transition is one beat).
            if plan.beats > 1 { #expect(plan.inStart + plan.length / rateA * plan.rate <= song.edges.endB! - 0.99, "\(what)") }
            if choice.beats > 0, plan.style != .cut { #expect(plan.beats <= choice.beats, "\(what)") }
            if choice.style == .cut { #expect(plan.style == .cut, "\(what)") }
        }
    }

    /// The length that was picked is the one that plays, where there is room for it.
    @Test func everyLengthPlaysAsPicked() throws {
        let grids = try Self.shared.get().grids
        var a = FlowInfo(intro: nil, tail: grids["tail"], lead: 0, length: 180), b = FlowInfo(intro: grids["intro"], tail: nil, lead: 0, length: 200)
        (a.place, b.place) = (grids["a120"], grids["b122"])
        for beats in 1...TransitionChoice.mostBeats {
            for style in [TransitionStyle.auto, .blend, .filter, .echo, .fade] {
                for taste in [nil, FlowTaste()] {
                    let plan = try #require(FlowPlanner.plan(a: a, b: b, aEnd: 180, choice: TransitionChoice(style: style, beats: beats, outAt: 90_100, inAt: 60_397),
                                                             rateA: 1, rateB: 1, taste: taste, edges: Self.whole))
                    #expect(plan.beats == beats && plan.outStart == 90.1 && abs(plan.outEnd - (90.1 + Double(beats) * 0.5)) < 1e-9, "\(style) \(beats)")
                    #expect(plan.fx(at: plan.length / 2).b.gain.isFinite && (0...1).contains(plan.before(-0.01).gain))
                }
            }
        }
    }

    private static let whole = FlowEdges(startA: 0, endA: 180, startB: 0, endB: 200, repeats: false)

    /// The place in the ending song was passed, and it has no beat to its end: the next song comes in at its own place all the
    /// same, and something of it is left.
    @Test func theNextSongsPlaceCountsWithoutTheOther() throws {
        let a = FlowInfo(intro: nil, tail: nil, lead: 0, length: 180)
        var b = FlowInfo(intro: try Self.shared.get().grids["intro"], tail: nil, lead: 0.4, length: 200)
        b.place = try Self.shared.get().grids["b122"]
        for style in [TransitionStyle.auto, .blend, .filter, .fade] {
            for rateB in [1, 1.25] {
                func plan(_ beats: Int, _ inAt: Int) throws -> FlowPlan {
                    try #require(FlowPlanner.plan(a: a, b: b, aEnd: 180, choice: TransitionChoice(style: style, beats: beats, inAt: inAt), rateA: 1, rateB: rateB, edges: Self.whole))
                }
                let whole = try plan(0, 60_397), short = try plan(32, 194_000)
                #expect(whole.inStart == 60.397 && whole.outEnd == 180, "\(style) \(rateB)")
                #expect(short.inStart == 194 && short.inStart + short.length * short.rate <= 199.001 && short.beats == (rateB == 1 ? 10 : 8), "\(style) \(rateB): \(short.beats)")
            }
        }
    }

    /// What Save keeps is the whole of it: planned again elsewhere (the lyrics not loaded, a place 10 ms or a bar further), it
    /// is the same way and the same length.
    @Test func whatIsKeptPlaysTheSameEverywhere() throws {
        var dice = Dice(state: 7)
        for song in try Self.anywhere(250, &dice) {
            for taste in [nil, FlowTaste()] {
                func plan(_ choice: TransitionChoice) throws -> FlowPlan {
                    try #require(FlowPlanner.plan(a: song.a, b: song.b, aEnd: song.edges.endA, choice: choice, rateA: 1, rateB: 1, taste: taste, edges: song.edges))
                }
                let choice = TransitionChoice(outAt: song.outAt, inAt: song.inAt)
                let shown = try plan(choice)
                let saved = try Self.again(shown.kept(choice))
                #expect(saved == shown.kept(choice))
                #expect(saved.isAutomaticLength == (shown.style == .cut))
                let played = try plan(saved)
                #expect(played.outStart == shown.outStart && played.inStart == shown.inStart && played.beats == shown.beats && played.style == shown.style)
                #expect(played.recipe == shown.recipe && played.score?.blend == shown.score?.blend && abs(played.outEnd - shown.outEnd) < 1e-9)
                // Saved again, nothing changes.
                #expect(played.kept(saved) == saved)
                for further in [10, -10, 2000] where Double(song.outAt + further + 100) + shown.length * 1000 <= song.edges.endA * 1000 {
                    var moved = saved
                    moved.outAt = song.outAt + further
                    let there = try plan(moved)
                    #expect(there.beats == shown.beats && there.recipe == shown.recipe && there.score?.blend == shown.score?.blend)
                }
            }
        }
    }

    /// The first move keeps both songs where the deck showed them, whatever is picked next; a pair nobody gave a place keeps
    /// what it keeps today.
    @Test func aMovedSongStaysWhereItIs() throws {
        let grids = try Self.shared.get().grids
        var a = FlowInfo(intro: nil, tail: grids["tail"], lead: 0, length: 180), b = FlowInfo(intro: grids["intro"], tail: nil, lead: 0.2, length: 200)
        let shifted = TransitionChoice(style: .blend, beats: 16, outShift: -8, inShift: 4)
        let shown = try #require(FlowPlanner.plan(a: a, b: b, aEnd: 180, choice: shifted))
        (a.place, b.place) = (grids["tail"], grids["intro"])
        let pinned = shifted.pinned(shown)
        #expect(pinned.outShift == 0 && pinned.inShift == 0)
        #expect(pinned.outAt == TransitionPlaces.ms(shown.outStart) && pinned.inAt == TransitionPlaces.ms(shown.inStart))
        for style in TransitionStyle.allCases {
            for beats in [0, 1, 4, 14, 32] {
                for taste in [nil, FlowTaste()] {
                    var choice = pinned
                    (choice.style, choice.beats) = (style, beats)
                    let plan = try #require(FlowPlanner.plan(a: a, b: b, aEnd: 180, choice: choice, rateA: 1, rateB: 1, taste: taste, edges: Self.whole))
                    #expect(TransitionPlaces.ms(plan.outStart) == pinned.outAt && TransitionPlaces.ms(plan.inStart) == pinned.inAt)
                }
            }
        }
        var early = shifted
        early.outAt = 5000
        #expect(early.pinned(shown).outAt == 5000)
        var way = pinned
        (way.recipe, way.outShift) = (.wash, 3)
        #expect(way.unpinned() == TransitionChoice(style: .blend, beats: 16))

        let moved = TransitionChoice(outShift: -4)
        let plain = try #require(FlowPlanner.plan(a: a, b: b, aEnd: 180, choice: moved))
        #expect(plain.kept(moved) == TransitionChoice(outShift: -4, version: .classic))
        #expect(plain.withWay(TransitionChoice()) == TransitionChoice())
    }

    /// "Another Variant" goes through the same places, and what one of them was planned for isn't mixed up with the next (the
    /// last answers are kept).
    @Test func variantsStayAtThePlaces() throws {
        let grids = try Self.shared.get().grids
        var a = FlowInfo(intro: nil, tail: grids["tail"], lead: 0, length: 180), b = FlowInfo(intro: grids["intro"], tail: nil, lead: 0.2, length: 200)
        (a.place, b.place) = (grids["a120"], grids["b122"])
        for _ in 0..<3 {
            for at in [90_100, 90_110, 92_100] {
                let all = FlowPlanner.variants(a: a, b: b, aEnd: 180, choice: TransitionChoice(outAt: at, inAt: 60_397), rateA: 1, rateB: 1, taste: FlowTaste(), edges: Self.whole)
                #expect(all.count >= 4)
                #expect(all.allSatisfy { $0.outStart == Double(at) / 1000 && $0.inStart == 60.397 })
            }
        }
        a.place = grids["a87"]
        let other = FlowPlanner.variants(a: a, b: b, aEnd: 180, choice: TransitionChoice(outAt: 90_100, inAt: 60_397), rateA: 1, rateB: 1, taste: FlowTaste(), edges: Self.whole)
        #expect(abs(other[0].beat - 60.0 / 87) < 1e-9)
    }

    // MARK: Where it counts

    @Test func onlyAPairHasPlaces() {
        let placed = TransitionChoice(beats: 14, outAt: 90_100, inAt: 60_397, recipe: .wash)
        #expect(placed.withoutPlaces() == TransitionChoice(beats: 14) && placed.asDefault() == TransitionChoice())
        #expect(TransitionChoice(style: .fade, beats: 8, outAt: 1).asDefault() == TransitionChoice(style: .fade, beats: 8))
        // Touched is touched: nothing varies it, and it counts as moved.
        let variety = FlowVariety()
        #expect(variety.recent(for: TransitionChoice()) != nil)
        #expect(variety.recent(for: TransitionChoice(outAt: 90_100)) == nil && variety.blends(for: TransitionChoice(inAt: 60_397)) == nil)
        #expect(FlowTaste.used(for: TransitionChoice(), version: .experimental, taste: FlowTaste()) != nil)
        #expect(FlowTaste.used(for: TransitionChoice(outAt: 90_100), version: .experimental, taste: FlowTaste()) == nil)
        #expect(FlowTaste.used(for: TransitionChoice(version: .experimental, outAt: 90_100), version: .classic, taste: FlowTaste()) != nil)
    }

    @Test func theyAreInTheFile() throws {
        let placed = TransitionChoice(beats: 14, version: .classic, outAt: 90_100, inAt: 60_397, recipe: .playOut)
        let (a, b, c) = (song("a", "x", id: "a"), song("b", "x", id: "b"), song("c", "x", id: "c"))
        let mix = Mix(title: "T", tracks: [a, b, c])
        // One picked for the first song alone is written for the pair, without a place it can't have.
        let shared = SharedPlaylist(mix, flow: false, songs: [b.id: placed], pairs: [a.id + ">" + b.id: placed])
        let file = try SharedPlaylist.read(shared.encoded())
        #expect(file.transitions[a.id + ">" + b.id] == placed)
        #expect(file.transitions[b.id + ">" + c.id] == placed.withoutPlaces())
        // Damaged places cost only themselves; a length nobody can pick still costs the transition.
        func only(_ choice: String) throws -> TransitionChoice? {
            var object = try #require(try JSONSerialization.jsonObject(with: shared.encoded()) as? [String: Any])
            object["transitions"] = [a.id + ">" + b.id: try JSONSerialization.jsonObject(with: Data(choice.utf8))]
            return try SharedPlaylist.read(JSONSerialization.data(withJSONObject: object)).transitions[a.id + ">" + b.id]
        }
        #expect(try only(#"{"style":"fade","beats":8,"exactBeats":99,"outAt":-5,"inAt":60397,"recipe":{}}"#) == TransitionChoice(style: .fade, beats: 8, inAt: 60_397))
        #expect(try only(#"{"style":"fade","beats":12,"inAt":60397}"#) == nil)
    }

    /// What an app from before knows of a transition, and how it read it.
    private struct Old: Decodable {
        var style: String, beats: Int, outShift: Int?, inShift: Int?, fixedLength: Bool?, blend: String?, flow: String?
        var plays: Int { style == "auto" && beats == 16 && outShift == nil && inShift == nil && blend == nil && flow == nil && fixedLength != true ? 0 : beats }
    }

    @Test func anOlderAppPlaysTheNearestLength() throws {
        for style in TransitionStyle.allCases {
            for beats in 0...TransitionChoice.mostBeats {
                for choice in [TransitionChoice(style: style, beats: beats, outAt: 90_100, inAt: 60_397), TransitionChoice(style: style, beats: beats),
                               TransitionChoice(style: style, beats: beats, inAt: 60_397, recipe: .wash), TransitionChoice(style: style, beats: beats, version: .classic, outAt: 1)] {
                    let old = try JSONDecoder().decode(Old.self, from: JSONEncoder().encode(choice))
                    let nearest = beats == 0 ? 0 : [4, 8, 16, 32].min { abs($0 - beats) < abs($1 - beats) }
                    #expect(old.style == style.rawValue && old.plays == nearest, "\(style) \(beats)")
                }
            }
        }
    }

    // MARK: While a song plays (`PlaceWatch`)

    @Test func aPlaceHoldsUntilItIsPassed() {
        var watch = PlaceWatch(), told = 0
        watch.passed = { told += 1 }
        let choice = TransitionChoice(outAt: 90_000, inAt: 60_000)
        #expect(watch.held("a>b", choice, Self.whole, now: 10, need: 0.3) == choice)
        #expect(watch.changed)
        #expect(watch.held("a>b", choice, Self.whole, now: 89.7, need: 0.3) == choice)
        #expect(!watch.changed && !watch.isPassed)
        // Passed: Flow's own ending, and it stays that way whatever a start needs from tick to tick.
        #expect(watch.held("a>b", choice, Self.whole, now: 89.75, need: 0.3) == TransitionChoice(inAt: 60_000))
        #expect(watch.changed && watch.isPassed && told == 1)
        #expect(watch.held("a>b", choice, Self.whole, now: 89.8, need: 0.1).outAt == nil)
        #expect(!watch.changed && told == 1)
        // Back before it (a seek): it holds again.
        #expect(watch.held("a>b", choice, Self.whole, now: 60, need: 0.3) == choice)
        #expect(watch.changed && !watch.isPassed)
    }

    @Test func aStartCalledOffCountsAsPassed() {
        var watch = PlaceWatch(), told = 0
        watch.passed = { told += 1 }
        let choice = TransitionChoice(outAt: 90_000, inAt: 60_000)
        _ = watch.held("a>b", choice, Self.whole, now: 88, need: 0.3)
        watch.pass(88)
        watch.pass(88.1)
        #expect(watch.isPassed && told == 1)
        #expect(watch.held("a>b", choice, Self.whole, now: 88.2, need: 0.3).outAt == nil)
        // The end moves by less than half a second (the length known better), the next one's becomes known: still passed.
        var edges = Self.whole
        (edges.endA, edges.endB) = (180.4, nil)
        #expect(watch.held("a>b", choice, edges, now: 88.4, need: 0.3).outAt == nil)
        // Another choice, or another pair: looked at anew.
        var other = choice
        other.outAt = 95_000
        #expect(watch.held("a>b", other, Self.whole, now: 88.5, need: 0.3) == other)
        #expect(watch.held("b>c", choice, Self.whole, now: 10, need: 0.3) == choice)
        // Without a place there is nothing to pass.
        watch.pass(5)
        #expect(watch.held("b>c", TransitionChoice(), Self.whole, now: 6, need: 0.3) == TransitionChoice())
        watch.pass(6)
        #expect(!watch.isPassed)
    }

    @Test func aPauseRemembersNothing() {
        var watch = PlaceWatch(), told = 0
        watch.passed = { told += 1 }
        let choice = TransitionChoice(outAt: 90_000)
        #expect(watch.held("a>b", choice, Self.whole, now: 120, need: 0.3, pausing: true).outAt == nil)
        #expect(!watch.isPassed && told == 0)
        // A place that can't hold for another reason isn't "passed".
        #expect(watch.held("a>b", TransitionChoice(outAt: 2000), Self.whole, now: 1, need: 0.3).outAt == nil)
        #expect(!watch.isPassed && told == 0)
    }

    // MARK: The hub (`PlacesCatchUp`)

    /// The catch-up as `HubLibrarySync` runs it against a hub with revisions 1 to `newest`, `page` at a time.
    private func catchUp(_ places: inout PlacesCatchUp, seen: inout Int64, newest: Int64, page: Int64 = 100, failsAfter: Int = .max) -> [Int64] {
        var asked: [Int64] = [], since = seen, everything = false
        while true {
            if asked.count == failsAfter { return asked }
            asked.append(since)
            let revision = min(newest, since + page), more = revision < newest
            places.read(since: since, upTo: revision)
            since = revision
            if !everything || !more { seen = since }
            if more { continue }
            guard places.needsEverything(seen: seen), !everything else { break }
            everything = true
            since = 0
        }
        _ = places.caughtUp()
        return asked
    }

    @Test func anUpdatedAppReadsTheHubOnceMore() {
        var places = PlacesCatchUp(isKnown: false), seen: Int64 = 3
        #expect(places.needsEverything(seen: 3))
        #expect(catchUp(&places, seen: &seen, newest: 3) == [3, 0])
        #expect(places.isKnown)
        #expect(catchUp(&places, seen: &seen, newest: 3) == [3])
        var next = PlacesCatchUp(isKnown: true)
        #expect(catchUp(&next, seen: &seen, newest: 4) == [3])
        // One that broke off is made again.
        (places, seen) = (PlacesCatchUp(isKnown: false), 3)
        #expect(catchUp(&places, seen: &seen, newest: 3, page: 1, failsAfter: 2) == [3, 0])
        #expect(!places.isKnown && seen == 3)
        #expect(catchUp(&places, seen: &seen, newest: 3, page: 1) == [3, 0, 1, 2])
        #expect(places.isKnown)
        // A new app reads a hub once.
        (places, seen) = (PlacesCatchUp(isKnown: false), 0)
        #expect(catchUp(&places, seen: &seen, newest: 3, page: 1) == [0, 1, 2])
        #expect(places.isKnown && !places.caughtUp())
    }

    /// The record comes with the same time as the one taken without the places: it counts; a newer change made here stays.
    @Test func theSameRecordBringsThePlaces() {
        let placed = TransitionChoice(beats: 14, version: .classic, outAt: 90_100, inAt: 60_397, recipe: .wash)
        var ledger = TransitionLedger(changes: ["pair:a>b": 1000, "pair:c>d": 2000])
        #expect(ledger.receive(id: "pair:a>b", updatedAt: 1000, deleted: false, choice: placed)?.choice == placed)
        #expect(ledger.receive(id: "pair:c>d", updatedAt: 1001, deleted: false, choice: placed) == nil)
    }

    /// The library was started again (or it is another hub), and an app that doesn't know places was there first: its copy has
    /// the same time.
    @Test func anOlderAppsCopyDoesntCostThePlaces() {
        let placed = TransitionChoice(beats: 14, version: .classic, outAt: 90_100, inAt: 60_397, recipe: .wash)
        let reduced = TransitionChoice(beats: 16, version: .classic)
        var ledger = TransitionLedger(changes: ["pair:a>b": 1000]), pairs = ["a>b": placed]
        ledger.observe(songs: [:], pairs: pairs, now: 5000)
        #expect(ledger.receive(id: "pair:a>b", updatedAt: 1000, deleted: false, choice: reduced) == nil)
        // It goes out whole, just newer, and the others take it; once.
        let again = ledger.pending(known: ["pair:a>b": 1000], songs: [:], pairs: pairs)
        #expect(again == [TransitionLedger.Record(id: "pair:a>b", updatedAt: 1001, choice: placed)])
        #expect(ledger.receive(id: "pair:a>b", updatedAt: 1001, deleted: false, choice: placed)?.choice == placed)
        #expect(ledger.changes["pair:a>b"] == 1001)
        // A change made there is one.
        #expect(ledger.receive(id: "pair:a>b", updatedAt: 1002, deleted: false, choice: reduced)?.choice == reduced)
        // An exact length alone is kept too; another choice of the same moment is the hub's.
        pairs["a>b"] = TransitionChoice(beats: 14)
        ledger.observe(songs: [:], pairs: pairs, now: 5000)
        #expect(ledger.receive(id: "pair:a>b", updatedAt: 5000, deleted: false, choice: TransitionChoice(beats: 16)) == nil)
        #expect(ledger.receive(id: "pair:a>b", updatedAt: 5001, deleted: false, choice: TransitionChoice(beats: 8)) != nil)
        #expect(ledger.receive(id: "pair:a>b", updatedAt: 5001, deleted: false, choice: TransitionChoice(beats: 4)) != nil)
    }

    /// An app from before was installed again for a while: it moved only the hub's revision on.
    @Test func afterGoingBackAVersionThePlacesAreReadAgain() {
        #expect(PlacesCatchUp(kept: 7, seen: 7).isKnown)
        #expect(PlacesCatchUp(kept: 7, seen: 9).needsEverything(seen: 9))
        #expect(PlacesCatchUp(kept: nil, seen: 9).needsEverything(seen: 9))
        #expect(!PlacesCatchUp(kept: nil, seen: 0).isKnown)
    }
}
