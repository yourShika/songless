import Foundation

/// How long a phone keeps its connection after the listener left the app and nothing plays: a moment, and longer while it
/// syncs, but never past what the system allows.
public enum HubLeaving {
    /// Seconds after leaving.
    public static let moment: TimeInterval = 8
    public static let longest: TimeInterval = 25

    /// - Parameters:
    ///   - isSyncing: a catch-up or a send runs.
    ///   - hasUnsent: something changed here and isn't sent.
    public static func staysConnected(after seconds: TimeInterval, _ state: HubClient.ConnectionState, isSyncing: Bool,
                                      hasUnsent: @autoclosure () -> Bool) -> Bool {
        if seconds < moment { return true }
        if seconds >= longest { return false }
        return switch state {
        case .connected: isSyncing
        // Still being made: only worth waiting for when there is something to send.
        case .connecting, .disconnected: hasUnsent()
        case .stopped: false
        }
    }
}
