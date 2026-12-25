import Foundation

// What the transition editor does to a choice, without a screen. The rule behind all of it: a place someone chose stays where
// it is, whatever length, style, part or version comes next, and the way the songs go together stays the one that was shown when
// they were moved. Port: windows/src/OpenMusic.Core/Playback/Flow/TransitionEdits.cs.

extension TransitionChoice {
    /// Before any change: what was moved by beats, counted from a place Flow finds anew each time, is kept as the places it came
    /// to. `shown`: what the editor shows for it.
    public func settled(_ shown: FlowPlan?) -> TransitionChoice {
        guard let shown, outShift != 0 || inShift != 0 else { return self }
        return pinned(shown)
    }

    /// One song moved to `place` (ms), as far as it may go there; the other one stays where it is shown.
    /// - Parameters:
    ///   - leaving: the ending song.
    ///   - sure: the plan shown knows the beats it goes by: its way and length are kept too. Not from one made while a beat is
    ///     still being measured.
    public func placed(_ shown: FlowPlan, _ edges: FlowEdges, leaving: Bool, at place: Int, sure: Bool) -> TransitionChoice {
        var placed = fitted(edges).pinned(shown)
        if sure { placed = shown.withWay(placed) }
        guard let range = placed.range(edges, leaving: leaving) else { return self }
        let place = min(max(place, range.lowerBound), range.upperBound)
        if leaving { placed.outAt = place } else { placed.inAt = place }
        return placed
    }

    /// A style or parts picked: Flow Classic's own way for the places is over.
    public func styled(_ shown: FlowPlan?, _ style: TransitionStyle, _ mix: TransitionMix?) -> TransitionChoice {
        var choice = settled(shown)
        choice.style = style
        choice.mix = mix
        choice.recipe = nil
        return choice
    }

    /// The number of beats, `automaticBeats` for Flow's.
    public func lengthened(_ shown: FlowPlan?, _ beats: Int) -> TransitionChoice {
        var choice = settled(shown)
        choice.beats = beats
        return choice
    }

    /// Whether another length would be heard, for a choice with the places that hold now (`fitted`). A cut has none, and an echo with
    /// no beat to repeat by gives way to the plain fade over the ending song's last seconds, which is always as long. (Left at a
    /// chosen place it fades for the length picked.)
    /// - Parameters:
    ///   - tail: the beat at the ending song's end.
    ///   - effects: the songs can have an echo at all.
    public func takesLength(_ tail: BeatGrid?, effects: Bool) -> Bool {
        style != .cut && !(style == .auto && mix == nil && recipe == .cut)
            && (style != .echo || !effects || outAt != nil || tail?.isTrusted == true)
    }

    /// The next song's tempo in the transition.
    public func paced(_ shown: FlowPlan?, _ pick: TempoPick) -> TransitionChoice {
        var choice = settled(shown)
        (choice.tempoMatch, choice.tempoRate) = (pick.match, pick.rate)
        return choice
    }
}

/// What is picked in the editor for the two songs: for Flow Classic and for Flow Experimental, each its own, but the places and the
/// tempo are both's, and so is a length someone picked. Only looked at, the other one is no change, and back again all is as it was.
/// (`TransitionTurns` in C#; the cases are shared: transition-turns.json.)
public struct TransitionDraft: Equatable, Sendable {
    /// The Flow that is shown.
    public private(set) var version: FlowVersion
    /// What is picked for each (their `version` stays empty: which one it is, stands here).
    public private(set) var classic: TransitionChoice
    /// `blend`: Flow Experimental's way, once one is picked (Another Variant, a song moved); nil: the one it would play.
    public private(set) var gentle: TransitionChoice
    /// How the editor opened.
    private let openedVersion: FlowVersion, openedChoice: TransitionChoice
    /// What the shown Flow had when it was turned to: anything else was picked since.
    private var arrived: TransitionChoice
    /// What the other Flow began with, once it was turned to.
    private var looked: TransitionChoice?
    /// The shown Flow's length was picked since it was turned to. (A song moved writes down the one that is shown.)
    private var isLengthPicked = false

    public init(version: FlowVersion, classic: TransitionChoice, gentle: TransitionChoice) {
        var (classic, gentle) = (classic, gentle)
        (classic.version, classic.blend) = (nil, nil)
        (gentle.version, gentle.recipe) = (nil, nil)
        (self.version, self.classic, self.gentle) = (version, classic, gentle)
        let shown = version == .classic ? classic : gentle
        (openedVersion, openedChoice, arrived) = (version, shown, shown)
    }

    /// Something was changed since the editor opened, also in the Flow that isn't shown.
    public var isEdited: Bool {
        version != openedVersion || current != openedChoice || looked.map { $0 != (version == .classic ? gentle : classic) } ?? false
    }

    public private(set) var current: TransitionChoice {
        get { version == .classic ? classic : gentle }
        set { if version == .classic { classic = newValue } else { gentle = newValue } }
    }

    /// The songs aren't where Flow puts them (or how, there), or the next one's tempo was picked.
    public var isMoved: Bool { current.hasPlace || current.hasTempo || current.recipe != nil || current.outShift != 0 || current.inShift != 0 }

    public mutating func place(_ shown: FlowPlan, _ edges: FlowEdges, leaving: Bool, at place: Int, sure: Bool) {
        current = current.placed(shown, edges, leaving: leaving, at: place, sure: sure)
        // Moved without a place that could hold: the way that is shown stays the one that is shown.
        if version == .experimental, gentle.hasPlace, gentle.blend == nil, sure { gentle.blend = shown.score?.blend }
    }

