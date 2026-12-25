import Foundation

/// A lookup for one of the listener's files that may have to end halfway: a Private Session begins, or Look Up Online goes
/// off, while a service is still answering. What asks the services calls `check` before every single request.
public enum OwnLookup {
    public typealias MayAsk = @MainActor @Sendable () -> Bool

    /// Set around such a lookup; nil for songs from services.
    @TaskLocal public static var mayAsk: MayAsk?

    /// Nobody may be asked any more. That is no answer: it is asked again another time.
    public struct Ended: Error {
        public init() {}
    }

    public static func check() async throws {
        if let mayAsk, await !mayAsk() { throw Ended() }
    }
}
