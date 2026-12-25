import Foundation

// The places someone chose in two songs (any place in either song). Port:
// windows/src/OpenMusic.Core/Playback/Flow/TransitionPlaces.cs; both run Fixtures/transition-places.json.

/// Where two songs start and end as they play now, each in its own time (s).
public struct FlowEdges: Sendable, Hashable {
    /// Where the listener set the ending song to start, else 0.
    public var startA: TimeInterval
    /// Where it ends as it plays now: set by the listener, a looped upload's pass, Skip Silence.
    public var endA: TimeInterval
    /// Where the listener set the next song to start, else 0. Not Skip Silence: a place may be in a quiet start.
    public var startB: TimeInterval
    /// Where it ends, nil when that isn't known.
    public var endB: TimeInterval?
    /// Both are the same song.
    public var repeats: Bool
    /// The end that moves by beats are counted back from (`TransitionPlaces.movedLength`), nil: `endA`.
    public var movedFrom: TimeInterval?

    public init(startA: TimeInterval, endA: TimeInterval, startB: TimeInterval, endB: TimeInterval?, repeats: Bool, movedFrom: TimeInterval? = nil) {
        self.startA = startA
        self.endA = endA
        self.startB = startB
        self.endB = endB
        self.repeats = repeats
        self.movedFrom = movedFrom
    }

    /// The end a choice (with the places that hold now) is planned back from. A pair moved by beats has no place of its own: from
    /// another end it would lie on another bar than the one it was moved to.
    public func end(for choice: TransitionChoice) -> TimeInterval {
        guard let movedFrom, choice.isCounted else { return endA }
        return movedFrom
    }
}

/// How far one step moves a song in the transition editor.
public enum PlaceStep: String, CaseIterable, Sendable, Hashable {
    case bar, beat, quarter
    /// 10 ms, to put two beats on each other by ear.
    case fine
}

/// The rules for places chosen in two songs: which of them count, what has to be measured for them, and how the editor moves
/// them. Nothing here changes what is saved.
public enum TransitionPlaces {
    /// What a place keeps from the songs' edges (s): the next song has to be opened and run up before this one is left,
    /// something has to be left of both, and a song into itself plays a while before it is left again.
    public static let afterStart = 5.0, beforeEnd = 1.0, nextBeforeEnd = 5.0, round = 10.0
    /// The least that plays of a song after it came into itself, before it is left again (s).
    static let roundAfterTransition = 8.0
    /// How long the piece measured around a place is, and how far apart such pieces begin (s): neighbouring places share one,
    /// and every app measures the same.
    public static let stretch = 60.0, stretchStep = 15.0
    /// What a piece has before the place at least (s).
    private static let beforePlace = 10.0
    // Places are whole ms: a limit isn't missed by the last digit of a difference.
    fileprivate static let hair = 1e-6
    fileprivate static let latest = 86_400_000

    /// The length a transition moved by beats was made with: until places were kept, the iPhone took a YouTube song to be as long
    /// as the service says, in whole seconds, where it streamed it directly or had kept that file. Those transitions go on being counted from there on every
    /// device, or the ones that were right on the iPhone would lie a bar off. Nil: the real length, as everything else (a
    /// service that says it to the ms is as good as the real one).
    /// `stated`: what the song's stream says, else the song. `real`: how long it really is.
    public static func movedLength(stated: TimeInterval?, real: TimeInterval?) -> TimeInterval? {
        guard let stated, let real, stated > 0, abs(stated - stated.rounded()) < 0.0005, abs(stated - real) > 0.0005, abs(stated - real) <= 2 else { return nil }
        return stated
    }

    /// The same on the iPhone itself, whose released player went by the service's length only where iOS reports the song twice as
    /// long as it is (`isReportedDouble`). HLS, and a file that came flat from the PC, it left by their real end.
    public static func movedLength(stated: TimeInterval?, reported: TimeInterval?, real: TimeInterval?) -> TimeInterval? {
        guard let reported, isReportedDouble(reported, stated: stated) else { return nil }
        return movedLength(stated: stated, real: real)
    }

    /// Whether iOS reports a song far longer than the service says: twice its length for YouTube's fragmented files (it adds what
    /// their header says to their fragments).
    public static func isReportedDouble(_ reported: TimeInterval, stated: TimeInterval?) -> Bool {
        stated.map { $0 > 0 && reported > $0 * 1.5 } ?? false
    }

    /// A song time (s) as a place.
    public static func ms(_ seconds: TimeInterval) -> Int {
        seconds.isFinite ? Int(max(0, min(Double(latest), (seconds * 1000).rounded()))) : 0
    }

    // MARK: What is measured

