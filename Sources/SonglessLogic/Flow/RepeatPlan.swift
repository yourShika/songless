import Foundation

/// A song followed by itself (Repeat One, or the same song twice in the queue: `RepeatTransition.isRepeat`): the transition
/// it goes into itself with is planned once, and played the same each time round. Planned
/// again when the listener changes something it rests on (the transition, Flow's version or settings, the tempo, where the
/// song starts or ends), and once when the song was only roughly measured the first time. One for each player; the next song
/// clears it. Port: windows/src/OpenMusic.Core/Playback/Flow/RepeatPlan.cs.
public struct RepeatPlan: Sendable {
    /// All a plan rests on that isn't measured.
    public struct Basis: Sendable, Equatable {
        public var song: String
        /// With the places that hold in this round (`TransitionChoice.fitted`).
        public var choice: TransitionChoice
        public var taste: FlowTaste?
        public var effects: Bool
        /// How fast the listener plays the song.
        public var rate: Double
        /// Where the listener set the song to start (s), and to end.
        public var start: TimeInterval?
        public var end: TimeInterval?
        /// Where the piece measured around the place it is left at begins, and the one it comes in at; nil: none is needed.
        public var stretchA: TimeInterval?
        public var stretchB: TimeInterval?

        public init(song: String, choice: TransitionChoice, taste: FlowTaste?, effects: Bool, rate: Double, start: TimeInterval?, end: TimeInterval?,
                    stretchA: TimeInterval? = nil, stretchB: TimeInterval? = nil) {
            self.stretchA = stretchA
            self.stretchB = stretchB
            self.song = song
            self.choice = choice
            self.taste = taste
            self.effects = effects
            self.rate = rate
            self.start = start
            self.end = end
        }
    }

    private var basis: Basis?
    private var kept: FlowPlan?
    private var isDetailed = false
    private var aEnd: TimeInterval = 0

    public init() {}

    /// The plan for this round: the kept one, else what `make` plans, kept if it is a good one.
    /// `info`: what was measured of the song. `isFirstTry`: not after a missed start: a plan made in a hurry is for this
    /// round only. `isKnown`: every beat the plan needs is known, or can't be had; nil: the ones at the song's end and start,
    /// which is all it needs without a place (with one: that side's piece instead).
    public mutating func plan(_ basis: Basis, info: FlowInfo, aEnd: TimeInterval, isFirstTry: Bool, isKnown: Bool? = nil, make: () -> FlowPlan?) -> FlowPlan? {
        if basis != self.basis { (self.basis, kept) = (basis, nil) }
        guard isFirstTry else { return make() }
        if let kept, abs(aEnd - self.aEnd) < 0.5, kept.outEnd <= aEnd + 0.01, isDetailed || !info.isDetailed { return kept }
        let plan = make()
        // Not measured yet: something else may be better in a moment.
        if let plan, isKnown ?? (info.tail != nil && info.intro != nil) { (kept, isDetailed, self.aEnd) = (plan, info.isDetailed, aEnd) }
        return plan
    }

    /// `song` went into `next`: into itself, its plan stays for the next round.
    public mutating func wentOn(from song: String?, to next: String) {
        if !(song.map { RepeatTransition.isRepeat($0, next) } ?? false) { clear() }
    }

    public mutating func clear() { (basis, kept) = (nil, nil) }
}
