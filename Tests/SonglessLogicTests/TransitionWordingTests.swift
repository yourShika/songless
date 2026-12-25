import Foundation
import Testing
@testable import SonglessLogic

/// What a transition is called (`TransitionChoice.wording`). The shared cases are in Fixtures/transition-wording.json, which
/// Windows runs too.
struct TransitionWordingTests {
    private struct Shared: Decodable {
        struct Case: Decodable {
            var text: String, shorter: [String]?, pair: Bool, choice: TransitionChoice
            var blend: FlowBlend?, style: TransitionStyle?, custom: Bool?, beats: Int?, automaticLength: Bool?
        }
        var cases: [Case]
    }

    @Test func sharedCases() throws {
        let url = try #require(Bundle.module.url(forResource: "transition-wording", withExtension: "json", subdirectory: "Fixtures"))
        let shared = try JSONDecoder().decode(Shared.self, from: Data(contentsOf: url))
        #expect(shared.cases.count >= 20)
        for one in shared.cases {
            let words = one.choice.wording(isOwn: one.pair)
            #expect(words == TransitionWording(isOwn: one.pair, blend: one.blend, style: one.style, isCustom: one.custom ?? false, beats: one.beats,
                                               saysAutomaticLength: one.automaticLength ?? false), "\(one.text)")
            #expect(Self.text(words) == one.text)
            #expect(words.forms.map(Self.text) == [one.text] + (one.shorter ?? []))
        }
    }

    /// In the order the apps put them (`transitionLine`, `FlowText.Line`).
    private static func text(_ words: TransitionWording) -> String {
        let styles: [TransitionStyle: String] = [.auto: "Flow (Automatic)", .blend: "Blend", .fade: "Crossfade", .cut: "Cut on the Beat"]
        return [words.isOwn ? "Your Transition" : nil, words.isCustom ? "Custom" : nil, words.blend.map { $0 == .harmonic ? "Harmonic Blend" : $0.rawValue },
                words.style.map { styles[$0] ?? $0.rawValue }, words.beats.map { "\($0) beats" }, words.saysAutomaticLength ? "Automatic Length" : nil]
            .compactMap(\.self).joined(separator: " · ")
    }

    // MARK: What the editor keeps

    private static let edges = FlowEdges(startA: 0, endA: 180, startB: 0, endB: 200, repeats: false)
    private static func grid(_ bpm: Double, _ first: Double, _ beats: Int) -> BeatGrid {
        BeatGrid(bpm: bpm, firstBeat: first, barPhase: 0, confidence: 1, energy: (0..<beats).map { 0.3 + 0.05 * Float($0 / 16 % 3) })
    }

    private static func plan(_ draft: TransitionDraft) -> FlowPlan? {
        let held = draft.current.fitted(edges)
        var a = FlowInfo(intro: grid(120, 0.1, 80), tail: grid(120, 121.1, 116), lead: 0, length: 180)
        var b = FlowInfo(intro: grid(122, 0.3, 88), tail: grid(122, 140, 110), lead: 0.2, length: 200)
        if held.outAt != nil { a.place = grid(120, 75.1, 120) }
        if held.inAt != nil { b.place = grid(122, 45.05, 120) }
        return FlowPlanner.plan(a: a, b: b, aEnd: 180, choice: held, rateA: 1, rateB: 1, taste: draft.version == .experimental ? FlowTaste() : nil, edges: edges)
    }

    /// One change in the editor, saved, and read again from disk or from another device.
    private static func saved(_ version: FlowVersion, sure: Bool = true, _ change: (inout TransitionDraft) throws -> Void) throws -> TransitionChoice {
        var draft = TransitionDraft(version: version, classic: TransitionChoice(), gentle: TransitionChoice())
        try change(&draft)
        return try JSONDecoder().decode(TransitionChoice.self, from: JSONEncoder().encode(draft.kept(plan(draft), sure: sure)))
    }

    /// Whatever is changed for two songs, and however little: it is the listener's own and never reads as Flow's.
    @Test func everyChangeInTheEditorReadsAsTheListenersOwn() throws {
        func own(_ choice: TransitionChoice, _ text: String, _ what: String) {
            let words = choice.wording(isOwn: true)
            #expect(words.style != .auto && Self.text(words) == text, "\(what): \(choice)")
        }
        // Flow Classic: only a place moved keeps the automatic style, with the way and the length it had.
        for leaving in [true, false] {
            let choice = try Self.saved(.classic) { $0.place(try #require(Self.plan($0)), Self.edges, leaving: leaving, at: 60_110, sure: true) }
            #expect(choice.style == .auto && choice.mix == nil && choice.hasPlace && choice.recipe != nil && choice.beats > 0)
            own(choice, "Your Transition · \(choice.beats) beats", "a place moved")
        }
        // Saved before the beat there was known: nothing but the place.
        let early = try Self.saved(.classic, sure: false) { $0.place(try #require(Self.plan($0)), Self.edges, leaving: true, at: 90_000, sure: false) }
        #expect(early.style == .auto && early.isAutomaticLength && early.recipe == nil && early.hasPlace)
        own(early, "Your Transition", "a place moved, its beat not known")
        // Only a length.
        let length = try Self.saved(.classic) { $0.beats(24, shown: Self.plan($0)) }
        #expect(length == TransitionChoice(beats: 24, version: .classic))
        own(length, "Your Transition · 24 beats", "a length")
        // Only a curve drawn: the parts are the listener's, and the style is Blend because they need one.
        var mix = TransitionMix.of(.blend)
        mix.customVolume = CurvePair(a: TransitionCurve(points: [.init(x: 0, y: 1), .init(x: 0.4, y: 0.9), .init(x: 1, y: 0)]),
                                     b: TransitionCurve(points: [.init(x: 0, y: 0), .init(x: 1, y: 1)]))
        let curve = try Self.saved(.classic) { $0.mix(mix, shown: Self.plan($0)) }
        #expect(curve == TransitionChoice(style: .blend, mix: mix, version: .classic))
        own(curve, "Your Transition", "a curve drawn")
        let style = try Self.saved(.classic) { $0.style(.blend, shown: Self.plan($0)) }
        own(style, "Your Transition · Blend", "a style")
        // Saved as it was.
        own(try Self.saved(.classic) { _ in }, "Your Transition", "nothing changed")

        // Flow Experimental: the way it goes is kept with every change.
        let variant = try Self.saved(.experimental) { $0.blend(.harmonic, shown: Self.plan($0)) }
        #expect(variant == TransitionChoice(blend: variant.blend, version: .experimental) && variant.blend != nil)
        own(variant, Self.text(TransitionWording(isOwn: true, blend: variant.blend)), "another variant")
        for (what, change) in [("a place moved", { (draft: inout TransitionDraft) in
            draft.place(try #require(Self.plan(draft)), Self.edges, leaving: true, at: 90_110, sure: true)
        }), ("a length", { $0.beats(24, shown: Self.plan($0)) })] {
            let choice = try Self.saved(.experimental, change)
            #expect(choice.style == .auto && choice.version == .experimental && choice.blend != nil && choice.beats > 0)
            own(choice, Self.text(TransitionWording(isOwn: true, blend: choice.blend, beats: choice.beats)), "\(what), gently")
        }
    }
}
