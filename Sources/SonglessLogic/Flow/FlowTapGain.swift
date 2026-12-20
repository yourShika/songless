import Foundation

/// From which place of the song on a transition is in its sound. AVPlayer hands the tap its sound ahead of time: what was
/// handed over before the transition was set is still without it, and the player's volume has to do it there.
public struct ShapedRange: Sendable, Equatable {
    public private(set) var from: TimeInterval?

    public init() {}

    /// The tap works on the sound at `seconds` with the transition set. (Further back: the song was put there.)
    public mutating func reach(_ seconds: TimeInterval) {
        guard seconds.isFinite else { return }
        from = min(from ?? seconds, seconds)
    }

    /// Whether what is heard at `seconds` has the transition in it.
    public func holds(_ seconds: TimeInterval) -> Bool {
        from.map { seconds >= $0 - 0.02 } ?? false
    }
}

/// A transition's volume in the tap: from block to block in straight lines, so it neither steps nor clicks, whatever the
/// app is busy with.
public struct GainRamp: Sendable, Equatable {
    public private(set) var level: Float = 1
    private var expected: TimeInterval?
    private var isFresh = true

    public init() {}

    /// The sound of the next buffer starts at `seconds`. Not where the last one ended: nothing to go on from.
    public mutating func begin(at seconds: TimeInterval, duration: TimeInterval) {
        isFresh = expected.map { abs($0 - seconds) > 0.01 } ?? true
        expected = seconds.isFinite && duration.isFinite ? seconds + duration : nil
    }

    /// The volume at the start and the end of the next block, whose own is `target`.
    public mutating func next(_ target: Float) -> (from: Float, to: Float) {
        let start = isFresh ? target : level
        isFresh = false
        level = target
        return (start, target)
    }

    /// The transition is gone: back to full over `frames` at most, so many frames' worth of the way.
    public mutating func release(frames: Int, over length: Int) -> (from: Float, to: Float, frames: Int)? {
        if isFresh { level = 1; isFresh = false }
        guard level < 1, frames > 0 else { return nil }
        let start = level
        let wanted = max(1, Int((Float(max(1, length)) * (1 - start)).rounded(.up)))
        let n = min(frames, wanted)
        level = n >= wanted ? 1 : start + (1 - start) * Float(n) / Float(wanted)
        return (start, level, n)
    }
}