    /// Where the piece to measure for a place begins (s). `length`: the song's, nil when it isn't known.
    public static func stretchAt(_ place: TimeInterval, length: TimeInterval?) -> TimeInterval {
        var start = ((place - beforePlace) / stretchStep).rounded(.down) * stretchStep
        if let length { start = min(start, ((length - stretch) / stretchStep).rounded(.down) * stretchStep) }
        return max(0, start)
    }

    /// The beat that is known already around a place: the ending song's from its end, the next one's from its start. Nil:
    /// `stretchAt` has to be measured. `info`: as measured, not cut to where the listener set the song to start or end.
    public static func knownAt(_ info: FlowInfo, place: TimeInterval, leaving: Bool) -> BeatGrid? {
        if leaving { return info.tail.flatMap { place >= $0.firstBeat + beforePlace ? $0 : nil } }
        return place <= 20 ? info.intro : nil
    }

    // MARK: Moving them

    /// The place `count` steps later (negative: earlier). A step by beats keeps what the place is off its beat; back by as
    /// many steps, it is on the same ms again.
    /// `grid`: the song's beat there, as measured; nil, or not trusted: a beat is half a second as heard. `rate`: how fast the
    /// song plays.
    public static func moved(_ place: Int, grid: BeatGrid?, step: PlaceStep, count: Int, rate: Double = 1) -> Int {
        if step == .fine { return within(place + 10 * count) }
        let quarters = count * (step == .bar ? 16 : step == .beat ? 4 : 1)
        guard let grid, grid.isTrusted, grid.bpm > 0 else { return within(place + Int((Double(quarters) * 125 * rate).rounded())) }
        // Counted on the grid, not from the place: a step rounded to whole ms each time would drift off the beat.
        func at(_ quarter: Int) -> Int { Int(((grid.firstBeat + Double(quarter) * grid.period / 4) * 1000).rounded()) }
        let nearest = Int(((Double(place) / 1000 - grid.firstBeat) / (grid.period / 4) + 0.5).rounded(.down))
        return within(at(nearest + quarters) + place - at(nearest))
    }

    /// The first beat of the bar nearest to a place (letting go of the overview). Without a trusted beat: the place.
    public static func atBar(_ place: Int, grid: BeatGrid?) -> Int {
        guard let grid, grid.isTrusted, grid.bpm > 0 else { return place }
        let at = Double(place) / 1000
        let before = grid.barStart(atOrBefore: grid.beat(atOrBefore: at))
        let a = grid.time(ofBeat: before), b = grid.time(ofBeat: before + 4)
        return ms(at - a <= b - at ? a : b)
    }

    private static func within(_ ms: Int) -> Int { max(0, min(latest, ms)) }
}

extension TransitionChoice {
    // MARK: Which places count

    /// This choice without the places that don't hold now. Without `outAt` the transition is Flow's own at the end of the song,
    /// without `inAt` the next song comes in where Flow wants, also when moves by beats are still kept beside them (for apps that
    /// don't know places). What is saved stays: a place outside a start or end set later is back when that is taken away.
    /// - Parameters:
    ///   - now: where the ending song is (its own s); nil in the editor.
    ///   - need: how much of it the start of the next one takes (s).
    ///   - passed: its place was passed (`PlaceWatch`).
    public func fitted(_ edges: FlowEdges, now: TimeInterval? = nil, need: TimeInterval = 0, passed: Bool = false) -> TransitionChoice {
        typealias P = TransitionPlaces
        var fitted = self
        if let at = inAt.map({ Double($0) / 1000 }),
           at < edges.startB - 0.05 - P.hair || edges.endB.map({ $0 - at < P.nextBeforeEnd - P.hair }) == true { fitted.inAt = nil }
        if let at = outAt.map({ Double($0) / 1000 }) {
            if at - edges.startA < P.afterStart - P.hair || edges.endA - at < P.beforeEnd - P.hair { fitted.outAt = nil }
            if edges.repeats, at - (fitted.inAt.map { Double($0) / 1000 } ?? edges.startB) < P.round - P.hair { fitted.outAt = nil }
            if passed || now.map({ at < $0 + need }) == true { fitted.outAt = nil }
        }
        if outAt != nil { fitted.outShift = 0 }
        if inAt != nil { fitted.inShift = 0 }
        return fitted.hasPlace ? fitted : fitted.placeless
    }

    // MARK: Moving them

    /// The first change of a place in the editor: both songs stay where the transition shown has them, in their own time,
    /// whatever length, style or version comes next. A place chosen before stays as it is.
    public func pinned(_ shown: FlowPlan) -> TransitionChoice {
        var choice = self
        choice.outAt = outAt ?? TransitionPlaces.ms(shown.outStart)
        choice.inAt = inAt ?? TransitionPlaces.ms(shown.inStart)
        choice.outShift = 0
        choice.inShift = 0
        return choice
    }