    /// Automatic picks the length too; another preset keeps the length as it is.
    public mutating func style(_ style: TransitionStyle, shown: FlowPlan?) {
        classic = classic.styled(shown, style, nil)
        if style == .auto { (classic.beats, isLengthPicked) = (TransitionChoice.automaticBeats, false) }
    }

    /// Part by part from now on (Custom).
    public mutating func mix(_ mix: TransitionMix, shown: FlowPlan?) {
        classic = classic.styled(shown, classic.style == .auto ? .blend : classic.style, mix)
    }

    public mutating func beats(_ beats: Int, shown: FlowPlan?) {
        isLengthPicked = beats != TransitionChoice.automaticBeats
        current = current.lengthened(shown, beats == TransitionChoice.automaticBeats ? beats : max(1, min(TransitionChoice.mostBeats, beats)))
    }

    /// The next song's tempo in the transition (`TempoRow`).
    public mutating func tempo(_ pick: TempoPick, shown: FlowPlan?) {
        current = current.paced(shown, pick)
    }

    /// Flow Experimental's way.
    public mutating func blend(_ blend: FlowBlend?, shown: FlowPlan?) {
        gentle = gentle.settled(shown)
        gentle.blend = blend
    }

    /// To the other Flow, at the same places and tempo. Its own way stays, a variant without a place too. Its length gives way to one
    /// that was picked here, not to the one this Flow began with, nor to Flow's, nor to one that only a move wrote down.
    public mutating func turn(to version: FlowVersion, shown: FlowPlan?) {
        guard version != self.version else { return }
        let isAsItWas = looked != nil && current == arrived, here = current.settled(shown)
        self.version = version
        if !isAsItWas {
            var there = current.unpinned()
            there.recipe = here.hasPlace ? current.recipe : nil
            there.outAt = here.outAt
            there.inAt = here.inAt
            (there.tempoMatch, there.tempoRate) = (here.tempoMatch, here.tempoRate)
            if isLengthPicked, here.beats != arrived.beats { there.beats = here.beats }
            current = there
        }
        if looked == nil { looked = current }
        (arrived, isLengthPicked) = (current, false)
    }

    /// Back to where Flow puts the songs, and to the tempo it gives the next one; length and style stay, and a way of Flow
    /// Experimental's. The other Flow follows when it is turned to, as with every change.
    public mutating func reset() { current = current.unpinned() }

    /// What Save keeps: these songs go together this way again, whichever Flow is on. `sure`: as in `placed`; what isn't sure is
    /// left to Flow.
    public func kept(_ shown: FlowPlan?, sure: Bool) -> TransitionChoice {
        var kept = current
        if let shown, sure || !current.hasPlace { kept = shown.kept(current) }
        // (A plain fade where nothing could be timed says nothing about whose it is.)
        kept.version = version
        if version == .experimental { kept.blend = kept.blend ?? gentle.blend } else { kept.blend = nil }
        return kept
    }

    /// Saved while the beat at a new place was still being measured: what is kept once it is known, as if it had been waited
    /// for. The places let go in the overview go on to their bar (off it the beats would clash each time), and way and length are
    /// kept too. Where the beat can't be had, that song stays where it was let go.
    /// - Parameters:
    ///   - toBar: where each song was let go before the beat there was known (ms).
    ///   - around: what is known around the places of a choice.
    ///   - plan: the transition as it would be shown.
    ///   - measure: waits for the pieces that begin there (s), each asked for once.
    /// - Returns: nil: there is nothing to keep.
    @MainActor
    public func finished(toBar: (a: Int?, b: Int?), _ edges: FlowEdges, around: @MainActor (TransitionChoice) -> (a: FlowPlace, b: FlowPlace),
                         plan: @MainActor (TransitionDraft) -> FlowPlan?,
                         measure: @MainActor ([(leaving: Bool, start: TimeInterval)]) async -> Void) async -> TransitionChoice? {
        var draft = self, toBar = toBar, asked = (a: Set<TimeInterval>(), b: Set<TimeInterval>())
        // (On its bar a place may belong to the next piece.)
        while true {
            let now = around(draft.current)
            var waits: [(leaving: Bool, start: TimeInterval)] = []
            if !now.a.isSettled, let start = now.a.stretch, asked.a.insert(start).inserted { waits.append((true, start)) }
            if !now.b.isSettled, let start = now.b.stretch, asked.b.insert(start).inserted { waits.append((false, start)) }
            if !waits.isEmpty { await measure(waits) }
            let before = draft
            for leaving in [true, false] {
                let there = around(draft.current), place = leaving ? there.a : there.b
                guard let letGo = leaving ? toBar.a : toBar.b, place.isSettled else { continue }
                if leaving { toBar.a = nil } else { toBar.b = nil }
                guard (leaving ? draft.current.outAt : draft.current.inAt) == letGo, let shown = plan(draft) else { continue }
                draft.place(shown, edges, leaving: leaving, at: TransitionPlaces.atBar(letGo, grid: place.info.place), sure: false)
            }
            if waits.isEmpty, draft == before { break }
        }
        guard let shown = plan(draft) else { return nil }
        let held = draft.current.fitted(edges), known = around(draft.current)
        let isKnown = (held.outAt == nil || known.a.info.place != nil) && (held.inAt == nil || known.b.info.place != nil)
        return draft.kept(shown, sure: isKnown)
    }
}
