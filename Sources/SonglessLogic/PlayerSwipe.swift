import Foundation

/// One finger on Now Playing, from where it went down: whether that was a swipe down that closes the player. The system's
/// own swipe closes it nearly always; this decides for the swipes it leaves out (the iPhone's `SwipeDownToClose`). Points
/// and seconds, y downwards.
public struct PlayerSwipe: Sendable {
    private struct Sample: Sendable { var x, y, time: Double }
    private let start: Sample
    /// The last moments, for the speed.
    private var recent: [Sample]
    /// When the finger first left its place.
    private var leftAt: Double?
    /// The highest place it was at.
    private var top: Double

    /// A page this close to its top counts as being there: it rests at the top, and a swipe down closes.
    public static let nearTop = 60.0

    public init(x: Double, y: Double, time: Double) {
        start = Sample(x: x, y: y, time: time)
        recent = [start]
        top = y
    }

    public mutating func move(x: Double, y: Double, time: Double) {
        if leftAt == nil, abs(x - start.x) + abs(y - start.y) >= 10 { leftAt = time }
        top = min(top, y)
        recent.append(Sample(x: x, y: y, time: time))
        recent.removeAll { $0.time < time - 0.1 }
    }

    /// The finger lifts at `time`. Not after resting first: that is a press (a menu, a button), not a swipe. Nor after
    /// going up first: that looked at what is below (the lyrics card) and came back.
    public func closes(at time: Double) -> Bool {
        guard let last = recent.last, let leftAt, leftAt - start.time < 0.4, start.y - top < 20 else { return false }
        let moving = recent.filter { $0.time >= time - 0.1 }
        let span = time - (moving.first?.time ?? time)
        let speed = span > 0.005 ? (last.y - moving[0].y) / span : 0
        return Self.closes(dx: last.x - start.x, dy: last.y - start.y, speed: speed)
    }

    /// A finished swipe: clearly more down than sideways (an arc of the thumb is fine), and far enough, counting a little
    /// of its speed as the system does. `speed` is downwards in points a second; one going back up again doesn't close.
    public static func closes(dx: Double, dy: Double, speed: Double) -> Bool {
        dy >= 50 && dy > abs(dx) * 1.2 && speed > -100 && dy + speed * 0.12 >= 120
    }

    /// A drag that had started on the progress bar. Stricter, since a finger drifts down while it looks for a place in the
    /// song: only a flick straight down.
    public static func flicksDown(dx: Double, dy: Double, speed: Double) -> Bool {
        closes(dx: dx, dy: dy, speed: speed) && dy > abs(dx) * 2 && speed >= 300
    }

    /// `offset`: how far the page is scrolled down.
    public static func isNearTop(_ offset: Double) -> Bool { offset <= nearTop }

    /// The page came to rest a little off its top, where little shows it: it goes back.
    public static func returnsToTop(from offset: Double) -> Bool { offset > 0.5 && isNearTop(offset) }
}
