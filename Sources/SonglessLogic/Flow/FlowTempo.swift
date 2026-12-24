import Foundation

// Flow for songs with a tempo or a start and end of their own. Port: windows/src/OpenMusic.Core/Playback/Flow/FlowTempo.cs.

extension BeatGrid {
    /// The beat as heard when the song plays at `rate`.
    func heard(at rate: Double) -> BeatGrid {
        var grid = self
        grid.bpm = bpm * rate
        grid.firstBeat = firstBeat / rate
        return grid
    }
}

extension FlowInfo {
    /// The song as heard at `rate`: everything in seconds of listening.
    func heard(at rate: Double) -> FlowInfo {
        var info = FlowInfo(intro: intro?.heard(at: rate), tail: tail?.heard(at: rate), lead: lead / rate, length: length.map { $0 / rate })
        info.place = place?.heard(at: rate)
        info.sung = sung?.map { SungLine(start: $0.start / rate, end: $0.end / rate) }
        return info
    }

    /// The song that begins at its own `start`: its sound counts from there. The beat measured at its beginning only holds
    /// as far as it was measured. Nil: as it is.
    public func starting(at start: TimeInterval?) -> FlowInfo {
        guard let start else { return self }
        var info = self
        info.lead = start
        if let intro {
            if start > intro.time(ofBeat: intro.energy.count - 8) {
                info.intro = nil
            } else {
                // Only the first beats are passed on: the planner would skip ahead to where the music gets going otherwise.
                let count = min(intro.energy.count, max(0, intro.beat(atOrAfter: start)) + 20)
                info.intro?.energy = Array(intro.energy.prefix(count))
                info.intro?.bands = intro.bands.flatMap { $0.count >= count * 3 ? Data($0.prefix(count * 3)) : nil }
            }
        }
        return info
    }

    /// The song that ends at its own `end`: no beat is known there when it lies before the measured end. Nil: as it is.
    public func ending(at end: TimeInterval?) -> FlowInfo {
        guard let end, let tail, end < tail.firstBeat + 8 * tail.period else { return self }
        var info = self
        info.tail = nil
        return info
    }
}

extension FlowPlan {
    /// A plan made in seconds of listening, in the songs' own seconds again: A's times at A's tempo, B's at B's, and
    /// `rate` the speed B's player runs at.
    func songTime(a rateA: Double, b rateB: Double) -> FlowPlan {
        var plan = self
        plan.outStart = outStart * rateA
        plan.outEnd = outEnd * rateA
        plan.beat = beat * rateA
        plan.inStart = inStart * rateB
        plan.rate = rate * rateB
        return plan
    }

    /// A plan counted back from another end than the song's own (`FlowEdges.end`), over when the song is. Nil: it would begin with
    /// the song's last second or later, and not be over by its end (a cut there plays whole, as it always did).
    fileprivate func ending(by aEnd: TimeInterval) -> FlowPlan? {
        guard outEnd > aEnd else { return self }
        guard outStart <= aEnd - TransitionPlaces.beforeEnd else { return nil }
        var plan = self
        plan.outEnd = aEnd
        return plan
    }

    /// The places as they were chosen, not as they come back from another tempo.
    fileprivate func at(_ choice: TransitionChoice) -> FlowPlan {
        guard choice.hasPlace else { return self }
        var plan = self
        if let at = choice.outAt { plan.outStart = Double(at) / 1000 }
        if let at = choice.inAt { plan.inStart = Double(at) / 1000 }
        return plan
    }
}

extension FlowPlanner {
    /// `plan` for songs that play at a tempo of their own: beats are matched as they are heard, `aEnd` and `earliest` are
    /// in A's own time as ever, and so is the plan (B's `rate` is its player's, its own tempo included). At 1x on both
    /// sides it is the plain plan.
    /// `choice`: with the places that hold now (`TransitionChoice.fitted`): they are met to the ms. `edges`: where the songs
    /// start and end: how long a transition may be at a place, and which end one moved by beats is counted back from.
    public static func plan(a: FlowInfo, b: FlowInfo, aEnd: TimeInterval, choice: TransitionChoice, effects: Bool = true,
                            earliest: TimeInterval? = nil, rateA: Double, rateB: Double, recent: [FlowRecipe]? = nil,
                            taste: FlowTaste? = nil, recentBlends: [FlowBlend]? = nil, edges: FlowEdges? = nil) -> FlowPlan? {
        let pin = FlowPin.of(choice, edges, lengthB: b.length, rateA: rateA, rateB: rateB)
        func backFrom(_ end: TimeInterval) -> FlowPlan? {
            guard rateA != 1 || rateB != 1 else {
                return plan(a: a, b: b, aEnd: end, choice: choice, effects: effects, earliest: earliest, recent: recent, taste: taste,
                            recentBlends: recentBlends, pin: pin)
            }
            return plan(a: a.heard(at: rateA), b: b.heard(at: rateB), aEnd: end / rateA, choice: choice, effects: effects,
                        earliest: earliest.map { $0 / rateA }, recent: recent, taste: taste, recentBlends: recentBlends, pin: pin)?
                .songTime(a: rateA, b: rateB).at(choice)
        }
        if let from = edges?.end(for: choice), from != aEnd, let moved = backFrom(from)?.ending(by: aEnd) { return moved }
        return backFrom(aEnd)
    }

    /// For the editor: every way Flow Experimental could bring these songs together, the best first, each as it would play.
    /// What to keep for the songs is `FlowPlan.kept`.
    public static func variants(a: FlowInfo, b: FlowInfo, aEnd: TimeInterval, choice: TransitionChoice, effects: Bool = true,
                                rateA: Double, rateB: Double, taste: FlowTaste, edges: FlowEdges? = nil) -> [FlowPlan] {
        guard choice.style == .auto, choice.mix == nil else { return [] }
        var choice = choice
        choice.blend = nil
        let pin = FlowPin.of(choice, edges, lengthB: b.length, rateA: rateA, rateB: rateB)
        func backFrom(_ end: TimeInterval) -> [FlowPlan] {
            guard rateA != 1 || rateB != 1 else {
                return FlowComposer.ranked(a: a, b: b, aEnd: end, choice: choice, effects: effects, earliest: nil, taste: taste, pin: pin).plans
            }
            return FlowComposer.ranked(a: a.heard(at: rateA), b: b.heard(at: rateB), aEnd: end / rateA, choice: choice, effects: effects, earliest: nil,
                                       taste: taste, pin: pin).plans.map { $0.songTime(a: rateA, b: rateB).at(choice) }
        }
        if let from = edges?.end(for: choice), from != aEnd, case let moved = backFrom(from).compactMap({ $0.ending(by: aEnd) }), !moved.isEmpty { return moved }
        return backFrom(aEnd)
    }

    /// `fallbackFade` for songs that play at a tempo of their own.
    public static func fallbackFade(aEnd: TimeInterval, earliest: TimeInterval, inStart: TimeInterval, rateA: Double, rateB: Double) -> FlowPlan? {
        guard rateA != 1 || rateB != 1 else { return fallbackFade(aEnd: aEnd, earliest: earliest, inStart: inStart) }
        return fallbackFade(aEnd: aEnd / rateA, earliest: earliest / rateA, inStart: inStart / rateB)?.songTime(a: rateA, b: rateB)
    }
}
