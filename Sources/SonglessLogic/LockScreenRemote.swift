import Foundation

/// Another device's song on this iPhone's lock screen, with its buttons (iOS: RemoteLockScreen.swift): when it is there, and
/// which device a button means.
public enum LockScreenRemote {
    /// How long it stays while the hub or the device is out of reach.
    public static let patience: TimeInterval = 30

    public enum Show: Equatable, Sendable {
        case off, playing, paused
        /// What is there stays: nothing newer is known.
        case stays
        /// The same, for `patience` at most.
        case staysAWhile
    }

    /// - Parameters:
    ///   - playsHere: this iPhone plays itself, alone or in sync.
    ///   - plays: whether the device controlled from here plays; nil: there is none.
    ///   - isShown: that device (without one: any) is on the lock screen already.
    ///   - isReachable: the hub is connected and the device is online.
    ///   - isAwake: the app is open or runs on in the background for it. Paused, iOS lets it sleep and the connection ends; that says
    ///     nothing about the device.
    public static func show(isOn: Bool, playsHere: Bool, plays: Bool?, isShown: Bool, isReachable: Bool, isAwake: Bool) -> Show {
        guard isOn, !playsHere else { return .off }
        if isReachable {
            // Without one the device has nothing loaded any more, or what it played goes on here.
            guard let plays else { return .off }
            // What only waits there doesn't take the lock screen.
            return plays ? .playing : isShown ? .paused : .off
        }
        guard isShown else { return .off }
        return isAwake ? .staysAWhile : .stays
    }

    public enum Target: Equatable, Sendable { case there, here, nowhere }

    /// Which device a button means, once the hub is asked.
    /// - Parameters:
    ///   - isControlled: the device is still the one controlled from here.
    ///   - goesOnHere: what it played is ready on this iPhone by now ("Continue on Every Device").
    ///   - hasSong: the device is online with a song loaded.
    public static func target(isConnected: Bool, isControlled: Bool, goesOnHere: Bool, hasSong: Bool) -> Target {
        guard isConnected else { return .nowhere }
        if isControlled { return .there }
        if goesOnHere { return .here }
        return hasSong ? .there : .nowhere
    }
}
