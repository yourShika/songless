import Foundation

/// Whether Songless may load something by itself now: Your Mix, Release Radar, the daily look at linked playlists. What
/// the listener opens or asks for isn't held back by it, and neither are the lists that are kept downloaded.
/// Windows: OwnAccord.cs, which also waits for the end of a game.
public struct OwnLoads: Equatable, Sendable {
    /// What is in the way.
    public enum Obstacle: Sendable {
        case offline
        /// A Private Session, of this device or of one that plays in sync with it: nothing is remembered, so nothing is
        /// made of it either.
        case privateSession
        case lowPower
        /// Mobile data, a hotspot, Low Data Mode.
        case metered
    }

    public var isOnline: Bool
    /// This device's own Private Session.
    public var isPrivate: Bool
    /// A device in the same group is in one.
    public var isGroupPrivate: Bool
    public var savesPower: Bool
    public var isMetered: Bool

    public init(isOnline: Bool, isPrivate: Bool = false, isGroupPrivate: Bool = false, savesPower: Bool = false, isMetered: Bool = false) {
        self.isOnline = isOnline
        self.isPrivate = isPrivate
        self.isGroupPrivate = isGroupPrivate
        self.savesPower = savesPower
        self.isMetered = isMetered
    }

    /// The first one, as it is told to the listener.
    public var obstacle: Obstacle? {
        if isPrivate || isGroupPrivate { return .privateSession }
        if !isOnline { return .offline }
        if isMetered { return .metered }
        return savesPower ? .lowPower : nil
    }

    public var mayLoad: Bool { obstacle == nil }

    /// The listener asks for it now: only without a connection or in a Private Session it doesn't go.
    public var mayLoadByHand: Bool { isOnline && !isPrivate && !isGroupPrivate }
}