    /// A pair moved by beats before places were kept, with the places, the way and the length it came to: from then on it lies
    /// there on every device, whatever end or beat that one finds. Nil: there is nothing to do, or planned at those places it
    /// would come out differently here (the beat there isn't measured, say).
    ///
    /// Only the iPhone writes them down (`TransitionLedger.settle`): these transitions are right where it plays them, and two
    /// devices that each wrote their own could write different ones. The moves stay beside the places, for apps that don't
    /// know those yet.
    /// - Parameters:
    ///   - plan: what this choice came to, with both songs measured and effects.
    ///   - a, b: the songs as they were planned with; `measuredA`, `measuredB`: not cut to where the listener set them to start and end.
    public func withPlaces(of plan: FlowPlan, a: FlowInfo, b: FlowInfo, measuredA: FlowInfo, measuredB: FlowInfo, edges: FlowEdges,
                           rateA: Double, rateB: Double, taste: FlowTaste?) -> TransitionChoice? {
        guard isCounted else { return nil }
        var placed = self
        placed.outAt = TransitionPlaces.ms(plan.outStart)
        placed.inAt = TransitionPlaces.ms(plan.inStart)
        placed.version = version ?? (plan.score == nil ? .classic : .experimental)
        placed = plan.withWay(placed)
        guard case let held = placed.fitted(edges), held.outAt != nil, held.inAt != nil,
              let gridA = TransitionPlaces.knownAt(measuredA, place: plan.outStart, leaving: true),
              let gridB = TransitionPlaces.knownAt(measuredB, place: plan.inStart, leaving: false) else { return nil }
        var (a, b) = (a, b)
        a.place = gridA
        b.place = gridB
        guard let there = FlowPlanner.plan(a: a, b: b, aEnd: edges.endA, choice: held, rateA: rateA, rateB: rateB, taste: taste, edges: edges),
              there.style == plan.style, there.recipe == plan.recipe, there.score?.blend == plan.score?.blend, there.beats == plan.beats,
              abs(there.rate - plan.rate) < 1e-6, abs(there.length - plan.length) < 0.002 else { return nil }
        return placed
    }

    /// Back to where Flow puts the songs, and to the tempo it gives the next one; length and style stay.
    public func unpinned() -> TransitionChoice {
        var choice = withoutPlaces()
        choice.outShift = 0
        choice.inShift = 0
        return choice
    }

    /// The first and the last place allowed for one song (ms) while the other one's stays; nil: the song is too short for any.
    /// `leaving`: in the ending song.
    public func range(_ edges: FlowEdges, leaving: Bool) -> ClosedRange<Int>? {
        typealias P = TransitionPlaces
        var first: Double, last: Double
        if leaving {
            (first, last) = (edges.startA + P.afterStart, edges.endA - P.beforeEnd)
            if edges.repeats { first = max(first, (inAt.map { Double($0) / 1000 } ?? edges.startB) + P.round) }
        } else {
            (first, last) = (edges.startB, (edges.endB ?? 86_400) - P.nextBeforeEnd)
            if edges.repeats, let outAt { last = min(last, Double(outAt) / 1000 - P.round) }
        }
        // To the whole ms inside.
        let from = Int((max(0, first) * 1000 - 0.001).rounded(.up)), to = Int((max(-1, min(86_400, last)) * 1000 + 0.001).rounded(.down))
        return from <= to ? from...to : nil
    }
}

/// What the planner has to do with places: them and the songs' edges in seconds of listening.
struct FlowPin: Sendable, Equatable {
    /// Where the ending song is left, nil: Flow's choice.
    var out: TimeInterval?
    /// Where the next one comes in, nil: Flow's choice.
    var into: TimeInterval?
    /// Where the ending song starts.
    var startA: TimeInterval
    /// Until when the next song may take in the transition, nil: not known.
    var lastB: TimeInterval?
    /// Flow Classic's way kept for them.
    var recipe: FlowRecipe?
    /// What the next song runs at whatever way is taken (`FlowPace.set`), nil: as the way has it.
    var pace: Double?

    func at(_ pace: FlowPace) -> FlowPin {
        var pin = self
        pin.pace = pace.set
        return pin
    }

    static func of(_ choice: TransitionChoice, _ edges: FlowEdges?, lengthB: TimeInterval?, rateA: Double, rateB: Double) -> FlowPin? {
        guard choice.hasPlace else { return nil }
        let out = choice.outAt.map { Double($0) / 1000 }
        let endB = edges == nil ? lengthB : edges?.endB
        var last = endB.map { $0 - TransitionPlaces.beforeEnd }
        if let edges, edges.repeats, let out {
            let again = out - TransitionPlaces.roundAfterTransition
            last = min(last ?? again, again)
        }
        return FlowPin(out: out.map { $0 / rateA }, into: choice.inAt.map { Double($0) / 1000 / rateB }, startA: (edges?.startA ?? 0) / rateA,
                       lastB: last.map { $0 / rateB }, recipe: choice.style == .auto && choice.mix == nil ? choice.recipe : nil)
    }

