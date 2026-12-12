import Foundation

/// A drag on a progress bar, relative to where the song is: touching the bar changes nothing, and moving sideways moves
/// the position by as much as the finger moved, wherever on the bar it started. Positions are fractions of the song
/// (0 to 1).
public struct ScrubDrag: Hashable, Sendable {
    private let start: Double
    /// The finger's sideways movement (points) at which the position began to follow. It is taken off, so the position
    /// doesn't jump by the way it took to tell a drag from a tap.
    private let origin: Double
    /// Where the song goes when the finger lifts.
    public private(set) var fraction: Double

    /// A drag on the bar, told by the finger's first points: clearly more sideways than up or down. Up and down belongs to
    /// the page (scrolling to the lyrics, closing the player).
    public static func isSideways(dx: Double, dy: Double) -> Bool { abs(dx) > abs(dy) }

    /// The song is at `fraction`, and the finger has moved `dx` points sideways since it went down.
    public init(from fraction: Double, at dx: Double) {
        start = min(1, max(0, fraction))
        origin = dx
        self.fraction = start
    }

    /// The finger is `dx` points sideways from where it went down, on a bar `width` points long.
    public mutating func move(dx: Double, width: Double) {
        guard width > 0 else { return }
        fraction = min(1, max(0, start + (dx - origin) / width))
    }
}
