import Foundation

/// A drag on a progress bar, relative to where the song is: touching the bar changes nothing, and moving sideways moves
/// the position by as much as the finger moved, wherever on the bar it started. Positions are fractions of the song
/// (0 to 1).
public struct ScrubDrag: Hashable, Sendable {
    /// How far (points) a finger moves sideways before the position follows it.
    public static let slop: Double = 4

    private let start: Double
    /// The finger's sideways movement at which the position began to follow; nil while it doesn't yet.
    private var origin: Double?
    /// Where the song goes when the finger lifts.
    public private(set) var fraction: Double

    public init(from fraction: Double) {
        start = min(1, max(0, fraction))
        self.fraction = start
    }

    /// The position follows the finger: lifting it seeks. False for a tap and for an up-and-down movement.
    public var isScrubbing: Bool { origin != nil }

    /// The finger is `dx`, `dy` points from where it went down, on a bar `width` points long.
    public mutating func move(dx: Double, dy: Double, width: Double) {
        guard width > 0 else { return }
        if origin == nil {
            guard abs(dx) >= Self.slop, abs(dx) >= abs(dy) else { return }
            // From here on, so the position doesn't jump by the way it took to get going.
            origin = dx < 0 ? -Self.slop : Self.slop
        }
        fraction = min(1, max(0, start + (dx - (origin ?? 0)) / width))
    }
}
