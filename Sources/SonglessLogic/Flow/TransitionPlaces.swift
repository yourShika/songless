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

    public init(startA: TimeInterval, endA: TimeInterval, startB: TimeInterval, endB: TimeInterval?, repeats: Bool) {
        self.startA = startA
        self.endA = endA
        self.startB = startB
        self.endB = endB
        self.repeats = repeats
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
    /// without `inAt` the next song comes in where Flow wants. What is saved stays: a place outside a start or end set later is
    /// back when that is taken away.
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
        return fitted.hasPlace ? fitted : withoutPlaces()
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

    /// Back to where Flow puts the songs; length and style stay.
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
    /// `rate`: how fast the next song runs against this one. `inAt`: where it comes in when that isn't chosen.
    func room(aEnd: TimeInterval, period: Double, rate: Double, inAt: TimeInterval) -> Int {
        func whole(_ beats: Double) -> Int { Int((max(1, min(10_000, beats)) + 0.001).rounded(.down)) }
        let room = out.map { whole((aEnd - $0) / period) } ?? 10_000
        return lastB.map { min(room, whole(($0 - (into ?? inAt)) / (period * rate))) } ?? room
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
