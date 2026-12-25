import Foundation

/// What there is to show of a planned transition right now (`FlowMark.at`).
public enum FlowMoment: Sendable, Hashable {
    /// Nothing: another song plays, or the transition is behind it.
    case none
    /// Planned, but a while away: the mark on the progress bar and the line in the queue.
    case planned
    /// Close: the player counts down to it.
    case soon
    /// Both songs play.
    case running
}

/// Where Flow's transition out of the song that plays lies and which way it goes, for everything that shows it: the
/// progress bar, the player's line, the queue. The engine sets it with each plan (`of`) and marks it `begun` once both
/// songs play. Port: windows/src/OpenMusic.Core/Playback/Flow/FlowMark.cs.
public struct FlowMark: Sendable, Equatable {
    /// From here on (s) the player counts down.
    public static let soonSeconds = 15.0

    /// The song it leaves and the one it goes into: the same one when a song repeats.
    public var trackID: String
    public var nextID: String
    /// Where it lies in the song it leaves (its own seconds).
    public var start: TimeInterval
    public var end: TimeInterval
    /// Where it lies in the song it goes into.
    public var nextStart: TimeInterval
    public var nextEnd: TimeInterval
    /// How long both play together, as it is heard (s).
    public var length: TimeInterval
    public var style: TransitionStyle
    /// What Automatic picked: Classic's way, or Experimental's.
    public var recipe: FlowRecipe?
    public var blend: FlowBlend?
    /// Both songs play: the next one is the current song now.
    public var begun: Bool
    /// The listener made it for these two songs: "Your Transition" in place of the way's name.
    public var isOwn: Bool

    public init(trackID: String, nextID: String, start: TimeInterval, end: TimeInterval, nextStart: TimeInterval, nextEnd: TimeInterval,
                length: TimeInterval, style: TransitionStyle, recipe: FlowRecipe? = nil, blend: FlowBlend? = nil, begun: Bool = false,
                isOwn: Bool = false) {
        self.trackID = trackID
        self.nextID = nextID
        self.start = start
        self.end = end
        self.nextStart = nextStart
        self.nextEnd = nextEnd
        self.length = length
        self.style = style
        self.recipe = recipe
        self.blend = blend
        self.begun = begun
        self.isOwn = isOwn
    }

    /// The length as it is said, in whole seconds; nil for a cut, which has none.
    public var shownSeconds: Int? { length >= 0.5 ? Int(length.rounded()) : nil }

    /// `rateA`: the tempo the song it leaves plays at. `isOwn`: what is planned was made for the two songs.
    public static func of(_ plan: FlowPlan, trackID: String, nextID: String, rateA: Double = 1, isOwn: Bool = false) -> FlowMark {
        let length = max(0, plan.outEnd - plan.outStart) / max(0.01, rateA)
        return FlowMark(trackID: trackID, nextID: nextID, start: plan.outStart, end: plan.outEnd, nextStart: plan.inStart,
                        nextEnd: plan.inStart + length * plan.rate, length: length, style: plan.style, recipe: plan.recipe, blend: plan.score?.blend,
                        isOwn: isOwn)
    }

    /// The same to look at: the engine plans again several times a second, and its places tremble.
    public func looksLike(_ other: FlowMark?) -> Bool {
        guard let other else { return false }
        return trackID == other.trackID && nextID == other.nextID && begun == other.begun && isOwn == other.isOwn
            && style == other.style && recipe == other.recipe && blend == other.blend
            && abs(start - other.start) < 0.01 && abs(end - other.end) < 0.01 && abs(nextStart - other.nextStart) < 0.01
            // At another tempo the places stay and the time changes.
            && abs(nextEnd - other.nextEnd) < 0.01 && abs(length - other.length) < 0.05
    }

    /// The stretch to mark on `currentID`'s progress bar: where it goes into the next song, or (while both play) where it
    /// came in.
    public func range(for currentID: String?) -> ClosedRange<TimeInterval>? {
        if begun { return currentID == nextID && nextEnd > nextStart ? nextStart...nextEnd : nil }
        return currentID == trackID && end > start ? start...end : nil
    }

    /// What to show while `currentID` is at `position` (its own seconds) and plays at `rate`. `seconds`: until it begins, or
    /// until it is over. `progress`: 0...1 while both play.
    public func at(_ currentID: String?, position: TimeInterval, rate: Double = 1) -> (moment: FlowMoment, seconds: TimeInterval, progress: Double) {
        guard let range = range(for: currentID), position.isFinite else { return (.none, 0, 0) }
        let rate = max(0.01, rate)
        if begun {
            // Sought somewhere else meanwhile, or done and not taken away yet.
            if position >= range.upperBound || position < range.lowerBound - 2 { return (.none, 0, 0) }
            return (.running, (range.upperBound - position) / rate,
                    max(0, min(1, (position - range.lowerBound) / (range.upperBound - range.lowerBound))))
        }
        let until = (range.lowerBound - position) / rate
        // Just before the engine says it has begun it isn't gone yet.
        if until < 0 { return position < range.upperBound ? (.soon, 0, 0) : (.none, 0, 0) }
        return (until <= Self.soonSeconds ? .soon : .planned, until, 0)
    }
}
