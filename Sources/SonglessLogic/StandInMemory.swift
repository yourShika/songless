import Foundation

/// What was found out about copies since the app started, only in memory: the songs another service has no copy of, for half
/// an hour, and as long the copies that turned out not to play. Forgotten when the listener taps the song or chooses a version, and
/// when another service is chosen to play from. C#: `StandInMemory` in windows/src/OpenMusic.Core/Support.
public enum StandInMemory {
    /// A song uploaded meanwhile, or a search that went wrong, is found the next time.
    public static let noneLasts: TimeInterval = 30 * 60
    private static let limit = 500

    nonisolated(unsafe) static var now: () -> Date = { Date() }
    private static let lock = NSLock()
    /// Song id → when each service said it has none.
    nonisolated(unsafe) private static var none: [String: [ProviderID: Date]] = [:]
    /// Copy id → the song it was to stand in for, and when it didn't play.
    nonisolated(unsafe) private static var broken: [String: (song: String, at: Date)] = [:]

    /// `service` had no copy of the song a while ago: it isn't asked again.
    public static func hasNone(_ song: String, on service: ProviderID) -> Bool {
        lock.withLock { none[song]?[service].map { now().timeIntervalSince($0) < noneLasts } ?? false }
    }

    public static func noteNone(_ song: String, on service: ProviderID) {
        lock.withLock {
            if none.count >= limit {
                let now = now()
                none = none.filter { $0.value.values.contains { now.timeIntervalSince($0) < noneLasts } }
                if none.count >= limit { none.removeAll() }
            }
            none[song, default: [:]][service] = now()
        }
    }

    /// The copy can't play: another one is looked for, for as long as the song would be passed over.
    public static func noteBroken(_ copy: String, for song: String) { lock.withLock { broken[copy] = (song, now()) } }

    public static func isBroken(_ copy: String) -> Bool { lock.withLock { broken[copy].map { now().timeIntervalSince($0.at) < noneLasts } ?? false } }

    /// The song is looked for as if for the first time.
    public static func forget(_ song: String) {
        lock.withLock {
            none[song] = nil
            broken = broken.filter { $0.value.song != song }
        }
    }

    public static func forgetAll() {
        lock.withLock {
            none.removeAll()
            broken.removeAll()
        }
    }
}
