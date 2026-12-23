import Foundation

/// How a list of songs starts when the listener taps one of them or its Play or Shuffle button.
public enum PlayStart {
    /// Whether shuffle is on for the new list: what `asked` says (the Shuffle button). A tapped song (`index`, or a
    /// list of one) keeps Shuffle and Shuffle & Discover as they are (nil): it plays first, the rest is shuffled. The
    /// big Play button starts in order.
    public static func shuffle(asked: Bool?, index: Int?, count: Int) -> Bool? {
        if let asked { return asked }
        return index != nil || count == 1 ? nil : false
    }
}

/// Numbers what the listener taps to play, so an answer that arrives late (an album or playlist still loading) doesn't
/// replace what was chosen meanwhile. Taken at the tap, checked after each wait.
public struct PlayTickets: Sendable {
    public struct Ticket: Sendable, Hashable {
        let number: Int
        /// The player's own count of chosen songs at the tap (`PlayerController.pickCount`): songs tapped in a list that
        /// needed no loading count there.
        let picks: Int
    }

    /// The number of the last one taken.
    public private(set) var newest = 0

    public init() {}

    public mutating func take(picks: Int) -> Ticket {
        newest += 1
        return Ticket(number: newest, picks: picks)
    }

    public func isCurrent(_ ticket: Ticket, picks: Int) -> Bool {
        ticket.number == newest && ticket.picks == picks
    }

    /// Whether it was taken by the time the last one had this number.
    public static func isTaken(_ ticket: Ticket, by number: Int) -> Bool { ticket.number <= number }
}
