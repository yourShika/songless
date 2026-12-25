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
        var info = FlowInfo(intro: intro?.heard(at: rate), tail: tail?.heard(at: rate), lead: lead / rate, length: length.map { $0 / rate },
                            introBefore: introBefore?.heard(at: rate), tailBefore: tailBefore?.heard(at: rate))
        info.place = place?.heard(at: rate)
        info.sung = sung?.map { SungLine(start: $0.start / rate, end: $0.end / rate) }
        return info
    }

    /// The song that begins at its own `start`: its sound counts from there. The beat measured at its beginning only holds
    /// as far as it was measured. Nil: as it is.
    public func starting(at start: TimeInterval?) -> FlowInfo {
        guard let start else { return self }
        func cut(_ intro: BeatGrid?) -> BeatGrid? {
            guard var intro, start <= intro.time(ofBeat: intro.energy.count - 8) else { return nil }
            // Only the first beats are passed on: the planner would skip ahead to where the music gets going otherwise.
            let count = min(intro.energy.count, max(0, intro.beat(atOrAfter: start)) + 20)
            intro.energy = Array(intro.energy.prefix(count))
            intro.bands = intro.bands.flatMap { $0.count >= count * 3 ? Data($0.prefix(count * 3)) : nil }
            return intro
        }
        var info = self
        info.lead = start
        info.intro = cut(intro)
        info.introBefore = cut(introBefore)
        return info
    }

    /// The song that ends at its own `end`: no beat is known there when it lies before the measured end. Nil: as it is.
    public func ending(at end: TimeInterval?) -> FlowInfo {
        guard let end, let tail, end < tail.firstBeat + 8 * tail.period else { return self }
        var info = self
        info.tail = nil
        info.tailBefore = nil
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

    /// A plan counted on the songs' beats as they were first found, moved to where they are found now: by no more than half a beat,
    /// and only so far that the two songs' beats meet. The listener put these two songs together by ear, so what still fits stays:
    /// nothing moves where both beats lie elsewhere now, and only the song whose beat does where one of them does. Halfway between
    /// two beats it goes to the one that puts the bars together, else the next song a little later or this one a little sooner.
    /// Nor does anything move before both songs are measured as this version does, or where no beats run together (a fade by
    /// time, two tempos, also when the listener set them so).
    fileprivate func onBeats(of a: FlowInfo, _ b: FlowInfo, aEnd: TimeInterval, earliest: TimeInterval?, rateA: Double, edges: FlowEdges?) -> FlowPlan {
        guard a.isCurrent, b.isCurrent, let nowA = a.tail, nowA.isTrusted, let nowB = b.intro, nowB.isTrusted else { return self }
        let wasA = a.tailBefore ?? nowA, wasB = b.introBefore ?? nowB
        func near(_ x: Double, _ to: Double) -> Bool { abs(x - to) <= to * 0.005 }
        guard wasA.isTrusted, wasB.isTrusted, near(nowA.bpm, wasA.bpm), near(nowB.bpm, wasB.bpm) else { return self }
        let ratio = wasB.bpm * rate / (wasA.bpm * rateA), runs = !runsFree && (near(ratio, 1) || near(ratio, 2) || near(ratio, 0.5))
        // A cut and an echo go from beat to beat, whatever the tempos.
        let isSudden = style == .cut || style == .echo
        guard runs || isSudden else { return self }
        var plan = self
        if !isSudden {
            // The tempo came out a hair apart as well when the song was measured again.
            let byA = wasA.bpm / nowA.bpm, by = wasB.bpm / nowB.bpm / byA
            if abs(byA - 1) > 1e-9 || abs(by - 1) > 1e-9 {
                plan.rate *= by
                plan.beat *= byA
                plan.outEnd = min(aEnd, outStart + length * byA)
            }
        }

        // As heard, on the quicker one's beats.
        let beatA = nowA.period / rateA, beatB = nowB.period / plan.rate, beat = min(beatA, beatB)
        // How much of a beat it is from a time to the next beat, 0 on one.
        func until(_ grid: BeatGrid, _ at: TimeInterval) -> Double {
            let x = (at - grid.firstBeat) / grid.period
            return (x - 1e-6).rounded(.up) - x
        }
        // The beats a time may go to, the better one first; none when it lies on one.
        func beats(_ grid: BeatGrid, _ heard: Double, _ at: TimeInterval, later: Bool, _ other: BeatGrid, _ otherAt: TimeInterval) -> [TimeInterval] {
            let x = (at - grid.firstBeat) / grid.period, before = Int(x.rounded(.down)), past = x - Double(before)
            let on = beat / heard / 8
            guard past >= on, past <= 1 - on else { return [] }
            guard past >= 0.4, past <= 0.6 else { return [grid.time(ofBeat: past < 0.5 ? before : before + 1)] }
            func bar(_ grid: BeatGrid, _ beat: Int) -> Int { ((beat - grid.barPhase) % 4 + 4) % 4 }
            var later = later
            if near(ratio, 1) {
                let there = bar(other, FlowPin.nearest(other, otherAt))
                later = bar(grid, before) != there && (bar(grid, before + 1) == there || later)
            }
            let both = [grid.time(ofBeat: before), grid.time(ofBeat: before + 1)]
            return later ? both.reversed() : both
        }
        // Within the songs, or no further out than it was.
        let first = min(max(edges?.startA ?? 0, earliest ?? 0), plan.outStart), last = max(aEnd, plan.outEnd), from = min(edges?.startB ?? 0, plan.inStart)
        for out in [plan.outStart] + beats(nowA, beatA, plan.outStart, later: false, nowB, plan.inStart) {
            let end = plan.outEnd + out - plan.outStart
            // (over when the song is, it may come out a rounding later)
            if out < first || end > last + 1e-6 { continue }
            for into in [plan.inStart] + beats(nowB, beatB, plan.inStart, later: true, nowA, out) {
                // How much sooner B's beat comes than A's.
                var apart = until(nowA, out) * beatA - until(nowB, into) * beatB
                apart -= (apart / beat).rounded() * beat
                // (the half beat is found to a hair only)
                let entry = abs(apart) < 1e-5 ? into : into - apart * plan.rate
                guard abs(apart) < beat / 8, entry >= from else { continue }
                plan.outStart = out
                plan.outEnd = min(end, last)
                plan.inStart = entry
                return plan
            }
        }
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
        // Counted on the beats it was moved on, then put on the ones found since.
        if choice.isCounted, a.tailBefore != nil || b.introBefore != nil {
            return plan(a: a.asBefore, b: b.asBefore, aEnd: aEnd, choice: choice, effects: effects, earliest: earliest, rateA: rateA, rateB: rateB, recent: recent,
                        taste: taste, recentBlends: recentBlends, edges: edges)?
                .onBeats(of: a, b, aEnd: aEnd, earliest: earliest, rateA: rateA, edges: edges)
        }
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
        if choice.isCounted, a.tailBefore != nil || b.introBefore != nil {
            return variants(a: a.asBefore, b: b.asBefore, aEnd: aEnd, choice: choice, effects: effects, rateA: rateA, rateB: rateB, taste: taste, edges: edges)
                .map { $0.onBeats(of: a, b, aEnd: aEnd, earliest: nil, rateA: rateA, edges: edges) }
        }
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

    /// The same with what is chosen for the two: the next song comes in at the tempo picked there. On the beat only where both are
    /// known (`a`, `b`: what is measured of the songs, with the pieces around their places).
    public static func fallbackFade(aEnd: TimeInterval, earliest: TimeInterval, inStart: TimeInterval, rateA: Double, rateB: Double,
                                    choice: TransitionChoice, a: FlowInfo, b: FlowInfo) -> FlowPlan? {
        let pace = FlowPace.of(choice, a, b, rateA: rateA, rateB: rateB)
        guard rateA != 1 || rateB != 1 else { return fallbackFade(aEnd: aEnd, earliest: earliest, inStart: inStart)?.at(pace) }
        return fallbackFade(aEnd: aEnd / rateA, earliest: earliest / rateA, inStart: inStart / rateB)?.at(pace).songTime(a: rateA, b: rateB)
    }
}
