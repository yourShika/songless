import Foundation

/// How the mark of a transition (`FlowMark`) moves on the progress bar, and the words between the times: the numbers and
/// curves every app draws it with. Port: windows/src/OpenMusic.Core/Playback/Flow/FlowMarkMotion.cs.
public enum FlowMarkMotion {
    /// It grows out of the bar's line, from this share of its width (`comeWidth`) to all of it.
    public static let comeSeconds = 0.60
    public static let comeWidth = 0.35
    /// Planned anew: both ends glide to their new places.
    public static let moveSeconds = 0.50
    /// The colors flow over, evenly.
    public static let colorSeconds = 0.50
    /// Both songs play: once it is there, one glint runs over it, from left to right.
    public static let glintSeconds = 0.90
    /// Back into the line.
    public static let goSeconds = 0.40
    /// Back into the line when the listener went to another song: the bar jumps, too.
    public static let skipSeconds = 0.15
    /// The words come up into their place from this far below (`wordsRise`), and go back the same way.
    public static let wordsSeconds = 0.35
    public static let wordsRise = 6.0
    /// Reduce Motion: only a fade, for all of it.
    public static let calmSeconds = 0.20

    // MARK: Curves (all cubic)

    /// Quick at first, then settling: what comes.
    public static func easeOut(_ progress: Double) -> Double { 1 - pow(1 - share(progress), 3) }

    /// Slow at first: what goes.
    public static func easeIn(_ progress: Double) -> Double { pow(share(progress), 3) }

    /// Slow at both ends: what glides from one place to another.
    public static func easeInOut(_ progress: Double) -> Double {
        let p = share(progress)
        return p < 0.5 ? pow(2 * p, 3) / 2 : 1 - pow(2 - 2 * p, 3) / 2
    }

    // MARK: Places

    /// The capsule at a moment.
    public struct Place: Sendable, Equatable {
        /// Its left and right end on the bar.
        public var start: Double
        public var end: Double
        /// 0: the bar's line, as high as that and clear. 1: the capsule, at its full height and strength; the line has given way
        /// to it.
        public var open: Double

        public init(_ start: Double, _ end: Double, open: Double = 1) {
            self.start = start
            self.end = end
            self.open = open
        }

        public var width: Double { end - start }

        public func height(line: Double, full: Double) -> Double { line + (full - line) * open }
    }

    /// Folded into the line: where it comes from and goes to. `fromStart`: from its left end (the transition has begun) and
    /// not about its middle.
    public static func folded(_ place: Place, fromStart: Bool = false) -> Place {
        let width = place.width * comeWidth
        let start = fromStart ? place.start : place.start + (place.width - width) / 2
        return Place(start, start + width, open: 0)
    }

    /// A share of the way from one place to another (`progress` has its curve already).
    public static func between(_ from: Place, _ to: Place, _ progress: Double) -> Place {
        Place(from.start + (to.start - from.start) * progress, from.end + (to.end - from.end) * progress,
              open: from.open + (to.open - from.open) * progress)
    }

    /// It comes to `to`, from the line (`folded`) or from where it was cut off going. `progress`: of `comeSeconds`, 0...1.
    public static func come(from: Place, to: Place, progress: Double) -> Place { between(from, to, easeOut(progress)) }

    /// It glides to another place; how open it is changes on its own.
    public static func move(from: Place, to: Place, progress: Double) -> Place { between(from, to, easeInOut(progress)) }

    /// It goes, from where it is to `to` (`folded`).
    public static func go(from: Place, to: Place, progress: Double) -> Place { between(from, to, easeIn(progress)) }

    /// Where the glint's middle is while it runs, in widths of the capsule: from before its left end to past its right one, so
    /// that it neither appears nor stops on it. `reach`: how far it shines to each side, in widths of the capsule.
    public static func glint(_ progress: Double, reach: Double) -> Double { -reach + (1 + 2 * reach) * easeOut(progress) }

    private static func share(_ progress: Double) -> Double { min(1, max(0, progress)) }
}
