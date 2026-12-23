import Foundation

/// When changes are shown: the first at once, many in a row twice a second, and the last one always. Songs from another
/// device may come faster than the lists that show them can be drawn. Android: RedrawPace.cs, the same cases in its checks.
public struct RedrawPace: Sendable {
    public static let gap: TimeInterval = 0.5

    private var shownAt: TimeInterval?
    private var isDue = false

    public init() {}

    /// Something changed: how long until it is shown. Nil when what is already on its way shows it too.
    public mutating func changed(at now: TimeInterval) -> TimeInterval? {
        guard !isDue else { return nil }
        isDue = true
        return shownAt.map { max(0, $0 + Self.gap - now) } ?? 0
    }

    /// Everything until now is on screen.
    public mutating func shown(at now: TimeInterval) {
        shownAt = now
        isDue = false
    }
}