    /// The whole beats that fit from here before the ending song's end and the next one's: one at least.
    /// `rate`: how fast the next song runs against this one, unless its tempo is set (`pace`). `inAt`: where it comes in when that isn't chosen.
    func room(aEnd: TimeInterval, period: Double, rate: Double, inAt: TimeInterval) -> Int {
        func whole(_ beats: Double) -> Int { Int((max(1, min(10_000, beats)) + 0.001).rounded(.down)) }
        let room = out.map { whole((aEnd - $0) / period) } ?? 10_000
        return lastB.map { min(room, whole(($0 - (into ?? inAt)) / (period * (pace ?? rate)))) } ?? room
    }

    /// The beat of a grid nearest to a time.
    static func nearest(_ grid: BeatGrid, _ at: TimeInterval) -> Int { Int(((at - grid.firstBeat) / grid.period + 0.5).rounded(.down)) }

    /// What a song without a steady beat is counted by: half seconds, the place on the 32nd.
    static func halfSeconds(_ at: TimeInterval) -> BeatGrid { BeatGrid(bpm: 120, firstBeat: at - 16, barPhase: 0, confidence: 0, energy: []) }

    /// An automatic length out of the ones Flow weighs: the longest up to `wanted` that fits, else all there is.
    static func longest(_ wanted: Int, room: Int) -> Int { TransitionChoice.beatOptions.last { $0 <= wanted && $0 <= room } ?? room }
}

/// The chosen places as they count while a song plays (`TransitionChoice.fitted`, on every tick). One for each player. It
/// remembers one thing: where the song was when the place in it was passed, by a seek, a late start or a next song that wasn't
/// there in time. Flow's own transition at the end follows then, until the song is moved back before it. (Without that it would
/// flicker: how much a start needs changes from tick to tick.)
public struct PlaceWatch {
    private struct Basis {
        var pair: String, choice: TransitionChoice, edges: FlowEdges
    }

    private var basis: Basis?
    private var holds: (out: Int?, into: Int?)
    private var passedAt: TimeInterval?

    /// The last `held` gave other places than the one before, in either direction: what was put off or tried again for them
    /// doesn't count any more.
    public private(set) var changed = false

    /// The place in the ending song was passed.
    public var isPassed: Bool { passedAt != nil }

    /// Called once when a place is passed.
    public var passed: (() -> Void)?

    public init() {}

    /// - Parameters:
    ///   - pair: the two songs (`PlaybackSettings.pairKey`).
    ///   - now: where the ending song is (its own s).
    ///   - need: how much of it a start takes (s).
    ///   - pausing: only to show the plan in a pause: nothing is remembered, Play looks anew.
    public mutating func held(_ pair: String, _ choice: TransitionChoice, _ edges: FlowEdges, now: TimeInterval, need: TimeInterval,
                              pausing: Bool = false) -> TransitionChoice {
        let isPassed = passedAt.map { now >= $0 - 0.5 } == true
            && basis.map { $0.pair == pair && $0.choice == choice && Self.same($0.edges, edges) } == true
        let fitted = choice.fitted(edges, now: now, need: need, passed: isPassed)
        if pausing { return fitted }
        if !isPassed {
            passedAt = nil
            basis = Basis(pair: pair, choice: choice, edges: edges)
            // It would hold but for the time.
            if fitted.outAt == nil, choice.outAt != nil, choice.fitted(edges).outAt != nil {
                passedAt = now
                passed?()
            }
        }
        changed = holds.out != fitted.outAt || holds.into != fitted.inAt
        holds = (fitted.outAt, fitted.inAt)
        return fitted
    }

    /// A start at the place was called off, or the next song wasn't there: it counts as passed from `now` on. False: none held,
    /// it was Flow's own transition.
    @discardableResult
    public mutating func pass(_ now: TimeInterval) -> Bool {
        guard holds.out != nil, passedAt == nil else { return false }
        passedAt = now
        passed?()
        return true
    }

    /// The songs start where they did and this one ends where it did, but for the half second an end moves by when the length
    /// becomes known better. (The next one's end is known only once it is open.)
    private static func same(_ a: FlowEdges, _ b: FlowEdges) -> Bool {
        guard a.startA == b.startA, a.startB == b.startB, a.repeats == b.repeats, abs(a.endA - b.endA) <= 0.5 else { return false }
        if let x = a.endB, let y = b.endB { return abs(x - y) <= 0.5 }
        return true
    }
}
