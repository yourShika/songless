import Foundation

/// When Auto Mode opens and closes by itself: the chosen car or speaker connects, or goes. iOS never lets an app come
/// to the front on its own, so with Songless in the background it opens the next time Songless is in front, as long as
/// the car is still connected.
public struct AutoModeTrigger: Sendable {
    public struct Rules: Equatable, Sendable {
        /// Open when a chosen output connects.
        public var opens: Bool
        /// Go on playing then.
        public var resumes: Bool
        /// Close again when it goes.
        public var closes: Bool

        public init(opens: Bool, resumes: Bool, closes: Bool) {
            self.opens = opens
            self.resumes = resumes
            self.closes = closes
        }
    }

    public enum Action: Equatable, Sendable { case open, resume, close }

    /// A phone call switches a car from music to hands-free and back, which looks like going and coming.
    public static let flicker: TimeInterval = 15

    private var connected = false
    private var leftAt: Date?
    /// Connected, but Songless wasn't in front yet.
    private var owed = false
    /// Auto Mode came up by itself, so it may go by itself.
    private var openedItself = false
    private var started = false
    /// songless://auto came before the car did.
    private var linkedAt: Date?
    /// The Shortcuts automation and the sound of the same connection come this close together.
    private static let linkReach: TimeInterval = 30

    public init() {}

    /// Call with every change of the output, and when Songless comes to the front or goes. `busy`: something is open that
    /// Auto Mode must not push away (signing in, the first run).
    public mutating func update(connected now: Bool, inFront: Bool, busy: Bool = false, rules: Rules, at date: Date = Date()) -> [Action] {
        defer { started = true }
        var actions: [Action] = []
        if now != connected {
            connected = now
            if now {
                let wasFlicker = leftAt.map { date.timeIntervalSince($0) < Self.flicker } ?? false
                leftAt = nil
                if let linkedAt, date.timeIntervalSince(linkedAt) < Self.linkReach { openedItself = true }
                linkedAt = nil
                if !wasFlicker {
                    owed = true
                    // Connected while Songless runs in the background: the music can start at once. Found connected as
                    // Songless starts: only when it is really opened, not when Siri or a download woke it.
                    if rules.resumes, started, !inFront { actions.append(.resume) }
                    resumeOwed = rules.resumes && !actions.contains(.resume)
                }
            } else {
                leftAt = date
                owed = false
                resumeOwed = false
            }
        }
        if !connected, let left = leftAt, openedItself, date.timeIntervalSince(left) >= Self.flicker {
            openedItself = false
            leftAt = nil
            if rules.closes { actions.append(.close) }
        }
        if owed, inFront, !busy {
            owed = false
            if resumeOwed, rules.resumes { actions.append(.resume) }
            resumeOwed = false
            if rules.opens {
                actions.append(.open)
                openedItself = true
            }
        }
        return actions
    }

    private var resumeOwed = false

    /// Opened or closed by hand: it doesn't close by itself then, and doesn't come back before the next connection.
    public mutating func changedByHand() {
        owed = false
        openedItself = false
        linkedAt = nil
    }

    /// Opened by songless://auto or the Shortcuts action, which is how an automation opens it for the car: the same as
    /// opening by itself when a chosen output is connected (or connects right after), otherwise as by hand.
    public mutating func openedByLink(rules: Rules, at date: Date = Date()) -> [Action] {
        guard connected else {
            changedByHand()
            linkedAt = date
            return []
        }
        let resumes = owed && resumeOwed && rules.resumes
        owed = false
        resumeOwed = false
        openedItself = true
        return resumes ? [.resume] : []
    }

    /// The same for a device however it is connected: a car's music and hands-free outputs share one address
    /// ("AA:BB:CC:DD:EE:FF-tacl", "…-tsco"), and CarPlay is one choice whatever the car.
    public static func key(uid: String, isCarPlay: Bool) -> String {
        if isCarPlay { return "carplay" }
        let address = uid.prefix(17)
        let parts = address.split(separator: ":", omittingEmptySubsequences: false)
        if parts.count == 6, parts.allSatisfy({ $0.count == 2 && $0.allSatisfy(\.isHexDigit) }) { return address.uppercased() }
        return uid
    }
}

/// The wide button under Auto Mode's controls.
public enum AutoModeButton: String, CaseIterable, Sendable {
    case downloads, liked, radio, none
}
